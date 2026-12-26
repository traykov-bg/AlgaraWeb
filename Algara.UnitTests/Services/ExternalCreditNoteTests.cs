using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class ExternalCreditNoteTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly PreparedPrivateDocument Original = new([1, 2, 3], ".pdf");

    private static CreditNotePreview Note => new(1, 2,
        new("Доставчик", "EIK", "111111111", "BG111111111", "Варна", "Дунав 1"),
        new("Получател", "EIK", "222222222", null, "София", "Дунав 2"),
        584, 33, "0000000110", Today.AddDays(-2), 104, "327", 101, null, Today, Today.AddDays(-2),
        "Отстъпка за доставката", "Доставка", null, "бр.", 0, 20, -50, -10, -60, 1, "В брой")
        { IsService = true };

    private static ExternalCreditNotePage Page => new(Note, 112, 780, true, 325, "325", null, 1080, 360, null, []);
    private static ExternalCreditNoteInput Input => new("0000000115", Today.AddDays(-1), 60, "Намаление на доставката");
    private static Invoice Save(ExternalCreditNotePage page, ExternalCreditNoteInput input) =>
        ExternalCreditNoteRules.Create(page, input, Id, Original, "actor", "Елена", DateTime.UtcNow);

    [Theory]
    [InlineData(-3, -2, -3, false)]
    [InlineData(-3, -2, -2, true)]
    [InlineData(-1, -2, -2, false)]
    [InlineData(-1, -2, -1, true)]
    [InlineData(-2, -2, 0, true)]
    [InlineData(-2, -2, 1, false)]
    public void OriginalMustFollowBothTheInvoiceAndTheCorrection(int source, int correction, int issue, bool expected)
    {
        var note = Note with { SourceDate = Today.AddDays(source), TaxDate = Today.AddDays(correction) };
        var error = ExternalCreditNoteRules.Validate(Page with { Note = note }, Input with { Date = Today.AddDays(issue) });
        Assert.Equal(expected, error == null);
    }

    [Fact]
    public void OneSourceFullAmountNumberAndReasonAreRequired()
    {
        var page = Page;
        Assert.Null(ExternalCreditNoteRules.Validate(page, Input));
        foreach (var amount in new[] { -60m, 0m, 59.99m, 60.01m })
            Assert.NotNull(ExternalCreditNoteRules.Validate(page, Input with { Amount = amount }));
        foreach (var number in new[] { "0000000000", "7", "000000010x", "10000000000" })
            Assert.NotNull(ExternalCreditNoteRules.Validate(page, Input with { Number = number }));
        foreach (var reason in new[] { "", "  ", new string('а', 501) })
            Assert.NotNull(ExternalCreditNoteRules.Validate(page, Input with { Reason = reason }));
        Assert.Null(ExternalCreditNoteRules.Validate(page, Input with { Reason = new string('а', 500) }));
        Assert.NotNull(ExternalCreditNoteRules.Validate(page with { Note = Note with { RefundN = 184 } }, Input));
        Assert.NotNull(ExternalCreditNoteRules.Validate(page with { Note = Note with { DocumentN = null } }, Input));
        Assert.NotNull(ExternalCreditNoteRules.Validate(page with { OtherNotes = [new(31, "0000000111", Today, -721)] }, Input));
    }

    [Fact]
    public void IssuedDebitsIncreaseTheExternalCreditLimitAndInvalidateTheOldReview()
    {
        var original = Page with { SourceTotal = 0m };
        var page = original with { DebitedAmount = 60m };
        Assert.NotEqual(ExternalCreditNoteRules.Request(original, Id), ExternalCreditNoteRules.Request(page, Id));
        Assert.Null(ExternalCreditNoteRules.Validate(page, Input));
        Assert.NotNull(ExternalCreditNoteRules.Validate(page with { DebitedAmount = 59.99m }, Input));
        Assert.NotNull(ExternalCreditNoteRules.Validate(page with { OtherNotes = [new(35, "0000000113", Today, -.01m)] }, Input));
        Assert.NotNull(ExternalCreditNoteRules.Validate(page with { ReceiptAfterCredit = -.01m }, Input));
        var refund = page with { Note = Note with { DocumentN = null, RefundN = 184 } };
        Assert.NotNull(ExternalCreditNoteRules.Validate(refund, Input));
    }

    [Theory]
    [InlineData("0000000115", 112L, 115L)]
    [InlineData("0000000108", 112L, 112L)]
    [InlineData("0000000001", 0L, 1L)]
    [InlineData("0000000115", 9999999999L, 9999999999L)]
    public void PreserveTheOriginalReceiptAndRegisterTheOriginalNumber(string number, long last, long next)
    {
        var input = Input with { Number = number };
        var page = Page with { LastNumber = last };
        var invoice = Save(page, input);
        Assert.Equal(Note with { Number = number, IssuedBy = "Елена", Reason = input.Reason, InvoiceDate = input.Date },
            CreditNoteRules.Read(invoice));
        Assert.Equal(-60, invoice.TotalAmount);
        Assert.Equal(720, page.SourceTotal + invoice.TotalAmount);
        Assert.Equal(720, page.OrderTotal - page.Paid);
        var line = Assert.Single(invoice.Items);
        Assert.Equal(InvoiceLineType.Credit, line.LineType);
        Assert.Equal(Note.SourceInvoiceItemN, line.SourceInvoiceItemN);
        Assert.Equal(0, line.Quantity);
        Assert.Equal(-50m, line.UnitPrice);
        Assert.True(line.IsService);
        Assert.Equal((-50m, -10m, -60m), (line.NetAmount, line.VatAmount, line.TotalAmount));
        Assert.Empty(invoice.Receipts);
        var link = Assert.IsType<InvoiceDetail>(invoice.Details);
        Assert.Equal(InvoiceType.Credit, link.InvoiceTypeN);
        Assert.Equal(104, link.DocumentN);
        Assert.Null(link.PaymentN);
        Assert.Null(link.AdvanceFile);
        Assert.Equal(Original.Contents, link.CreditFile!.Contents);
        Assert.Equal($"Кредитно-известие-{number}.pdf", link.CreditFile.FileName);
        var entry = Assert.Single(invoice.History);
        Assert.Equal("ExternalCreditNoteRegistered", entry.Action);
        using var details = JsonDocument.Parse(entry.Details!);
        Assert.Equal(last, details.RootElement.GetProperty("PreviousLastNumber").GetInt64());
        Assert.Equal(next, details.RootElement.GetProperty("LastNumber").GetInt64());
    }

    [Fact]
    public void FinalRefundConsumesTheExactRemainingNetAndVat()
    {
        var refund = Note with { RefundN = 184, DocumentN = null, DocumentNumber = null,
            SourceInvoiceItemN = null, AdvanceItemN = 119, Name = "Аванс", Net = -41.66m, Vat = -8.34m, Total = -50m };
        var page = Page with { Note = refund, SourceTotal = 100, PaymentN = 175,
            SaleN = null, SaleNumber = null, OtherNotes = [new(30, "0000000111", Today.AddDays(-1), -50)] };
        var input = Input with { Amount = 50, Reason = "Върнат остатък от аванса" };
        Assert.Null(ExternalCreditNoteRules.Validate(page, input));
        var invoice = Save(page, input);
        Assert.Null(invoice.Details!.DocumentN);
        Assert.Equal(184L, invoice.Details.PaymentN);
        var line = Assert.Single(invoice.Items);
        Assert.Equal(InvoiceLineType.Credit, line.LineType);
        Assert.Equal(refund.AdvanceItemN, line.SourceInvoiceItemN);
        Assert.Equal((-41.66m, -8.34m, -50m), (line.NetAmount, line.VatAmount, line.TotalAmount));
        var read = CreditNoteRules.Read(invoice);
        Assert.Equal(refund.AdvanceItemN, read.AdvanceItemN);
        Assert.Null(read.SourceInvoiceItemN);
        Assert.Equal(0m, 83.33m - 41.67m + invoice.NetAmount);
        Assert.Equal(0m, 16.67m - 8.33m + invoice.VatAmount);
    }

    [Fact]
    public void CombinedInvoiceShowsBothTheFullInvoiceAndTheSelectedReceiptBalance()
    {
        var page = Page with
        {
            SourceExternal = false, ReceiptTotal = 100m, ReceiptAfterCredit = 40m,
            OtherNotes = [new(31, "0000000111", Today, -120m, 582)]
        };
        Assert.Null(ExternalCreditNoteRules.Validate(page, Input));
        Assert.NotNull(ExternalCreditNoteRules.Validate(page with { ReceiptAfterCredit = -.01m }, Input));
        var request = ExternalCreditNoteRules.Request(page, Id);
        Assert.NotEqual(request, ExternalCreditNoteRules.Request(page with { ReceiptAfterCredit = 39m }, Id));
        Assert.NotEqual(request, ExternalCreditNoteRules.Request(page with { SaleN = 326 }, Id));
        Assert.Equal(600m, page.SourceTotal + page.OtherNotes.Sum(n => n.Total) + page.Note.Total);
    }

    [Fact]
    public void StaleReviewAndChangedReplayAreRejectedEvenForEqualAmounts()
    {
        var page = Page;
        var request = ExternalCreditNoteRules.Request(page, Id);
        Assert.Equal(request, ExternalCreditNoteRules.Request(page with { LastNumber = 114 }, Id));
        Assert.NotEqual(request, ExternalCreditNoteRules.Request(page with { Paid = 361 }, Id));
        Assert.NotEqual(request, ExternalCreditNoteRules.Request(page with { Note = Note with { SourceInvoiceN = 35 } }, Id));
        Assert.NotEqual(request, ExternalCreditNoteRules.Request(page with { OtherNotes = [new(30, "0000000111", Today, -1)] }, Id));
        var invoice = Save(page, Input);
        bool Same(ExternalCreditNoteInput input, PreparedPrivateDocument? file = null, string actor = "actor") =>
            ExternalCreditNoteRules.Matches(invoice, request, input, file ?? Original, actor);
        Assert.True(Same(Input));
        Assert.False(Same(Input, actor: "other"));
        Assert.False(Same(Input, new([1, 2, 4], ".pdf")));
        Assert.False(Same(Input, new([1, 2, 3], ".png")));
        Assert.False(Same(Input with { Number = "0000000116" }));
        Assert.False(Same(Input with { Reason = "Друга причина" }));
        Assert.False(Same(Input with { Date = Today }));
        Assert.False(Same(Input with { Amount = 61 }));
        Assert.False(ExternalCreditNoteRules.Matches(invoice, request with { DocumentN = 105 }, Input, Original, "actor"));
    }
}
