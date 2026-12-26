using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class AdvanceCreditDeductionTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly AdvanceCredit Return = new(71, "0000000102", Today.AddDays(-1), -50m, -10m, -60m);
    private static readonly AdvanceDeduction Original = new(70, "0000000101", Today.AddDays(-2), 300m, 60m, 360m) { SourceInvoiceItemN = 130 };

    private static InvoicePreview Draft(AdvanceDeduction[] deductions, decimal deposit = 360m, decimal gross = 1200m)
    {
        var sale = new DocumentItem
        {
            N = 8, ProductN = 9, Quantity = 1, Name = "Диван", Unit = "бр.",
            UnitPrice = gross, UnitPriceIncludesVat = true, VatRate = 20m
        };
        return new InvoicePreview
        {
            CompanyN = 1, Issuer = new("Издател", "EIK", "111222333", "BG111222333", "Варна", "ул. Изгрев 1"),
            RecipientN = 9, BillingPartnerN = 9, Recipient = new("Клиент", "EIK", "123456789", null, "Пловдив", "ул. Пример 7"),
            InvoiceDate = Today, LastNumber = 102, MethodN = 1, PaymentMethod = "В брой",
            Receipt = new(47, 24, "8", Today, deposit), Store = "Магазин", CreditNumbers = [],
            Deductions = deductions, Totals = InvoiceDraftTotals.Calculate([sale], []).Deduct(deductions)
        };
    }

    [Fact]
    public void SaleDeductsOnlyTheRemainingAdvanceAndReprintsBothOriginalNumbers()
    {
        var advance = Original with { CreditNotes = [Return] };
        var draft = Draft([advance]);
        Assert.False(draft.NeedsAdvanceCheck);
        Assert.Null(InvoiceIssuance.BlockReason(draft));
        Assert.Equal((250m, 50m, 300m), (advance.RemainingNet, advance.RemainingVat, advance.RemainingTotal));
        Assert.Equal((750m, 150m, 900m), (draft.Totals.Net, draft.Totals.Vat, draft.Totals.Total));
        var invoice = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000103", "staff", "Ива", DateTime.UnixEpoch);
        var snapshot = Assert.Single(invoice.Items, l => l.LineType == InvoiceLineType.AdvanceDeduction);
        Assert.Equal((-250m, -50m, -300m), (snapshot.NetAmount, snapshot.VatAmount, snapshot.TotalAmount));
        Assert.Equal(Original.SourceInvoiceItemN, snapshot.SourceInvoiceItemN);
        Assert.NotNull(snapshot.Details!.CreditNotes);
        InvoiceLineTests.LoadAdvances(invoice, Original);
        Assert.Equal(360m, snapshot.SourceInvoiceItem!.TotalAmount);
        advance.CreditNotes![0] = Return with { Number = "Друг номер" };
        var saved = Assert.Single(InvoiceIssuance.Read(invoice).Deductions);
        Assert.Equal(Original.Number, saved.Number);
        Assert.Equal(Return, Assert.Single(saved.CreditNotes!));
        Assert.Equal(300m, saved.RemainingTotal);
    }

    [Fact]
    public void FullRefundPreservesOriginalDepositCoverageWithoutReducingTheSale()
    {
        var second = new AdvanceCredit(72, "0000000103", Today, -250m, -50m, -300m);
        var advance = Original with { CreditNotes = [Return, second] };
        var draft = Draft([advance]);
        Assert.False(draft.NeedsAdvanceCheck);
        Assert.Null(InvoiceIssuance.BlockReason(draft));
        Assert.Equal((1000m, 200m, 1200m), (draft.Totals.Net, draft.Totals.Vat, draft.Totals.Total));
        var invoice = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000104", "staff", "Ива", DateTime.UnixEpoch);
        InvoiceLineTests.LoadAdvances(invoice, Original);
        Assert.Equal(0m, Assert.Single(invoice.Items, l => l.LineType == InvoiceLineType.AdvanceDeduction).TotalAmount);
        Assert.Equal(0m, Assert.Single(InvoiceIssuance.Read(invoice).Deductions).RemainingTotal);
        Assert.True(Draft([advance], deposit: 360.01m).NeedsAdvanceCheck);
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft([advance], gross: 0m)));
    }

    [Fact]
    public void SeveralCreditsKeepThePrintedRoundingAndCanExactlyCoverTheSale()
    {
        var a = new AdvanceCredit(71, "0000000102", Today, -10.03m, -2m, -12.03m);
        var b = new AdvanceCredit(72, "0000000103", Today, -5.03m, -1m, -6.03m);
        var advance = Original with { CreditNotes = [a, b] };
        Assert.Equal((284.94m, 57m, 341.94m), (advance.RemainingNet, advance.RemainingVat, advance.RemainingTotal));
        var full = Draft([Original with { CreditNotes = [Return] }], gross: 300m);
        Assert.Equal((0m, 0m, 0m), (full.Totals.Net, full.Totals.Vat, full.Totals.Total));
        Assert.Null(InvoiceIssuance.BlockReason(full));
    }

    [Fact]
    public void AChangedCreditInvalidatesTheReviewedDraftEvenAtIdenticalAmounts()
    {
        var advance = Original with { CreditNotes = [Return] };
        var draft = Draft([advance]);
        var key = InvoiceIssuance.Fingerprint(draft);
        advance.CreditNotes![0] = Return with { InvoiceN = 72 };
        Assert.NotEqual(key, InvoiceIssuance.Fingerprint(draft));
        advance.CreditNotes[0] = Return with { Net = -40m, Vat = -8m, Total = -48m };
        Assert.NotNull(InvoiceIssuance.BlockReason(draft));
    }

    [Fact]
    public void RejectsWrongSignUnbalancedFutureOrExcessiveCredits()
    {
        foreach (var invalid in new[]
        {
            Return with { Net = 50m, Vat = 10m, Total = 60m },
            Return with { Net = -49.99m },
            Return with { InvoiceDate = Today.AddDays(1) },
            Return with { InvoiceDate = Original.InvoiceDate.AddDays(-1) },
            Return with { Net = -300.01m, Vat = -59.99m, Total = -360m },
            Return with { Net = -300m, Vat = -60.01m, Total = -360.01m }
        })
            Assert.NotNull(InvoiceIssuance.BlockReason(Draft([Original with { CreditNotes = [invalid] }])));
    }

    [Fact]
    public void RejectsReuseOfTheSameCreditAgainstOneOrTwoAdvances()
    {
        var first = Original with { CreditNotes = [Return] };
        var second = first with { InvoiceN = 69, Number = "0000000100" };
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft([first, second])));
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft([first with { CreditNotes = [Return, Return] }])));
    }
}
