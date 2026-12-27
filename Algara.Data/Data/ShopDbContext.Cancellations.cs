using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<InvoiceCancellation> InvoiceCancellations => Set<InvoiceCancellation>();
    public DbSet<ReceiptReplacement> ReceiptReplacements => Set<ReceiptReplacement>();
    // Historical reads and number checks deliberately use the unfiltered sets.
    public IQueryable<Invoice> ActiveInvoices => Invoices.Where(i => i.Status != "Cancelled");
    public IQueryable<InvoiceReceipt> ActiveInvoiceReceipts => InvoiceReceipts.Where(r => !r.IsCancelled);
    public IQueryable<Document> ActiveDocuments => Documents.Where(d => !d.IsCancelled);

    private static void ConfigureCancellations(ModelBuilder model)
    {
        model.Entity<InvoiceCancellation>(b =>
        {
            b.HasKey(c => c.InvoiceN);
            b.HasOne(c => c.Invoice).WithOne().HasForeignKey<InvoiceCancellation>(c => c.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(c => c.Replacement).WithOne().HasForeignKey<InvoiceCancellation>(c => c.ReplacementN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(c => c.Retained).WithMany().HasForeignKey(c => c.RetainedN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(c => c.SubmissionId).IsUnique();
            b.Property(c => c.Fingerprint).HasMaxLength(128);
            b.Property(c => c.Kind).HasMaxLength(20);
            b.Property(c => c.Reason).HasMaxLength(350);
            b.Property(c => c.ActorId).HasColumnName("CreateById").HasMaxLength(128);
            b.Property(c => c.ActorName).HasMaxLength(256);
            b.ToTable("InvoiceCancellations", t => t.HasCheckConstraint("CK_InvoiceCancellations_Target",
                "LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([CreateById])) > 0 AND (" +
                "([Kind] IN ('client','data','text') AND [ReplacementN] IS NOT NULL AND [ReplacementN] <> [InvoiceN] AND [RetainedN] IS NULL) OR " +
                "([Kind] = 'duplicate' AND [RetainedN] IS NOT NULL AND [RetainedN] <> [InvoiceN] AND [ReplacementN] IS NULL AND [InJournal] = 0) OR " +
                "([Kind] = 'operator' AND [ReplacementN] IS NULL AND [RetainedN] IS NULL AND [InJournal] = 0))"));
        });
        model.Entity<ReceiptReplacement>(b =>
        {
            b.HasKey(r => r.DocumentN);
            b.HasOne(r => r.Document).WithOne().HasForeignKey<ReceiptReplacement>(r => r.DocumentN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(r => r.Replacement).WithOne().HasForeignKey<ReceiptReplacement>(r => r.ReplacementN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(r => r.Cancellation).WithMany(c => c.Receipts).HasForeignKey(r => r.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.ToTable("ReceiptReplacements", t => t.HasCheckConstraint("CK_ReceiptReplacements_Target", "[DocumentN] <> [ReplacementN]"));
        });
        model.Entity<StandaloneInvoice>().HasOne<StandaloneInvoice>().WithMany()
            .HasForeignKey(s => s.LedgerN).OnDelete(DeleteBehavior.Restrict);
        model.Entity<DocumentItem>().HasOne<DocumentItem>().WithMany()
            .HasForeignKey(l => l.OriginalItemN).OnDelete(DeleteBehavior.Restrict);
    }
}
