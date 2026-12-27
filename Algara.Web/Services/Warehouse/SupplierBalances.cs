using Algara.Data.Data;
using Algara.Data.Models;

namespace Algara.Web.Services.Warehouse;

public sealed class SupplierAdjustment
{
    public int DocumentN { get; set; }
    public decimal Amount { get; set; }
}

public sealed class SupplierExpenseAdjustment
{
    public int InvoiceN { get; set; }
    public decimal Amount { get; set; }
}

public sealed record SupplierDailyChange(DateOnly Date, decimal Amount);

// The receipt remains the payable even when one invoice covers parts of several receipts.
// A return reduces the payable on handover. The linked invoice note confirms that
// same reduction. An offset touches both balances but never the cash register.
public static class SupplierBalances
{
    private static IQueryable<Invoice> Notes(ShopDbContext db) =>
        db.Invoices.Where(i => i.Direction == DocumentDirection.Incoming && i.Status == "Received" &&
            (i.InvoiceTypeN == InvoiceType.Credit || i.InvoiceTypeN == InvoiceType.Debit) &&
            i.Supplier!.SourceInvoiceN != null && i.Supplier.ReturnDocumentN == null);

    private sealed class Change
    {
        public int N { get; init; }
        public DateOnly Date { get; init; }
        public decimal Amount { get; init; }
    }

    // Keep dates out of the UNION ALL for current balances and register totals.
    private static IQueryable<Change> Combine(bool dated, params IQueryable<Change>[] sources) =>
        sources.Select(q => dated ? q : q.Select(c => new Change { N = c.N, Amount = c.Amount }))
            .Aggregate((left, right) => left.Concat(right));

    private static IQueryable<Change> DeliveryChanges(ShopDbContext db, bool dated)
    {
        var prices = from note in Notes(db)
                     from item in note.Items
                     join original in db.InvoiceItems on item.SourceInvoiceItemN equals original.N
                     join line in db.DocumentItems on original.DocumentItemN equals line.N
                     where original.InvoiceN == note.Supplier!.SourceInvoiceN && original.Invoice.Direction == DocumentDirection.Incoming &&
                         original.Invoice.CompanyN == note.CompanyN && original.Invoice.PartnerN == note.PartnerN
                     select new Change { N = line.DocumentN, Date = note.InvoiceDate, Amount = item.TotalAmount };
        var returns = db.ActiveDocuments.Where(d => d.DocumentTypeN == DocumentType.Credit &&
                d.Direction == DocumentDirection.Incoming && d.SourceDocumentN != null)
            .Select(d => new Change { N = d.SourceDocumentN!.Value, Date = d.DocumentDate, Amount = -d.TotalAmount });
        return Combine(dated, prices, returns,
            db.SupplierOffsets.Where(o => o.DocumentN != null)
                .Select(o => new Change { N = o.DocumentN!.Value, Date = o.PaidOn, Amount = o.Amount }),
            db.SupplierOffsets.Where(o => o.TargetDocumentN != null)
                .Select(o => new Change { N = o.TargetDocumentN!.Value, Date = o.PaidOn, Amount = -o.Amount }));
    }

    private static IQueryable<Change> ExpenseChanges(ShopDbContext db, bool dated)
    {
        var prices = from note in Notes(db)
                     where note.Supplier!.SourceInvoice!.Supplier!.IsExpense && note.Supplier.SourceInvoice.CompanyN == note.CompanyN &&
                         note.Supplier.SourceInvoice.PartnerN == note.PartnerN
                     select new Change { N = note.Supplier!.SourceInvoiceN!.Value, Date = note.InvoiceDate, Amount = note.TotalAmount };
        return Combine(dated, prices,
            db.SupplierOffsets.Where(o => o.InvoiceN != null)
                .Select(o => new Change { N = o.InvoiceN!.Value, Date = o.PaidOn, Amount = o.Amount }),
            db.SupplierOffsets.Where(o => o.TargetInvoiceN != null)
                .Select(o => new Change { N = o.TargetInvoiceN!.Value, Date = o.PaidOn, Amount = -o.Amount }));
    }

    public static IQueryable<SupplierAdjustment> DeliveryAdjustments(ShopDbContext db) =>
        DeliveryChanges(db, false).GroupBy(i => i.N)
            .Select(g => new SupplierAdjustment { DocumentN = g.Key, Amount = g.Sum(i => i.Amount) });

    public static IQueryable<SupplierExpenseAdjustment> ExpenseAdjustments(ShopDbContext db) =>
        ExpenseChanges(db, false).GroupBy(i => i.N)
            .Select(g => new SupplierExpenseAdjustment { InvoiceN = g.Key, Amount = g.Sum(i => i.Amount) });

    // Positive changes increase the payable. Use effective dates, including all
    // movements on the selected day in the balance available that evening.
    public static IQueryable<SupplierDailyChange> ChangesAfter(ShopDbContext db, bool expense, int n, DateOnly date)
    {
        var adjustments = expense ? ExpenseChanges(db, true) : DeliveryChanges(db, true);
        var cash = expense ? db.SupplierPayments.Where(p => p.InvoiceN == n) : db.SupplierPayments.Where(p => p.DocumentN == n);
        var later = adjustments.Where(c => c.N == n && c.Date > date)
            .Concat(cash.Where(p => p.PaidOn > date)
                .Select(p => new Change { N = n, Date = p.PaidOn, Amount = -p.Amount }));
        return later.GroupBy(c => c.Date).Select(g => new SupplierDailyChange(g.Key, g.Sum(c => c.Amount)));
    }
}
