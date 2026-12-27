using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class StandalonePaymentLookupTests
{
    private static StandaloneInvoice Sale(int n, int? ledger = null, int company = 4)
    {
        var sale = new StandaloneInvoice { InvoiceN = n, LedgerN = ledger };
        sale.Invoice = new Invoice
        {
            N = n, Number = n.ToString("D10"), CompanyN = company, Direction = DocumentDirection.Outgoing,
            InvoiceTypeN = InvoiceType.Sale, Standalone = sale
        };
        return sale;
    }

    private static InvoiceCancellation Cancel(StandaloneInvoice old, int? replacement, int? retained = null)
    {
        old.Invoice.Status = "Cancelled";
        return new() { InvoiceN = old.InvoiceN, Invoice = old.Invoice, ReplacementN = replacement, RetainedN = retained };
    }

    [Theory]
    [InlineData("0000000101")]
    [InlineData("0000000102")]
    [InlineData("0000000103")]
    public void AnyNumberFromTheChainFindsOnlyTheCurrentPaymentTarget(string number)
    {
        var first = Sale(101);
        var middle = Sale(102, 101);
        var current = Sale(103, 101);
        var rows = new[] { first, middle, current, Sale(104), Sale(105, 101, company: 8) }.AsQueryable();
        var changes = new[] { Cancel(first, 102), Cancel(middle, 103) }.AsQueryable();

        var bill = Assert.Single(PaymentService.PayableStandaloneInvoices(rows, changes, 4, number));
        Assert.Same(current.Invoice, bill);
        Assert.Equal("0000000103", bill.Number);
        var targets = PaymentService.PayableStandaloneInvoices(rows, changes, 4);
        Assert.Empty(targets.Where(i => i.N == first.InvoiceN || i.N == middle.InvoiceN));
    }

    [Fact]
    public void DuplicateDoesNotRedirectToTheRetainedInvoiceOrAnUnrelatedIssuer()
    {
        var duplicate = Sale(111);
        var valid = Sale(112);
        var rows = new[] { duplicate, valid, Sale(113, 114, company: 8) }.AsQueryable();
        var changes = new[] { Cancel(duplicate, null, valid.InvoiceN) }.AsQueryable();
        Assert.Empty(PaymentService.PayableStandaloneInvoices(rows, changes, 4, duplicate.Invoice.Number));
        Assert.Same(valid.Invoice, Assert.Single(PaymentService.PayableStandaloneInvoices(rows, changes, 4, valid.Invoice.Number)));
    }

    [Fact]
    public void SearchingTheHistoricalNumberIsSeparateFromLookingUpThePaymentTicket()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var lookup = PaymentService.PayableStandaloneInvoices(db.StandaloneInvoices, db.InvoiceCancellations, 4, "0000000101");
        Assert.Contains("InvoiceCancellations", lookup.ToQueryString());
        Assert.Contains("LedgerN", lookup.ToQueryString());
        var ticket = PaymentService.PayableStandaloneInvoices(db.StandaloneInvoices, db.InvoiceCancellations, 4);
        Assert.DoesNotContain("InvoiceCancellations", ticket.Where(i => i.N == 101).ToQueryString());
    }
}
