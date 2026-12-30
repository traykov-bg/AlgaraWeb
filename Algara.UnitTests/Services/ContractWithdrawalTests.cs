using System.Reflection;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Controllers;
using Algara.Web.Services.Withdrawals;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class ContractWithdrawalTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 30, 21, 59, 59, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static WithdrawalForm Sample() => new()
    {
        Name = "Иван Иванов", Contract = "Поръчка от 27.12, маса", Email = "buyer@example.test",
        Items = "Маса × 1\nСтол × 2"
    };

    [Fact]
    public void NormalizationPreservesContractIdentifiersAndOptionalScope()
    {
        var input = Sample();
        input.Contract = "  000102-A  ";
        input.Items = " \r\n ";
        input.Email = " Buyer@example.test ";
        var form = WithdrawalRules.Normalize(input);
        Assert.Empty(WithdrawalRules.Errors(form));
        Assert.Equal("000102-A", form.Contract);
        Assert.Equal("Buyer@example.test", form.Email);
        Assert.Null(form.Items);
        Assert.Contains("цялата поръчка", form.Statement(false));
        Assert.Contains("entire order", form.Statement(true));
        input.Items = "  00001\r\n00002 ";
        Assert.Equal("00001\n00002", WithdrawalRules.Normalize(input).Items);
    }

    [Theory]
    [InlineData("Name", " ")]
    [InlineData("Name", "First\nLast")]
    [InlineData("Contract", null)]
    [InlineData("Contract", "123\u2029More")]
    [InlineData("Email", "a@example.test,b@example.test")]
    [InlineData("Email", "Name <a@example.test>")]
    [InlineData("Email", "a@example.test\r\nBcc: other@example.test")]
    [InlineData("Items", "item\0item")]
    public void RejectsMalformedFields(string field, string? value)
    {
        var input = Sample();
        typeof(WithdrawalForm).GetProperty(field)!.SetValue(input, value);
        Assert.Equal(field, Assert.Single(WithdrawalRules.Errors(WithdrawalRules.Normalize(input))));
    }

    [Fact]
    public void BoundariesFitTheProtectedPreviewAndStoredReceipt()
    {
        var form = new WithdrawalForm
        {
            Name = new string('Я', 120), Contract = new string('Б', 160),
            Email = "x@" + new string('a', 60) + "." + new string('b', 60) + "." + new string('c', 31) + ".test",
            Items = new string('М', 400)
        };
        Assert.Equal(160, form.Email.Length);
        Assert.Empty(WithdrawalRules.Errors(form));
        var tokens = new WithdrawalTokens(new EphemeralDataProtectionProvider(), new Clock());
        var draft = tokens.ReadPreview(tokens.Preview(form, false));
        Assert.NotNull(draft);
        var row = WithdrawalService.CreateDeclaration(draft, DateTime.UnixEpoch);
        Assert.InRange(row.ReceiptText.Length, 1, 3000);
        form.Name += "X";
        form.Contract += "X";
        form.Items += "X";
        form.Email += "X";
        Assert.Equal(4, WithdrawalRules.Errors(form).Count());
    }

    [Fact]
    public void PreviewIsImmutableAndCannotBeReusedForDownloadOrAfterExpiry()
    {
        var clock = new Clock();
        var tokens = new WithdrawalTokens(new EphemeralDataProtectionProvider(), clock);
        var form = Sample();
        var preview = tokens.Preview(form, true);
        form.Email = "other@example.test";
        Assert.DoesNotContain(Sample().Email, preview);
        var original = Assert.IsType<WithdrawalDraft>(tokens.ReadPreview(preview));
        Assert.True(original.English);
        Assert.Equal(Sample().Email, original.Form.Email);
        Assert.Equal(original.Id, tokens.ReadPreview(preview)!.Id);
        Assert.NotEqual(original.Id, tokens.ReadPreview(tokens.Preview(form, true))!.Id);
        var translated = tokens.ReadPreview(tokens.Translate(original, false))!;
        Assert.False(translated.English);
        Assert.Equal(original.Id, translated.Id);
        Assert.Equal(original.Expires, translated.Expires);
        Assert.Equal(original.Form.Contract, translated.Form.Contract);
        var download = tokens.Download(original.Id);
        Assert.Null(tokens.ReadPreview(download));
        Assert.Null(tokens.ReadDownload(preview));
        Assert.Equal(original.Id, tokens.ReadDownload(download));
        foreach (var bad in new[] { null, "?", preview[..30] + "!" + preview[31..], download[..40], new string('X', 16001) })
        {
            Assert.Null(tokens.ReadPreview(bad));
            Assert.Null(tokens.ReadDownload(bad));
        }
        clock.Now = clock.Now.AddHours(24);
        Assert.Null(tokens.ReadPreview(preview));
        Assert.Null(tokens.ReadDownload(download));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ReceiptIncludesWhatWasConfirmedAndTimeOfSubmission(bool english, bool whole)
    {
        var form = Sample();
        if (whole) form.Items = null;
        var draft = new WithdrawalDraft { Id = Guid.NewGuid(), Form = form, English = english };
        var submitted = new DateTime(2026, 7, 7, 21, 17, 26, DateTimeKind.Utc);
        var row = WithdrawalService.CreateDeclaration(draft, submitted);
        Assert.DoesNotContain("договор", row.ReceiptText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contract", row.ReceiptText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(submitted, row.SubmittedAtUtc);
        Assert.Equal(draft.Id, row.Id);
        Assert.Null(row.ReviewedAtUtc);
        Assert.Null(row.ReviewedByUserN);
        foreach (var part in new[] { "08.07.2026 00:17:26", "2026-07-07 21:17:26 UTC", "208361442",
            row.Reference, form.Name, form.Email, form.Contract, form.Statement(english),
            form.Items ?? (english ? "Entire order" : "Цялата поръчка") })
            Assert.Contains(part, row.ReceiptText);
    }

    [Fact]
    public void DeclarationIsIndependentOfOrdersAndAccountLifecycle()
    {
        using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseSqlServer("Server=localhost;Database=Unused;Integrated Security=true").Options);
        var type = db.Model.FindEntityType(typeof(ContractWithdrawal))!;
        var fk = Assert.Single(type.GetForeignKeys());
        Assert.Equal(typeof(EmailOutboxMessage), fk.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
        Assert.True(fk.IsUnique && fk.IsRequired);
        Assert.True(type.FindProperty(nameof(ContractWithdrawal.RowVersion))!.IsConcurrencyToken);
        Assert.Equal(3000, type.FindProperty(nameof(ContractWithdrawal.ReceiptText))!.GetMaxLength());
    }

    [Fact]
    public void PublicActionsAreUncachedAndRequireProtectedFormPosts()
    {
        var type = typeof(WithdrawalsController);
        Assert.NotNull(type.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.True(type.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore);
        foreach (var action in new[] { "Review", "Edit", "Confirm", "Resume", "Download" })
        {
            var method = type.GetMethod(action)!;
            Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
            var field = Assert.Single(method.GetParameters(), p => p.ParameterType != typeof(CancellationToken));
            Assert.NotNull(field.GetCustomAttribute<FromFormAttribute>());
            if (action != "Review") Assert.Equal("token", field.Name);
            if (action is "Review" or "Confirm")
                Assert.Equal("ContractWithdrawals", method.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName);
        }
    }
}
