using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using static Algara.Web.Services.Warehouse.InvoiceIssuance;

namespace Algara.UnitTests.Services;

public sealed class AdvanceInvoiceTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly InvoiceParty Issuer = new("Издател", "EIK", "111222333", "BG111222333", "Варна", "ул. Изгрев 1");
    private static readonly InvoiceParty Customer = new("Клиент", "EIK", "123456789", null, "Пловдив", "ул. Пример 7");
    private static readonly AdvancePayment Payment = new(5_000_000_001L, 24, Today.AddDays(-5), 120.03m);
    private static readonly AdvanceDeduction First = new(51, "0000000101", Today.AddDays(-4), 10.03m, 2m, 12.03m) { SourceInvoiceItemN = 101 };
    private static readonly AdvanceDeduction Second = new(52, "0000000102", Today.AddDays(-2), 5.03m, 1m, 6.03m) { SourceInvoiceItemN = 102 };

    private static AdvancePreview Advance(AdvancePayment? payment = null, InvoiceDraftTotals? totals = null,
        string name = "Аванс по поръчка №24", string method = "Банков превод", int methodN = 2,
        long lastNumber = 100, string? conflict = null) => new()
    {
        CompanyN = 4, Issuer = Issuer, RecipientN = 12, BillingPartnerN = 9, Recipient = Customer,
        InvoiceDate = Today, LastNumber = lastNumber, MethodN = methodN, PaymentMethod = method,
        Name = name, Payment = payment ?? Payment, Totals = totals ?? InvoiceDraftTotals.ForAdvance((payment ?? Payment).Amount),
        Conflict = conflict
    };

    private static InvoicePreview Final(AdvanceDeduction[]? deductions = null, decimal gross = 120m,
        decimal deposit = 0m, AdvancePayment[]? unbilled = null, bool checkedLegacy = false, string? conflict = null)
    {
        var sale = new DocumentItem
        {
            N = 83, ProductN = 10, Quantity = 1, Name = "Стол", Unit = "бр.",
            UnitPrice = gross, UnitPriceIncludesVat = true, VatRate = 20m
        };
        return new InvoicePreview
        {
            CompanyN = 4, Issuer = Issuer, RecipientN = 12, BillingPartnerN = 9, Recipient = Customer,
            InvoiceDate = Today, LastNumber = 102, MethodN = 1, PaymentMethod = "В брой",
            Receipt = new(47, 24, "8", Today.AddDays(-1), deposit), Store = "Магазин", CreditNumbers = [],
            Deductions = deductions ?? [], UnbilledPayments = unbilled ?? [], NoExternalAdvance = checkedLegacy,
            Totals = InvoiceDraftTotals.Calculate([sale], []).Deduct(deductions ?? []), Conflict = conflict
        };
    }

    [Fact]
    public void AdvanceUsesPaymentDateAndFullAmountWithoutIssuingGoodsOrRecordingAnotherPayment()
    {
        var draft = Advance();
        Assert.Null(BlockReason(draft));
        var id = Guid.NewGuid();
        var invoice = Create(draft, id, "0000000101", "staff", "Ива", DateTime.UnixEpoch);
        Assert.Equal((InvoiceType.Advance, InvoiceNumber.Issued, DocumentDirection.Outgoing),
            (invoice.InvoiceTypeN, invoice.InvoiceNumberN, invoice.Direction));
        Assert.Equal((Today, Payment.PaidOn, 9), (invoice.InvoiceDate, invoice.TaxDate, invoice.PartnerN));
        Assert.Equal((100.03m, 20m, 120.03m), (invoice.NetAmount, invoice.VatAmount, invoice.TotalAmount));
        Assert.Equal(draft.MethodN, invoice.PayType);
        Assert.Equal(id, invoice.SubmissionId);
        Assert.Null(invoice.DueOn);
        var row = Assert.Single(invoice.Items);
        Assert.Equal(InvoiceLineType.Advance, row.LineType);
        Assert.Equal((100.03m, 20m, 120.03m), (row.NetAmount, row.VatAmount, row.TotalAmount));
        Assert.Empty(invoice.Receipts);
        var link = Assert.IsType<InvoiceDetail>(invoice.Details);
        Assert.Equal((Payment.N, Payment.OrderN, draft.Name, 20m), (link.PaymentN!.Value, link.OrderN!.Value, row.Name, row.VatRate));
        Assert.Null(link.Payment);
        var audit = Assert.Single(invoice.History);
        Assert.Equal("Issued", audit.Action);
        using var details = JsonDocument.Parse(audit.Details!);
        Assert.Equal(Payment, details.RootElement.GetProperty("Payment").Deserialize<AdvancePayment>());
    }

    [Fact]
    public void AdvanceReprintUsesTheOriginalSnapshotsEvenWhenLivePaymentAndOrderDiffer()
    {
        var invoice = Create(Advance(), Guid.NewGuid(), "0000000101", "staff", "Ива", DateTime.UnixEpoch);
        invoice.Details!.Payment = new OrderPayment { Amount = 1m, PaidOn = Today, MethodName = "Карта" };
        invoice.Details.Order = new Order { TotalAmount = 20m, ContactName = "Променен клиент" };
        var copy = ReadAdvance(invoice);
        Assert.Equal(Payment, copy.Payment);
        Assert.Equal(("0000000101", "Ива", "Банков превод"), (copy.Number, copy.IssuedBy, copy.PaymentMethod));
        Assert.Equal("Аванс по поръчка №24", copy.Name);
        Assert.Equal((100.03m, 20m, 120.03m), (copy.Totals.Net, copy.Totals.Vat, copy.Totals.Total));
        Assert.Equal(Issuer, copy.Issuer);
        Assert.Equal(Customer, copy.Recipient);
        Assert.NotNull(BlockReason(copy));
        Assert.Throws<InvalidOperationException>(() => ReadAdvance(new Invoice()));
    }

    [Fact]
    public void AdvanceFingerprintBindsTheExactPaymentAndPrintedDetailsButNotTheNextNumber()
    {
        var key = Fingerprint(Advance());
        Assert.Equal(key, Fingerprint(Advance(lastNumber: 101)));
        Assert.NotEqual(key, Fingerprint(Advance(Payment with { N = Payment.N + 1 })));
        Assert.NotEqual(key, Fingerprint(Advance(Payment with { OrderN = 25 })));
        Assert.NotEqual(key, Fingerprint(Advance(Payment with { PaidOn = Today })));
        Assert.NotEqual(key, Fingerprint(Advance(Payment with { Amount = Payment.Amount - .01m })));
        Assert.NotEqual(key, Fingerprint(Advance(methodN: 3)));
        Assert.NotEqual(key, Fingerprint(Advance(method: "Карта")));
        Assert.NotEqual(key, Fingerprint(Advance(name: "Друг аванс")));
    }

    [Fact]
    public void AdvanceRejectsInvalidSourcesAndForgedTotalsEvenAtTheSameGrossAmount()
    {
        Assert.NotNull(BlockReason(Advance(Payment with { N = 0 })));
        Assert.NotNull(BlockReason(Advance(Payment with { OrderN = 0 })));
        Assert.NotNull(BlockReason(Advance(Payment with { Amount = 0m })));
        Assert.NotNull(BlockReason(Advance(Payment with { Amount = -1m })));
        Assert.NotNull(BlockReason(Advance(Payment with { Amount = 0.001m })));
        Assert.NotNull(BlockReason(Advance(Payment with { PaidOn = default })));
        Assert.NotNull(BlockReason(Advance(Payment with { Transferred = true })));
        Assert.NotNull(BlockReason(Advance(Payment with { PaidOn = Today.AddDays(1) })));
        Assert.NotNull(BlockReason(Advance(name: " ")));
        Assert.NotNull(BlockReason(Advance(totals: InvoiceDraftTotals.ForAdvance(120m))));
        Assert.NotNull(BlockReason(Advance(totals: new([], 100.02m, 20.01m, 120.03m))));
        Assert.NotNull(BlockReason(Advance(totals: Final(gross: Payment.Amount).Totals)));
        Assert.Equal("Корекция", BlockReason(Advance(conflict: "Корекция")));
    }

    [Fact]
    public void FinalDeductsEachPrintedBasisOnceAndKeepsTheOriginalGoodsLine()
    {
        // Each advance rounded up by half a cent. Recomputing net from their sum would lose a cent.
        var draft = Final([First, Second], deposit: 18.06m);
        Assert.False(draft.NeedsAdvanceCheck);
        Assert.Null(BlockReason(draft));
        var invoice = Create(draft, Guid.NewGuid(), "0000000103", "staff", "Ива", DateTime.UnixEpoch);
        Assert.Equal(InvoiceType.Sale, invoice.InvoiceTypeN);
        Assert.Null(invoice.Details);
        Assert.Equal(18.06m, Assert.Single(invoice.Receipts).DepositAtIssue);
        Assert.Equal(120m, Assert.Single(invoice.Items, i => i.LineType == InvoiceLineType.Sale).TotalAmount);
        Assert.Equal(new[] { -12.03m, -6.03m }, invoice.Items.Where(i => i.LineType == InvoiceLineType.AdvanceDeduction).Select(i => i.TotalAmount));
        Assert.Equal(invoice.TotalAmount, invoice.Items.Sum(i => i.TotalAmount));
        InvoiceLineTests.LoadAdvances(invoice, First, Second);
        Assert.Equal((84.94m, 17m, 101.94m), (invoice.NetAmount, invoice.VatAmount, invoice.TotalAmount));
        draft.Deductions[0] = First with { Number = "Променен номер" };
        invoice.Items.Reverse();
        var copy = Read(invoice);
        Assert.Equal(new[] { First, Second }, copy.Deductions);
        Assert.Equal((84.94m, 17m, 101.94m), (copy.Totals.Net, copy.Totals.Vat, copy.Totals.Total));
        Assert.Equal(120m, Assert.Single(copy.Totals.Lines).Total);
    }

    [Fact]
    public void OnlyAnAdvanceCoveringAllComponentsAllowsAZeroBalance()
    {
        var full = Final([First], gross: First.Total);
        Assert.Equal((0m, 0m, 0m), (full.Totals.Net, full.Totals.Vat, full.Totals.Total));
        Assert.Null(BlockReason(full));
        Assert.NotNull(BlockReason(Final(gross: 0m)));
        Assert.NotNull(BlockReason(Final([First], gross: First.Total - .01m)));
        var rounding = Final([First, Second], gross: 18.06m);
        Assert.Equal((-.01m, .01m, 0m), (rounding.Totals.Net, rounding.Totals.Vat, rounding.Totals.Total));
        Assert.NotNull(BlockReason(rounding));
    }

    [Fact]
    public void APositiveBalanceCannotHideNegativeVatAfterRounding()
    {
        var sale = Final([
            First with { Vat = 2.01m, Total = 12.04m },
            Second with { Vat = 1.01m, Total = 6.04m }
        ], gross: 18.09m);
        Assert.Equal((.02m, -.01m, .01m), (sale.Totals.Net, sale.Totals.Vat, sale.Totals.Total));
        Assert.NotNull(BlockReason(sale));
    }

    [Fact]
    public void ManualReviewCoversLegacyDepositsAndVoluntaryPrepaymentsButNeverOverridesConflicts()
    {
        Assert.NotNull(BlockReason(Final([First], deposit: First.Total + .01m)));
        var voluntary = Payment with { Amount = 15m };
        Assert.NotNull(BlockReason(Final(unbilled: [voluntary])));
        var reviewed = Final([First], deposit: 20m, unbilled: [voluntary], checkedLegacy: true);
        Assert.Null(BlockReason(reviewed));
        var invoice = Create(reviewed, Guid.NewGuid(), "0000000103", "staff", "Ива", DateTime.UnixEpoch);
        Assert.Equal(107.97m, invoice.TotalAmount);
        using var audit = JsonDocument.Parse(Assert.Single(invoice.History).Details!);
        Assert.True(audit.RootElement.GetProperty("NoExternalAdvance").GetBoolean());
        Assert.Equal(voluntary, Assert.Single(audit.RootElement.GetProperty("UnbilledPayments").Deserialize<AdvancePayment[]>()!));
        Assert.Equal("Възстановяване", BlockReason(Final([First], checkedLegacy: true, conflict: "Възстановяване")));
    }

    [Fact]
    public void FinalFingerprintInvalidatesChangedAdvanceLinksAndManualReviewAtUnchangedTotals()
    {
        var key = Fingerprint(Final([First]));
        Assert.NotEqual(key, Fingerprint(Final([First with { InvoiceN = 99 }])));
        Assert.NotEqual(key, Fingerprint(Final([First with { Number = "0000000099" }])));
        Assert.NotEqual(key, Fingerprint(Final([First with { InvoiceDate = Today.AddDays(-3) }])));
        var payment = Payment with { Amount = 15m };
        var checkedKey = Fingerprint(Final(unbilled: [payment], checkedLegacy: true));
        Assert.NotEqual(checkedKey, Fingerprint(Final(unbilled: [payment])));
        Assert.NotEqual(checkedKey, Fingerprint(Final(unbilled: [payment with { N = 123 }], checkedLegacy: true)));
    }

    [Fact]
    public void FinalRejectsDuplicateInvalidAndStaleDeductionData()
    {
        Assert.NotNull(BlockReason(Final([First, First])));
        Assert.NotNull(BlockReason(Final([First with { InvoiceN = 0 }])));
        Assert.NotNull(BlockReason(Final([First with { Number = " " }])));
        Assert.NotNull(BlockReason(Final([First with { InvoiceDate = Today.AddDays(1) }])));
        Assert.NotNull(BlockReason(Final([First with { Net = First.Net - .01m }])));
        var stale = Final([First]);
        stale.Deductions[0] = Second;
        Assert.NotNull(BlockReason(stale));
    }
}
