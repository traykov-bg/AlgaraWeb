using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class ExternalSaleTests
{
    private static readonly DateOnly Handover = new(2026, 12, 21);
    private static readonly DateOnly Original = Handover.AddDays(1);
    private static readonly DateOnly Today = Handover.AddDays(3);
    private static readonly AdvanceDeduction Advance = new(98, "0000000098", Handover.AddDays(-6), 300, 60, 360) { SourceInvoiceItemN = 120 };
    private static readonly Guid Id = Guid.NewGuid();

    private static DocumentItem Line(int id, string name, int qty, decimal unit) => new()
    {
        N = id, Name = name, Quantity = qty, UnitPrice = unit, VatRate = 20, UnitPriceIncludesVat = true
    };

    private static ExternalSaleCredit Credit(int n, int itemN, decimal amount, DateOnly? date = null, bool returned = false)
    {
        var item = Line(n, "Артикул", 1, amount);
        item.ValueOnly = !returned;
        item.SourceDocumentItemN = itemN;
        return new(n, n.ToString(), date ?? Original, "Корекция", item);
    }

    private static ExternalSalePage Page(ExternalSaleCredit[]? credits = null, AdvanceDeduction[]? advances = null)
    {
        credits ??= [];
        advances ??= [Advance];
        var lines = new[] { Line(1, "Диван", 1, 900), Line(2, "Стол", 2, 120), Line(3, "Доставка", 1, 60) };
        lines[2].IsService = true;
        var draft = new InvoicePreview
        {
            CompanyN = 9, Issuer = new("Издател", "ЕИК", "123", "BG123", "Пловдив", "ул. Люлякова 3"),
            RecipientN = 10, BillingPartnerN = 8, Recipient = new("Получател", "ЕИК", "456", null, "София", "ул. Рила 3"),
            MethodN = 1, PaymentMethod = "В брой", Methods = [new(1, "В брой"), new(2, "Банка")],
            InvoiceDate = Today, LastNumber = 105, Receipt = new(23, 584, "325", Handover, 0),
            Store = "Магазин", CreditNumbers = [], Deductions = advances,
            Totals = InvoiceDraftTotals.Calculate(lines, []).Deduct(advances)
        };
        return new(draft, credits, 1200 - credits.Sum(c => c.Amount), advances.Sum(a => a.RemainingTotal));
    }

    private static ExternalSaleInput Input(decimal amount = 840, params (int Id, string State)[] selections) =>
        new("0000000110", Original, amount, 2, false, false, selections.ToDictionary(x => x.Id, x => x.State));

    private static InvoicePreview Accept(ExternalSalePage page, ExternalSaleInput input)
    {
        var (sale, error) = ExternalSaleRules.Review(page, input);
        Assert.Null(error);
        return Assert.IsType<InvoicePreview>(sale);
    }

    private static void Reject(ExternalSalePage page, ExternalSaleInput input)
    {
        var (sale, error) = ExternalSaleRules.Review(page, input);
        Assert.Null(sale);
        Assert.NotEmpty(error!);
    }

    [Fact]
    public void SameDayEqualCreditsKeepOnlyTheChosenLineAndLeaveCurrentBalanceUnchanged()
    {
        var page = Page([Credit(326, 1, 60), Credit(327, 3, 60)]);
        var sofa = Accept(page, Input(780, (326, "included"), (327, "pending")));
        var delivery = Accept(page, Input(780, (326, "pending"), (327, "included")));
        Assert.Equal(720, page.CurrentTotal - page.Paid);
        Assert.Equal(840, page.Draft.Totals.Total);
        Assert.Empty(page.Draft.CreditNumbers);
        Assert.Equal("326", Assert.Single(sofa.CreditNumbers));
        Assert.Equal("327", Assert.Single(delivery.CreditNumbers));
        Assert.Equal(840, sofa.Totals.Lines[0].Total);
        Assert.Equal(900, delivery.Totals.Lines[0].Total);
        Assert.Equal(2, delivery.Totals.Lines.Count);
        Assert.Equal((650m, 130m, 780m), (sofa.Totals.Net, sofa.Totals.Vat, sofa.Totals.Total));
        Assert.Equal(Original, sofa.InvoiceDate);
        Assert.Equal(Handover, sofa.TaxDate);
        Assert.Equal("Банка", sofa.PaymentMethod);
        Assert.Equal("В брой", page.Draft.PaymentMethod);
    }

    [Fact]
    public void EarlierReceiptsAreExplicitAndLaterOnesCannotBeMovedIntoTheOriginal()
    {
        var page = Page([Credit(326, 1, 60, Handover), Credit(327, 2, 120, Today, true)]);
        Assert.Empty(Accept(page, Input(840, (326, "pending"))).CreditNumbers);
        Assert.Equal("326", Assert.Single(Accept(page, Input(780, (326, "included"))).CreditNumbers));
        Reject(page, Input());
        Reject(page, Input(840, (326, "invalid")));
        Reject(page, Input(840, (900, "pending")));
        Reject(page, Input(660, (326, "included"), (327, "included")));
        Reject(page, Input(840, (326, "pending"), (327, "pending")));
        Reject(page, Input(840, (326, "pending")) with { Date = Today });
        Reject(page, Input(780, (326, "pending")));
    }

    [Fact]
    public void ReturningAUnitAfterAReductionRequiresThePriceThatWasUsedForTheReturn()
    {
        var page = Page([Credit(326, 2, 20), Credit(327, 2, 110, returned: true)]);
        Reject(page, Input(730, (326, "pending"), (327, "included")));
        var sale = Accept(page, Input(710, (326, "included"), (327, "included")));
        Assert.Equal(110m, sale.Totals.Lines[1].Total);
        Assert.Equal(1, sale.Totals.Lines[1].Quantity);
        Assert.True(sale.Totals.Lines[1].Adjusted);
    }

    [Fact]
    public void PositiveOriginalRemainsAvailableEvenAfterCompleteReturn()
    {
        var page = Page([Credit(326, 1, 900, Today), Credit(327, 2, 240, Today), Credit(328, 3, 60, Today)], []);
        Assert.Equal(0, page.CurrentTotal);
        Assert.Equal(1200, Accept(page, Input(1200)).Totals.Total);
        var order = new Order { N = 584, Status = OrderStatus.Delivered, TotalAmount = 1200, CreditedAmount = 1200 };
        var receipt = new Document { N = 23, OrderN = order.N, DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing };
        var documents = new[] { receipt }.AsQueryable();
        var orders = new[] { order }.AsQueryable();
        var invoices = new List<InvoiceReceipt>();
        Assert.Empty(SalesQueries.ReceiptsForInvoice(documents, orders, invoices.AsQueryable()));
        Assert.Single(SalesQueries.ReceiptsForInvoice(documents, orders, invoices.AsQueryable(), true));
        invoices.Add(new InvoiceReceipt { DocumentN = receipt.N });
        Assert.Empty(SalesQueries.ReceiptsForInvoice(documents, orders, invoices.AsQueryable(), true));
    }

    [Fact]
    public void CorrectionsOfAdvancesMustExistByTheOriginalDateAndRetainTheExactTaxSplit()
    {
        var note = new AdvanceCredit(99, "0000000099", Original, -50m, -10m, -60m);
        var other = new AdvanceDeduction(101, "0000000101", Handover, 199.99m, 40m, 239.99m);
        var page = Page(advances: [Advance with { CreditNotes = [note] }, other]);
        var sale = Accept(page, Input(660.01m));
        Assert.Equal((550.01m, 110m), (sale.Totals.Net, sale.Totals.Vat));
        Reject(page, Input(660.01m) with { Date = Handover });
        Reject(Page(advances: [Advance with { InvoiceDate = Today }]), Input());
    }

    [Fact]
    public void UnbilledPaymentsAndZeroTotalsNeedSeparateConfirmations()
    {
        var page = Page(advances: []);
        page = page with { Draft = page.Draft with { UnbilledPayments = [new(175, 584, Handover, 360)] } };
        Assert.Null(ExternalSaleRules.BlockReason(page));
        Reject(page, Input(1200));
        Assert.True(Accept(page, Input(1200) with { NoExternalAdvance = true }).NoExternalAdvance);
        var covered = Page(advances: [Advance with { Net = 1000, Vat = 200, Total = 1200 }]);
        Reject(covered, Input(0));
        Assert.Equal(0, Accept(covered, Input(0) with { ZeroConfirmed = true }).Totals.Total);
        Reject(Page(advances: [Advance with { Net = 1001, Vat = 200, Total = 1201 }]), Input(0) with { ZeroConfirmed = true });
    }

    [Fact]
    public void ChangesToReviewedDataInvalidateTheRequestButUnrelatedNumbersDoNot()
    {
        var page = Page([Credit(326, 1, 60)]);
        var request = ExternalSaleRules.Request(page, Id);
        Assert.Equal(request, ExternalSaleRules.Request(page with { Draft = page.Draft with { LastNumber = 111 } }, Id));
        Assert.NotEqual(request, ExternalSaleRules.Request(page with { Paid = 361 }, Id));
        Assert.NotEqual(request, ExternalSaleRules.Request(Page([Credit(326, 3, 60)]), Id));
        Assert.NotEqual(request, ExternalSaleRules.Request(Page([Credit(326, 1, 60, Handover)]), Id));
        Assert.NotEqual(request, ExternalSaleRules.Request(Page([Credit(326, 1, 60), Credit(327, 2, 120, Today)]), Id));
        Assert.NotEqual(request, ExternalSaleRules.Request(page with { Draft = page.Draft with { Methods = [new(1, "В брой")] } }, Id));
    }

    [Theory]
    [InlineData("0000000103", 105)]
    [InlineData("0000000110", 110)]
    public void StoredSaleCanBeReopenedWithItsOwnNumberAuditAndOriginal(string number, long last)
    {
        var page = Page([Credit(326, 1, 60), Credit(327, 3, 60)]);
        var input = Input(780, (326, "included"), (327, "pending")) with { Number = number };
        var file = new PreparedPrivateDocument([1, 2, 3], ".pdf");
        var now = new DateTime(2026, 12, 24, 11, 0, 0, DateTimeKind.Utc);
        var invoice = ExternalSaleRules.Create(Accept(page, input), input, Id, file, "id", "Ива", now);
        InvoiceLineTests.LoadAdvances(invoice, Advance);
        var frozen = InvoiceIssuance.Read(invoice);
        Assert.Equal(number, frozen.Number);
        Assert.Equal(Original, frozen.InvoiceDate);
        Assert.Equal(780, frozen.Totals.Total);
        Assert.Equal("326", Assert.Single(frozen.CreditNumbers));
        Assert.Equal(Advance.InvoiceN, Assert.Single(frozen.Deductions).InvoiceN);
        var saved = Assert.Single(invoice.Receipts).ExternalFile!;
        Assert.Equal($"Фактура-{number}.pdf", saved.FileName);
        Assert.Equal(file.Contents, saved.Contents);
        var history = Assert.Single(invoice.History);
        Assert.Equal("ExternalSaleRegistered", history.Action);
        using var details = JsonDocument.Parse(history.Details!);
        Assert.Equal(105, details.RootElement.GetProperty("PreviousLastNumber").GetInt64());
        Assert.Equal(last, details.RootElement.GetProperty("LastNumber").GetInt64());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("840.0", true)]
    [InlineData("840,00", true)]
    [InlineData("0", true)]
    [InlineData("840.001", false)]
    [InlineData("-0.01", false)]
    [InlineData("8e2", false)]
    [InlineData("840,0.0", false)]
    public void OriginalAmountUsesCentPrecision(string? value, bool allowed) =>
        Assert.Equal(allowed, ExternalSaleRules.TryAmount(value, out _));

    [Fact]
    public void RegistrationIsBoundToActiveMethodDatesAndNumber()
    {
        var page = Page();
        Reject(page, Input() with { Date = Handover.AddDays(-1) });
        Reject(page, Input() with { Date = Today.AddDays(1) });
        Reject(page, Input() with { Number = "0000000000" });
        Reject(page, Input() with { MethodN = 7 });
        Reject(page, Input(839.99m));
        Assert.Equal(Handover, Accept(page, Input() with { Date = Handover }).InvoiceDate);
        Assert.Equal(Today, Accept(page, Input() with { Date = Today }).InvoiceDate);
    }
}
