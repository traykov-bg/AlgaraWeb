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

// The receipt remains the payable even when one invoice covers parts of several receipts.
// Only the signed value of a note line is added to its original delivery's balance.
public static class SupplierBalances
{
    private static IQueryable<Invoice> Notes(ShopDbContext db) =>
        db.Invoices.Where(i => i.Direction == DocumentDirection.Incoming && i.Status == "Received" &&
            (i.InvoiceTypeN == InvoiceType.Credit || i.InvoiceTypeN == InvoiceType.Debit) &&
            i.Supplier!.SourceInvoiceN != null);

    public static IQueryable<SupplierAdjustment> DeliveryAdjustments(ShopDbContext db) =>
        from note in Notes(db)
        from item in note.Items
        join original in db.InvoiceItems on item.SourceInvoiceItemN equals original.N
        join line in db.DocumentItems on original.DocumentItemN equals line.N
        where original.InvoiceN == note.Supplier!.SourceInvoiceN && original.Invoice.Direction == DocumentDirection.Incoming &&
            original.Invoice.CompanyN == note.CompanyN && original.Invoice.PartnerN == note.PartnerN
        group item by line.DocumentN into g
        select new SupplierAdjustment { DocumentN = g.Key, Amount = g.Sum(i => i.TotalAmount) };

    public static IQueryable<SupplierExpenseAdjustment> ExpenseAdjustments(ShopDbContext db) =>
        from note in Notes(db)
        where note.Supplier!.SourceInvoice!.Supplier!.IsExpense && note.Supplier.SourceInvoice.CompanyN == note.CompanyN &&
            note.Supplier.SourceInvoice.PartnerN == note.PartnerN
        group note by note.Supplier!.SourceInvoiceN!.Value into g
        select new SupplierExpenseAdjustment { InvoiceN = g.Key, Amount = g.Sum(i => i.TotalAmount) };
}
