using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class CombinedInvoiceTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);

    private static CombinedCandidate Row(int n, decimal amount = 190, decimal paid = 0, decimal credit = 0,
        AdvanceDeduction? advance = null, int method = 1)
    {
        var item = new DocumentItem
        {
            N = 900 - n, ProductN = 50, Sku = "A-50", Name = "Маса", Unit = "бр.",
            Quantity = 1, UnitPrice = amount, UnitPriceIncludesVat = true, VatRate = 20
        };
        DocumentItem[] credits = credit == 0 ? [] : [new()
        {
            SourceDocumentItemN = item.N, ValueOnly = true, Quantity = 1,
            UnitPrice = credit, UnitPriceIncludesVat = true, VatRate = 20
        }];
        AdvanceDeduction[] deductions = advance == null ? [] : [advance];
        var draft = new InvoicePreview
        {
            CompanyN = 4, Issuer = new("Доставчик", "EIK", "111222333", "BG111222333", "Варна", "ул. Изгрев 1"),
            RecipientN = 9, BillingPartnerN = 9, Recipient = new("Клиент", "EIK", "123456789", null, "Пловдив", "ул. Пример 7"),
            InvoiceDate = Today, LastNumber = 100, Store = $"Магазин {n}",
            Receipt = new(n, n + 259, $"{n}", Today.AddDays(n - 340), advance?.Total ?? 0),
            MethodN = method, Methods = [new(1, "В брой"), new(2, "Банков превод")],
            PaymentMethod = method == 1 ? "В брой" : "Банков превод",
            Deductions = deductions, CreditNumbers = credit == 0 ? [] : ["332"],
            Totals = InvoiceDraftTotals.Calculate([item], credits).Deduct(deductions)
        };
        return new(draft, $"Обект {n}", paid, null);
    }

    private static InvoicePreview Prepare(params CombinedCandidate[] rows)
    {
        var (draft, error) = CombinedInvoice.Prepare(9, new(rows.Select(r => r.Draft.Receipt.N).ToArray(), []), null, rows);
        Assert.Null(error);
        return Assert.IsType<InvoicePreview>(draft);
    }

    private static InvoicePreview WithAdvances() => Prepare(
        Row(331, 480, 240, advance: new(11, "11", Today.AddDays(-12), 100, 20, 120) { SourceInvoiceItemN = 230 }),
        Row(330, 1200, 300, 60, new(13, "13", Today.AddDays(-12), 300, 60, 360,
            [new(14, "14", Today.AddDays(-11), -50, -10, -60)]) { SourceInvoiceItemN = 231 }));

    [Fact]
    public void SelectionRejectsInvalidOrRepeatedIdsAndChecksOutsideTheSelection()
    {
        Assert.True(new CombinedSelection([321, 324], [324, 321]).IsValid);
        Assert.False(new CombinedSelection([321], []).IsValid);
        Assert.False(new CombinedSelection([0, 321], []).IsValid);
        Assert.False(new CombinedSelection([321, 321], []).IsValid);
        Assert.False(new CombinedSelection([321, 324], [324, 324]).IsValid);
        Assert.False(new CombinedSelection([321, 324], [325]).IsValid);
    }

    [Fact]
    public void ABlockedMissingReplacedOrWrongPartyReceiptFailsTheWholeSelection()
    {
        var first = Row(321);
        var second = Row(324);
        var draft = second.Draft;
        void Reject(params CombinedCandidate[] rows)
        {
            var result = CombinedInvoice.Prepare(9, new([321, 324], []), null, rows);
            Assert.Null(result.Draft);
            Assert.NotNull(result.Error);
        }
        Reject(first);
        Reject(first, Row(325));
        Reject(first, second with { Blocked = "Приключен отчет" });
        Reject(first, second with { Draft = draft with { Number = "101" } });
        Reject(first, second with { Draft = draft with { CompanyN = 5 } });
        Reject(first, second with { Draft = draft with { RecipientN = null } });
        Reject(first, second with { Draft = draft with { BillingPartnerN = 10 } });
        Reject(first, second with { Draft = draft with { Receipt = draft.Receipt with { OrderN = first.Draft.OrderN } } });
    }

    [Fact]
    public void DifferentMethodsRequireOneExplicitActiveMethodWithoutChangingReceipts()
    {
        CombinedCandidate[] rows = [Row(321), Row(324, method: 2)];
        var selection = new CombinedSelection([321, 324], []);
        Assert.Null(CombinedInvoice.Prepare(9, selection, null, rows).Draft);
        Assert.Null(CombinedInvoice.Prepare(9, selection, 99, rows).Draft);
        var draft = Assert.IsType<InvoicePreview>(CombinedInvoice.Prepare(9, selection, 2, rows).Draft);
        Assert.Equal(2, draft.MethodN);
        Assert.Equal("Банков превод", draft.PaymentMethod);
        Assert.Equal(1, rows[0].Draft.MethodN);
    }

    [Fact]
    public void EachUnbilledAdvanceRequiresItsOwnCheckAndStaleChecksAreRejected()
    {
        var first = Row(321);
        var second = Row(324);
        var payment = new AdvancePayment(77, first.Draft.OrderN, Today.AddDays(-30), 100);
        var unbilled = first with { Draft = first.Draft with { UnbilledPayments = [payment] } };
        var deposit = second with { Draft = second.Draft with { Receipt = second.Draft.Receipt with { DepositAtIssue = 1 } } };
        var selected = new CombinedSelection([321, 324], [321, 324]);
        foreach (var n in selected.ReceiptNs)
            Assert.Null(CombinedInvoice.Prepare(9, selected with { CheckedReceiptNs = [n] }, null, [unbilled, deposit]).Draft);
        Assert.Null(CombinedInvoice.Prepare(9, selected, null, [unbilled, second]).Draft);
        var result = CombinedInvoice.Prepare(9, selected, null, [unbilled, deposit]);
        var draft = Assert.IsType<InvoicePreview>(result.Draft);
        Assert.All(draft.Parts, p => Assert.True(p.NoExternalAdvance));
        Assert.Equal(payment, Assert.Single(draft.Parts[0].UnbilledPayments!));
        Assert.Equal(380m, draft.Totals.Total);
    }

    [Fact]
    public void EqualRemaindersGiveTheCentToTheEarlierReceiptAndPreserveBothSkuLines()
    {
        var earlier = Row(321, 448, 368);
        var later = Row(324, 190, 70);
        var draft = Prepare(later, earlier);
        Assert.True(draft.Combined);
        Assert.Equal("В брой", draft.PaymentMethod);
        Assert.Equal(later.Draft.TaxDate, draft.TaxDate);
        Assert.Equal((531.67m, 106.33m, 638m), (draft.Totals.Net, draft.Totals.Vat, draft.Totals.Total));
        Assert.Equal(new[] { 321, 324 }, draft.Parts.Select(p => p.Receipt.N));
        Assert.Equal(new[] { 373.34m, 158.33m }, draft.Totals.Lines.Select(l => l.Net));
        Assert.Equal(new[] { 74.66m, 31.67m }, draft.Totals.Lines.Select(l => l.Vat));
        Assert.All(draft.Totals.Lines, l => Assert.Equal("A-50", l.Item.Sku));
        Assert.Equal(373.33m, earlier.Draft.Totals.Net);
        Assert.Equal(373.33m, Assert.Single(earlier.Draft.Totals.Lines).Net);
        Assert.Equal(new[] { 80m, 120m }, draft.Parts.Select(p => p.Due));
    }

    [Fact]
    public void ThreeReceiptsAcrossMonthsAreOrderedByDateThenNumberWithoutOverridingDifferentPaymentTerms()
    {
        var a = Row(299);
        var b = Row(321);
        var c = Row(324);
        var earlierDue = Today.AddDays(1);
        var draft = Prepare(c with { Draft = c.Draft with { DueOn = earlierDue,
            Receipt = c.Draft.Receipt with { DocumentDate = b.Draft.TaxDate } } },
            a, b with { Draft = b.Draft with { DueOn = Today.AddDays(5) } });
        Assert.Equal(new[] { 299, 321, 324 }, draft.Parts.Select(p => p.Receipt.N));
        Assert.Null(draft.DueOn);
        Assert.Equal(570m, draft.Totals.Total);
    }

    [Fact]
    public void SameDayUsesNumericReceiptOrderForCentsAndPrintingAndRetainsCommonDeadline()
    {
        var due = Today.AddDays(10);
        CombinedCandidate SameDay(int id, string number)
        {
            var row = Row(id, 190);
            return row with { Draft = row.Draft with { DueOn = due,
                Receipt = row.Draft.Receipt with { Number = number, DocumentDate = Today } } };
        }
        var draft = Prepare(SameDay(321, "10"), SameDay(322, "9"));
        var saved = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000001", "u", "Оператор", DateTime.UtcNow);
        saved.Receipts.Reverse();
        var printed = InvoiceIssuance.Read(saved);
        Assert.Equal(new[] { "9", "10" }, printed.Parts.Select(p => p.Receipt.Number));
        Assert.Equal(new[] { 158.34m, 158.33m }, printed.Totals.Lines.Select(l => l.Net));
        Assert.Equal(due, printed.DueOn);
    }

    [Fact]
    public void EarlierCreditsReduceTheSaleAndTheInvoicedAdvanceOnceInTheirOwnGroup()
    {
        var draft = WithAdvances();
        Assert.Equal((1000m, 200m, 1200m), (draft.Totals.Net, draft.Totals.Vat, draft.Totals.Total));
        Assert.Equal(1620m, draft.Parts.Sum(p => p.Sale));
        Assert.Equal(420m, draft.Deductions.Sum(a => a.RemainingTotal));
        Assert.Equal(540m, draft.Parts.Sum(p => p.Paid));
        Assert.Equal(1080m, draft.Parts.Sum(p => p.Due));
        Assert.Equal(1140m, Assert.Single(draft.Parts[0].Lines).Total);
        Assert.Equal("332", Assert.Single(draft.Parts[0].CreditNumbers));
        Assert.Empty(draft.Parts[1].CreditNumbers);
        Assert.Equal(300m, Assert.Single(draft.Parts[0].Deductions).RemainingTotal);
    }

    [Fact]
    public void FullyCoveredReceiptsCanBeCombinedButCannotDeductOneAdvanceTwice()
    {
        var advance = new AdvanceDeduction(13, "13", Today.AddDays(-25), 100, 20, 120);
        var first = Row(321, 120, 120, advance: advance);
        var second = Row(324, 120, 120, advance: advance);
        Assert.Null(CombinedInvoice.Prepare(9, new([321, 324], []), null, [first, second]).Draft);
        var draft = Prepare(first, Row(324, 120, 120, advance: advance with { InvoiceN = 14, Number = "14" }));
        Assert.Equal((0m, 0m, 0m), (draft.Totals.Net, draft.Totals.Vat, draft.Totals.Total));
    }

    [Fact]
    public void RoundingCannotBorrowVatFromAnotherSaleToCoverAnAdvance()
    {
        var first = Row(321, advance: new(13, "13", Today.AddDays(-25), 158.33m, 31.67m, 190));
        Assert.Null(InvoiceIssuance.BlockReason(first.Draft));
        var result = CombinedInvoice.Prepare(9, new([321, 324], []), null, [first, Row(324)]);
        Assert.Null(result.Draft);
        Assert.Contains("321", result.Error);
    }

    [Fact]
    public void FingerprintIsSelectionOrderIndependentAndIncludesTheOtherReceiptAndPayment()
    {
        var a = Row(321);
        var b = Row(324);
        var key = InvoiceIssuance.Fingerprint(Prepare(a, b));
        Assert.Equal(key, InvoiceIssuance.Fingerprint(Prepare(b, a)));
        Assert.NotEqual(key, InvoiceIssuance.Fingerprint(Prepare(a, b with { Paid = .01m })));
        Assert.NotEqual(key, InvoiceIssuance.Fingerprint(Prepare(a, b with { Draft = b.Draft with { CreditNumbers = ["333"] } })));
        Assert.NotEqual(key, InvoiceIssuance.Fingerprint(Prepare(a, b with { Draft = b.Draft with { Store = "Друг обект" } })));
    }

    [Fact]
    public void ReprintRestoresFrozenGroupsDespiteReverseItemAndAdvanceIds()
    {
        var draft = WithAdvances();
        var invoice = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000101", "staff", "Ива", DateTime.UnixEpoch);
        Assert.Equal(InvoiceType.Sale, invoice.InvoiceTypeN);
        Assert.Single(invoice.History);
        Assert.Equal(new[] { 330, 331 }, invoice.Receipts.Select(r => r.DocumentN));
        Assert.Equal(new int?[] { 330, 331 }, invoice.Items.Where(i => i.LineType == InvoiceLineType.Sale).Select(i => i.ReceiptDocumentN));
        Assert.Equal(new int?[] { 330, 331 }, invoice.Items.Where(i => i.LineType == InvoiceLineType.AdvanceDeduction).Select(d => d.ReceiptDocumentN));
        InvoiceLineTests.LoadAdvances(invoice, draft.Deductions);
        draft.Parts[0].CreditNumbers[0] = "99";
        draft.Parts[0].Lines[0].Item.Name = "Сменено име";
        invoice.Items.Reverse();
        invoice.Receipts.Reverse();
        var copy = InvoiceIssuance.Read(invoice);
        Assert.True(copy.Combined);
        Assert.Equal(draft.TaxDate, copy.TaxDate);
        Assert.Equal(1200m, copy.Totals.Total);
        Assert.Equal(new[] { 570, 569 }, copy.Totals.Lines.Select(l => l.Item.N));
        Assert.Equal("Маса", copy.Totals.Lines[0].Item.Name);
        Assert.Equal("332", Assert.Single(copy.Parts[0].CreditNumbers));
        Assert.Empty(copy.Parts[1].CreditNumbers);
        Assert.Equal(-60m, Assert.Single(Assert.Single(copy.Parts[0].Deductions).CreditNotes!).Total);
        Assert.Equal(11, Assert.Single(copy.Parts[1].Deductions).InvoiceN);
        Assert.Equal(draft.Parts.Select(p => p.Receipt), copy.Parts.Select(p => p.Receipt));
        Assert.NotNull(InvoiceIssuance.BlockReason(copy));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReprintCannotSilentlyDropAnUnlinkedItemOrAdvance(bool item)
    {
        var draft = WithAdvances();
        var invoice = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000101", "staff", "Ива", DateTime.UnixEpoch);
        InvoiceLineTests.LoadAdvances(invoice, draft.Deductions);
        if (item) invoice.Items[0].ReceiptDocumentN = null;
        else invoice.Items.First(i => i.LineType == InvoiceLineType.AdvanceDeduction).ReceiptDocumentN = null;
        Assert.Throws<InvalidOperationException>(() => InvoiceIssuance.Read(invoice));
    }
}
