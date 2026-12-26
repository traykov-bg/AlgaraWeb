using System.Reflection;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Balance = Algara.Web.Services.Warehouse.CreditNoteRules.Balance;

namespace Algara.UnitTests.Services;

public sealed class CreditNoteTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static CreditNotePreview Example => new(1, 2,
        new("Доставчик", "EIK", "111111111", "BG111111111", "Варна", "Дунав 1"),
        new("Получател", "EIK", "222222222", null, "София", "Дунав 2"),
        1024, 33, "0000000105", Today.AddDays(-4), 104, "326", 101, null, Today, Today.AddDays(-1),
        "Върнат стол", "Стол", "Дъб", "бр.", 1, 20, -100, -20, -120, 1, "В брой");

    [Theory]
    [InlineData(nameof(AdminSalesController.CreditNote))]
    [InlineData(nameof(AdminSalesController.IssueCreditNote))]
    [InlineData(nameof(AdminSalesController.ExternalCreditNote))]
    [InlineData(nameof(AdminSalesController.RegisterExternalCreditNote))]
    public void RequiresBothInvoicingAndCorrectionAccess(string action)
    {
        var method = typeof(AdminSalesController).GetMethod(action)!;
        var permissions = method.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions;
        Assert.Contains(PermissionCatalog.Payments.Correct, permissions);
        Assert.Contains(PermissionCatalog.Orders.ChangeStatus, permissions);
        if (action is nameof(AdminSalesController.IssueCreditNote) or nameof(AdminSalesController.RegisterExternalCreditNote))
        {
            Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }
    }

    [Fact]
    public void PartialReturnsPreserveTheExactIssuedLineIncludingTheLastCent()
    {
        var invoice = new Balance(500m, 100m, 600m);
        var line = new Balance(.05m, .01m, .06m);
        var first = CreditNoteRules.Calculate(.03m, line, invoice);
        Assert.Equal(new Balance(-.03m, 0m, -.03m), first);
        var last = CreditNoteRules.Calculate(.03m, new(.02m, .01m, .03m), invoice);
        Assert.Equal(new Balance(-.02m, -.01m, -.03m), last);
        Assert.Equal(-line.Net, first!.Net + last!.Net);
        Assert.Equal(-line.Vat, first.Vat + last.Vat);
        Assert.Equal(new Balance(0m, -.01m, -.01m), CreditNoteRules.Calculate(.01m, new(0, .02m, .02m), invoice));
    }

    [Fact]
    public void CreditsCannotExceedTheSpecificLineOrTheInvoiceAfterDeductions()
    {
        var original = new Balance(300, 60, 360);
        var reduced = new Balance(50, 10, 60);
        Assert.Equal(new Balance(-50, -10, -60), CreditNoteRules.Calculate(60, original, reduced));
        Assert.Null(CreditNoteRules.Calculate(60.01m, original, reduced));
        Assert.Null(CreditNoteRules.Calculate(60.01m, reduced, original));
        Assert.Null(CreditNoteRules.Calculate(60, reduced, new(50.01m, 9.99m, 60)));
        Assert.Null(CreditNoteRules.Calculate(1, original, new(0, 0, 0)));
        Assert.Null(CreditNoteRules.Calculate(1, original, new(5, -1, 4)));
        Assert.Null(CreditNoteRules.Calculate(0, original, original));
        Assert.Null(CreditNoteRules.Calculate(.011m, original, original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReprintUsesOnlyTheFrozenNoteAndNeverChangesTheSource(bool advance)
    {
        var note = advance ? Example with { SourceInvoiceItemN = null, RefundN = 1010, DocumentN = null,
            DocumentNumber = null, Quantity = 0, Name = "Аванс", Reason = "Върнат аванс" } : Example;
        var invoice = CreditNoteRules.Create(note, Guid.NewGuid(), "0000000106", "user", "Елена", DateTime.UtcNow);
        Assert.Equal(InvoiceType.Credit, invoice.InvoiceTypeN);
        Assert.Equal(InvoiceNumber.Issued, invoice.InvoiceNumberN);
        Assert.Single(invoice.History);
        Assert.Empty(invoice.Items);
        Assert.Empty(invoice.Receipts);
        Assert.Null(invoice.Advance);
        Assert.NotNull(invoice.CreditNote);
        Assert.Equal(note with { Number = invoice.Number, IssuedBy = "Елена" }, CreditNoteRules.Read(invoice));
    }

    [Fact]
    public void PairedDraftHasNoReceiptNumberUntilBothNumbersAreAllocated()
    {
        var draft = Example with { DocumentN = null, DocumentNumber = null };
        var receipt = new Document { Number = "326" };
        var invoice = CreditNoteRules.Create(draft, Guid.NewGuid(), "0000000106", "user", "Елена", DateTime.UtcNow, receipt);
        Assert.Same(receipt, invoice.CreditNote!.Document);
        Assert.Equal(receipt.Number, invoice.CreditNote.DocumentNumber);
        Assert.Null(draft.DocumentNumber);
        Assert.NotEqual(CreditNoteRules.Fingerprint(draft), CreditNoteRules.Fingerprint(draft with { SourceInvoiceN = 34 }));
        Assert.NotEqual(CreditNoteRules.Fingerprint(draft), CreditNoteRules.Fingerprint(draft with { Reason = "Отстъпка" }));
    }
}
