using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<InvoiceDetail> InvoiceDetails => Set<InvoiceDetail>();
    public DbSet<InvoiceItemDetail> InvoiceItemDetails => Set<InvoiceItemDetail>();

    public IQueryable<InvoiceDetail> InvoiceAdvances => InvoiceDetails.Where(d => !d.IsCancelled && d.InvoiceTypeN == InvoiceType.Advance);
    public IQueryable<InvoiceDetail> InvoiceCreditNotes => InvoiceDetails.Where(d => !d.IsCancelled &&
        d.InvoiceTypeN == InvoiceType.Credit && d.Invoice.Direction == DocumentDirection.Outgoing);
    public IQueryable<InvoiceDetail> InvoiceDebitNotes => InvoiceDetails.Where(d => !d.IsCancelled &&
        d.InvoiceTypeN == InvoiceType.Debit && d.Invoice.Direction == DocumentDirection.Outgoing);
    public IQueryable<InvoiceItem> InvoiceAdvanceDeductions =>
        InvoiceItems.Where(l => !l.IsCancelled && l.LineType == InvoiceLineType.AdvanceDeduction);
    public IQueryable<InvoiceItem> InvoiceDebitLines =>
        InvoiceItems.Where(l => !l.IsCancelled && l.Invoice.Direction == DocumentDirection.Outgoing &&
            (l.LineType == InvoiceLineType.Debit || l.LineType == InvoiceLineType.AdditionalService));

    private static void ConfigureInvoiceDetails(ModelBuilder model)
    {
        model.Entity<InvoiceDetail>(b =>
        {
            b.HasKey(d => d.InvoiceN);
            b.HasOne(d => d.Invoice).WithOne(i => i.Details)
                .HasForeignKey<InvoiceDetail>(d => new { d.InvoiceN, d.CompanyN, d.InvoiceTypeN })
                .HasPrincipalKey<Invoice>(i => new { i.N, i.CompanyN, i.InvoiceTypeN }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(d => d.SourceInvoice).WithMany()
                .HasForeignKey(d => new { d.SourceInvoiceN, d.CompanyN })
                .HasPrincipalKey(i => new { i.N, i.CompanyN }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(d => d.Document).WithMany().HasForeignKey(d => d.DocumentN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(d => d.Order).WithMany().HasForeignKey(d => d.OrderN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(d => d.Payment).WithMany().HasForeignKey(d => new { d.PaymentN, d.OrderN })
                .HasPrincipalKey(p => new { p.N, p.OrderN }).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(d => d.PaymentN).IsUnique().HasFilter("[PaymentN] IS NOT NULL AND [IsCancelled] = 0");
            b.HasIndex(d => d.DocumentN).IsUnique().HasFilter("[InvoiceTypeN] = 2 AND [DocumentN] IS NOT NULL AND [IsCancelled] = 0");

            // Only a debit points at the sale receipt. A credit points at the credit receipt.
            b.Property<int?>("SaleReceiptN").HasComputedColumnSql(
                "CASE WHEN [InvoiceTypeN] = 3 THEN [DocumentN] END", stored: true);
            b.HasOne<InvoiceReceipt>().WithMany().HasForeignKey("SourceInvoiceN", "SaleReceiptN")
                .OnDelete(DeleteBehavior.Restrict);
            b.Property<int?>("StandaloneN").HasComputedColumnSql(
                "CASE WHEN [InvoiceTypeN] = 3 AND [OrderN] IS NULL THEN [SourceInvoiceN] END", stored: true);
            b.HasOne<StandaloneInvoice>().WithMany().HasForeignKey("StandaloneN").OnDelete(DeleteBehavior.Restrict);
            b.Property(d => d.SourceNumber).HasMaxLength(64);
            b.Property(d => d.DocumentNumber).HasMaxLength(64);
            b.Property(d => d.Reason).HasMaxLength(1000);
            b.Property(d => d.DueBefore).HasPrecision(19, 2);
            b.ToTable("InvoiceDetails", t =>
            {
                t.HasCheckConstraint("CK_InvoiceDetails_Source",
                    "(([DocumentN] IS NULL AND [DocumentNumber] IS NULL) OR ([DocumentN] IS NOT NULL AND " +
                    "[DocumentNumber] IS NOT NULL AND LEN(LTRIM([DocumentNumber])) > 0)) AND (" +
                    "([InvoiceTypeN] = 4 AND [SourceInvoiceN] IS NULL AND [SourceNumber] IS NULL AND [SourceDate] IS NULL " +
                    "AND [OrderN] IS NOT NULL AND [PaymentN] IS NOT NULL AND [DocumentN] IS NULL " +
                    "AND [DueBefore] IS NULL AND [Reason] IS NULL) OR " +
                    "([SourceInvoiceN] IS NOT NULL AND [SourceInvoiceN] <> [InvoiceN] AND [SourceNumber] IS NOT NULL " +
                    "AND LEN(LTRIM([SourceNumber])) > 0 AND [SourceDate] IS NOT NULL AND [Reason] IS NOT NULL " +
                    "AND LEN(LTRIM([Reason])) > 0 AND (" +
                    "([InvoiceTypeN] = 2 AND [OrderN] IS NOT NULL AND [DueBefore] IS NULL AND " +
                    "(([DocumentN] IS NOT NULL AND [PaymentN] IS NULL) OR ([DocumentN] IS NULL AND [PaymentN] IS NOT NULL))) OR " +
                    "([InvoiceTypeN] = 3 AND [PaymentN] IS NULL AND [DueBefore] IS NOT NULL AND LEN([Reason]) <= 250 " +
                    "AND (([OrderN] IS NULL AND [DocumentN] IS NULL) OR ([OrderN] IS NOT NULL AND [DocumentN] IS NOT NULL))))))");
            });
        });

        model.Entity<InvoiceItemDetail>(b =>
        {
            b.HasKey(d => d.InvoiceItemN);
            b.HasOne(d => d.InvoiceItem).WithOne(i => i.Details)
                .HasForeignKey<InvoiceItemDetail>(d => d.InvoiceItemN).OnDelete(DeleteBehavior.Restrict);
            b.Property(d => d.PreviousPrice).HasPrecision(22, 6);
            b.Property(d => d.NewPrice).HasPrecision(19, 2);
            b.Property(d => d.PreviousTotal).HasPrecision(19, 2);
            b.ToTable("InvoiceItemDetails", t =>
            {
                t.HasCheckConstraint("CK_InvoiceItemDetails_Value",
                    "([CreditNotes] IS NULL AND [PreviousPrice] IS NOT NULL AND [PreviousPrice] >= 0 " +
                    "AND [NewPrice] IS NOT NULL AND [NewPrice] > [PreviousPrice] " +
                    "AND [PreviousTotal] IS NOT NULL AND [PreviousTotal] >= 0) OR " +
                    "([PreviousPrice] IS NULL AND [NewPrice] IS NULL AND [PreviousTotal] IS NULL " +
                    "AND [CreditNotes] IS NOT NULL AND ISJSON([CreditNotes]) = 1 AND LEFT(LTRIM([CreditNotes]),1) = N'[')");
            });
        });
    }

    // A report has separate sources. For each invoice, proforma or note, the frozen
    // signed amounts on the common rows must reconcile before the transaction commits.
    private void ProtectInvoiceItems()
    {
        if (ChangeTracker.Entries().Any(e => e.State is EntityState.Modified or EntityState.Deleted &&
            (e.Entity is InvoiceDetail or InvoiceItemDetail or InvoiceItem or InvoiceCancellation or ReceiptReplacement
                or SupplierInvoiceDetail or SupplierPayment or SupplierOffset or SupplierReturnLine ||
             e.Entity is Invoice i && i.InvoiceTypeN == InvoiceType.Debit && i.Direction != DocumentDirection.Incoming)))
            throw new InvalidOperationException("Issued invoice details and lines are immutable.");

        foreach (var e in ChangeTracker.Entries<Invoice>().Where(e => e.State is EntityState.Modified or EntityState.Deleted))
        {
            var before = e.Property(i => i.Direction).OriginalValue;
            if (before != DocumentDirection.Incoming && e.Entity.Direction != DocumentDirection.Incoming) continue;
            // A missing supplier number may be filled once, even if its text equals our internal number.
            if (e.State != EntityState.Modified || before != DocumentDirection.Incoming || e.Entity.Status != "Received" ||
                e.Property(i => i.IsSupplierNumber).OriginalValue || !e.Entity.IsSupplierNumber ||
                string.IsNullOrWhiteSpace(e.Entity.Number) || e.Properties.Any(p => p.IsModified &&
                    p.Metadata.Name is not (nameof(Invoice.Number) or nameof(Invoice.IsSupplierNumber)
                        or nameof(Invoice.UpdateById) or nameof(Invoice.UpdatedAtUtc))))
                throw new InvalidOperationException("Received supplier documents are immutable except for the original number.");
        }

        var changes = new Dictionary<(int? Order, int? Standalone), decimal>();
        foreach (var e in ChangeTracker.Entries<Order>().Where(e => e.State == EntityState.Modified))
        {
            var amount = e.Property(o => o.DebitedAmount);
            if (amount.IsModified && amount.CurrentValue != amount.OriginalValue)
                changes.Add((e.Entity.N, null), amount.CurrentValue - amount.OriginalValue);
        }
        foreach (var e in ChangeTracker.Entries<StandaloneInvoice>().Where(e => e.State == EntityState.Modified))
        {
            var amount = e.Property(s => s.DebitedAmount);
            if (amount.IsModified)
                changes.Add((null, e.Entity.InvoiceN), amount.CurrentValue - amount.OriginalValue);
        }
        var issued = ChangeTracker.Entries<Invoice>().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).ToHashSet();
        if (ChangeTracker.Entries<InvoiceItem>().Any(e => e.State == EntityState.Added && !issued.Contains(e.Entity.Invoice)) ||
            ChangeTracker.Entries<InvoiceDetail>().Any(e => e.State == EntityState.Added && !issued.Contains(e.Entity.Invoice)) ||
            ChangeTracker.Entries<SupplierInvoiceDetail>().Any(e => e.State == EntityState.Added &&
                (!issued.Contains(e.Entity.Invoice) || e.Entity.Invoice.Direction != DocumentDirection.Incoming)) ||
            ChangeTracker.Entries<InvoiceItemDetail>().Any(e => e.State == EntityState.Added &&
                (e.Entity.InvoiceItem == null || !issued.Contains(e.Entity.InvoiceItem.Invoice))))
            throw new InvalidOperationException("Cannot append lines to an issued invoice.");

        if (changes.Count != 0 && !issued.Any(i => i.Direction == DocumentDirection.Outgoing && i.InvoiceTypeN == InvoiceType.Debit))
            throw new InvalidOperationException("Changing the amount due requires a debit note.");

        foreach (var invoice in issued.Where(i => i.InvoiceTypeN != InvoiceType.SalesReport))
        {
            var lines = invoice.Items;
            var valid = invoice.Direction == DocumentDirection.Incoming ? ValidSupplierInvoice(invoice) : invoice.InvoiceTypeN switch
            {
                InvoiceType.Sale => invoice.Details == null && lines.All(l => l.LineType is InvoiceLineType.Sale or InvoiceLineType.AdvanceDeduction),
                InvoiceType.Proforma => invoice.Details == null && lines.All(l => l.LineType == InvoiceLineType.Sale),
                InvoiceType.Advance => invoice.Details != null && lines is [{ LineType: InvoiceLineType.Advance }],
                InvoiceType.Credit => invoice.Details != null && lines is [{ LineType: InvoiceLineType.Credit }],
                InvoiceType.Debit => invoice.Details != null && lines.All(l => l.LineType is InvoiceLineType.Debit or InvoiceLineType.AdditionalService),
                _ => false
            };
            if (!valid || lines.Sum(l => l.NetAmount) != invoice.NetAmount ||
                lines.Sum(l => l.VatAmount) != invoice.VatAmount || lines.Sum(l => l.TotalAmount) != invoice.TotalAmount ||
                invoice.Direction != DocumentDirection.Incoming &&
                    lines.Any(l => l.SupplierInvoiceN != null || l.SupplierInvoice != null || !ValidLineDetails(l)))
                throw new InvalidOperationException("Invoice lines do not match document type or amounts.");

            if (invoice.InvoiceTypeN != InvoiceType.Debit || invoice.Direction != DocumentDirection.Outgoing) continue;
            // Reissuing only the grounds does not increase the customer's debt a second time.
            if (Database.CurrentTransaction != null && ChangeTracker.Entries<InvoiceCancellation>().Any(c =>
                c.State == EntityState.Added && c.Entity.Kind == "text" && c.Entity.InvoiceN > 0 &&
                c.Entity.Replacement == invoice && c.Entity.SubmissionId == invoice.SubmissionId)) continue;
            var d = invoice.Details!;
            if (invoice.Status != "Issued" || invoice.TotalAmount <= 0 ||
                !changes.Remove((d.OrderN, d.OrderN == null ? d.SourceInvoiceN : null), out var delta) || delta != invoice.TotalAmount)
                throw new InvalidOperationException("Debit note and amount due must match.");
        }
        if (changes.Count != 0)
            throw new InvalidOperationException("Changing the amount due requires a debit note.");
    }

    // Supplier documents reconcile against their own signed lines. They cannot bill a customer.
    private static bool ValidSupplierInvoice(Invoice invoice)
    {
        if (invoice.Status != "Received" || invoice.Supplier is not { } supplier ||
            supplier.ReturnDocumentN != null && (invoice.InvoiceTypeN != InvoiceType.Credit ||
                supplier.ReturnDocumentN <= 0 || invoice.Items.Any(l => l.IsService)) ||
            invoice.InvoiceNumberN != InvoiceNumber.Received || invoice.Details != null ||
            invoice.Standalone != null || invoice.Proforma != null || invoice.Receipts.Count != 0 ||
            invoice.Items.Count == 0 || invoice.Items.Any(l => l.SupplierInvoice != supplier || l.IsCancelled ||
                l.ReceiptDocumentN != null || l.Details != null || l.StandaloneInvoiceN != null || l.ProformaN != null ||
                l.GrossUnitPrice != null || l.NetAmount + l.VatAmount != l.TotalAmount ||
                (l.IsService ? l.ProductN != null || l.VariantN != null || l.Quantity != 1 : l.ProductN == null)))
            return false;
        if (invoice.InvoiceTypeN == InvoiceType.Sale)
            return supplier.SourceInvoiceN == null && supplier.Reason == null &&
                (!supplier.IsExpense || invoice.DueOn >= invoice.InvoiceDate) &&
                invoice.Items.All(l => l.LineType == InvoiceLineType.Sale && l.TotalAmount >= 0 && l.Quantity > 0 &&
                    l.SourceInvoiceItemN == null && l.IsService == supplier.IsExpense &&
                    (supplier.IsExpense ? l.DocumentItemN == null : l.DocumentItemN > 0));

        return !supplier.IsExpense && supplier.SourceInvoiceN > 0 && !string.IsNullOrWhiteSpace(supplier.Reason) &&
            invoice.Items.All(l => l.Quantity == 1 && l.DocumentItemN == null && l.SourceInvoiceItemN > 0 &&
                (invoice.InvoiceTypeN == InvoiceType.Credit && l.LineType == InvoiceLineType.Credit && l.TotalAmount < 0 ||
                 invoice.InvoiceTypeN == InvoiceType.Debit && l.LineType == InvoiceLineType.Debit && l.TotalAmount > 0));
    }

    private static bool ValidLineDetails(InvoiceItem item) => item.LineType switch
    {
        InvoiceLineType.Debit => item.Details is { PreviousPrice: decimal oldPrice, NewPrice: decimal price, PreviousTotal: decimal before } &&
            decimal.Round(oldPrice * item.Quantity, 2, MidpointRounding.AwayFromZero) == before &&
            before + item.TotalAmount == price * item.Quantity,
        InvoiceLineType.AdvanceDeduction => item.Details == null || item.Details.CreditNotes != null,
        _ => item.Details == null
    };
}
