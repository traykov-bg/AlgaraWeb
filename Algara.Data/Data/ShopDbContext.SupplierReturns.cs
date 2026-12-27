using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<SupplierReturnLine> SupplierReturnLines => Set<SupplierReturnLine>();
    public DbSet<SupplierOffset> SupplierOffsets => Set<SupplierOffset>();

    private static void ConfigureSupplierReturns(ModelBuilder model)
    {
        model.Entity<SupplierReturnLine>(b =>
        {
            b.HasKey(r => r.DocumentItemN);
            b.HasOne(r => r.DocumentItem).WithOne(i => i.SupplierReturn)
                .HasForeignKey<SupplierReturnLine>(r => r.DocumentItemN).OnDelete(DeleteBehavior.Restrict);
            // Partial returns can reference the same invoice row on successive receipts.
            b.HasOne(r => r.InvoiceItem).WithMany().HasForeignKey(r => r.InvoiceItemN)
                .OnDelete(DeleteBehavior.Restrict);
            b.Property(r => r.NetAmount).HasPrecision(19, 2);
            b.Property(r => r.VatAmount).HasPrecision(19, 2);
            b.ToTable("SupplierReturnLines", t =>
            {
                t.HasTrigger("TR_SupplierReturnLines_Totals");
                t.HasCheckConstraint("CK_SupplierReturnLines_Amounts", "[NetAmount] >= 0 AND [VatAmount] >= 0");
            });
        });

        model.Entity<SupplierOffset>(b =>
        {
            b.HasKey(o => o.N);
            b.HasOne(o => o.Document).WithMany().HasForeignKey(o => o.DocumentN)
                .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(o => o.Invoice).WithMany().HasForeignKey(o => o.InvoiceN)
                .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(o => o.TargetDocument).WithMany().HasForeignKey(o => o.TargetDocumentN)
                .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(o => o.TargetInvoice).WithMany().HasForeignKey(o => o.TargetInvoiceN)
                .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            // Both parties in the offset follow the same ownership rule as payments.
            foreach (var column in new[] { nameof(SupplierOffset.InvoiceN), nameof(SupplierOffset.TargetInvoiceN) })
            {
                var flag = column == nameof(SupplierOffset.InvoiceN) ? "InvoiceIsExpense" : "TargetInvoiceIsExpense";
                b.Property<bool?>(flag).HasComputedColumnSql(
                    $"CASE WHEN [{column}] IS NOT NULL THEN CONVERT(bit, 1) END", stored: true);
                b.HasOne<SupplierInvoiceDetail>().WithMany().HasForeignKey(column, flag)
                    .HasPrincipalKey(d => new { d.InvoiceN, d.IsExpense }).OnDelete(DeleteBehavior.Restrict);
            }
            b.HasIndex(o => o.SubmissionId).IsUnique();
            b.HasIndex(o => new { o.PaidOn, o.N });
            b.Property(o => o.Amount).HasPrecision(19, 2);
            b.Property(o => o.ActorId).HasMaxLength(128);
            b.Property(o => o.ActorName).HasMaxLength(256);
            b.Property(o => o.Note).HasMaxLength(2000);
            b.ToTable("SupplierOffsets", t =>
            {
                t.HasCheckConstraint("CK_SupplierOffsets_Amount", "[Amount] > 0");
                t.HasCheckConstraint("CK_SupplierOffsets_Source",
                    "([DocumentN] IS NULL AND [InvoiceN] IS NOT NULL) OR ([DocumentN] IS NOT NULL AND [InvoiceN] IS NULL)");
                t.HasCheckConstraint("CK_SupplierOffsets_Target",
                    "([TargetDocumentN] IS NULL AND [TargetInvoiceN] IS NOT NULL) OR " +
                    "([TargetDocumentN] IS NOT NULL AND [TargetInvoiceN] IS NULL)");
                t.HasCheckConstraint("CK_SupplierOffsets_Distinct",
                    "([DocumentN] IS NULL OR [TargetDocumentN] IS NULL OR [DocumentN] <> [TargetDocumentN]) AND " +
                    "([InvoiceN] IS NULL OR [TargetInvoiceN] IS NULL OR [InvoiceN] <> [TargetInvoiceN])");
            });
        });
    }
}
