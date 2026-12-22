using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<Invoice> Invoices { get; set; }
    public DbSet<InvoiceReceipt> InvoiceReceipts { get; set; }
    public DbSet<InvoiceItem> InvoiceItems { get; set; }
    public DbSet<InvoiceHistory> InvoiceHistory { get; set; }

    private static void ConfigureInvoices(ModelBuilder model)
    {
        const string amounts = "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount]";
        model.Entity<Invoice>(b =>
        {
            b.HasKey(i => i.N);
            b.HasOne<Partner>().WithMany().HasForeignKey(i => i.CompanyN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Partner>().WithMany().HasForeignKey(i => i.PartnerN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<InvoiceType>().WithMany().HasForeignKey(i => i.InvoiceTypeN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PaymentMethod>().WithMany().HasForeignKey(i => i.PayType).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(i => i.PayType);
            b.HasOne<InvoiceNumber>().WithMany().HasForeignKey(i => new { i.CompanyN, i.InvoiceNumberN })
                .OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(i => new { i.CompanyN, i.InvoiceNumberN, i.Number }).IsUnique();
            b.HasIndex(i => i.SubmissionId).IsUnique();
            b.HasIndex(i => new { i.CompanyN, i.InvoiceDate, i.N });
            b.Property(i => i.Number).HasMaxLength(64);
            b.Property(i => i.Status).HasMaxLength(32);
            b.Property(i => i.PaymentMethod).HasMaxLength(256);
            b.Property(i => i.NetAmount).HasPrecision(19, 2);
            b.Property(i => i.VatAmount).HasPrecision(19, 2);
            b.Property(i => i.TotalAmount).HasPrecision(19, 2);
            b.Property(i => i.ActorId).HasMaxLength(128);
            b.Property(i => i.ActorName).HasMaxLength(256);
            b.ToTable("Invoices", t =>
            {
                t.HasCheckConstraint("CK_Invoices_Amounts", amounts + " AND [TotalAmount] > 0");
                t.HasCheckConstraint("CK_Invoices_Parties", "ISJSON([IssuerSnapshot]) = 1 AND ISJSON([PartnerSnapshot]) = 1");
                t.HasCheckConstraint("CK_Invoices_SalePayment", "[InvoiceTypeN] <> 1 OR " + RequiredPaymentMethod);
                t.HasCheckConstraint("CK_Invoices_Number", "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND " +
                    "([InvoiceTypeN] <> 1 OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND DATALENGTH([Number]) = 20 " +
                    "AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000'))");
            });
        });

        model.Entity<InvoiceReceipt>(b =>
        {
            b.HasKey(r => new { r.InvoiceN, r.DocumentN });
            b.HasIndex(r => r.DocumentN).IsUnique();
            b.HasOne(r => r.Invoice).WithMany(i => i.Receipts).HasForeignKey(r => r.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(r => r.Document).WithOne().HasForeignKey<InvoiceReceipt>(r => r.DocumentN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Order>().WithMany().HasForeignKey(r => r.OrderN).OnDelete(DeleteBehavior.Restrict);
            b.Property(r => r.Number).HasMaxLength(64);
            b.Property(r => r.Store).HasMaxLength(400);
            b.Property(r => r.DepositAtIssue).HasPrecision(19, 2);
            b.ToTable("InvoiceReceipts", t => t.HasCheckConstraint("CK_InvoiceReceipts_Snapshot",
                "[DepositAtIssue] >= 0 AND ISJSON([CreditNumbers]) = 1 AND LEFT(LTRIM([CreditNumbers]), 1) = N'['"));
        });

        model.Entity<InvoiceItem>(b =>
        {
            b.HasKey(i => i.N);
            b.HasOne(i => i.Invoice).WithMany(i => i.Items).HasForeignKey(i => i.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<DocumentItem>().WithMany().HasForeignKey(i => i.DocumentItemN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Product>().WithMany().HasForeignKey(i => i.ProductN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<ProductVariant>().WithMany().HasForeignKey(i => i.VariantN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(i => new { i.InvoiceN, i.DocumentItemN }).IsUnique();
            b.Property(i => i.Name).HasMaxLength(800);
            b.Property(i => i.Sku).HasMaxLength(64);
            b.Property(i => i.Unit).HasMaxLength(20);
            b.Property(i => i.UnitPrice).HasPrecision(22, 6);
            b.Property(i => i.Discount).HasPrecision(5, 2);
            b.Property(i => i.VatRate).HasPrecision(5, 2);
            b.Property(i => i.NetAmount).HasPrecision(19, 2);
            b.Property(i => i.VatAmount).HasPrecision(19, 2);
            b.Property(i => i.TotalAmount).HasPrecision(19, 2);
            b.ToTable("InvoiceItems", t =>
            {
                t.HasCheckConstraint("CK_InvoiceItems_Amounts", amounts);
                t.HasCheckConstraint("CK_InvoiceItems_Values",
                    "[Quantity] > 0 AND [UnitPrice] >= 0 AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20)");
            });
        });

        model.Entity<InvoiceHistory>(b =>
        {
            b.HasKey(h => h.N);
            b.HasOne(h => h.Invoice).WithMany(i => i.History).HasForeignKey(h => h.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(h => new { h.InvoiceN, h.CreatedAtUtc, h.N });
            b.Property(h => h.Action).HasMaxLength(80);
            b.Property(h => h.ActorId).HasMaxLength(128);
            b.Property(h => h.ActorName).HasMaxLength(256);
        });
    }
}
