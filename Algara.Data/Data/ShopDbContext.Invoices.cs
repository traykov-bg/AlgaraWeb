using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<Invoice> Invoices { get; set; }
    public DbSet<Proforma> Proformas { get; set; }
    public DbSet<StandaloneInvoice> StandaloneInvoices { get; set; }
    public DbSet<StandalonePayment> StandalonePayments { get; set; }
    public DbSet<InvoiceCreditNote> InvoiceCreditNotes { get; set; }
    public DbSet<ExternalCreditNoteFile> ExternalCreditNoteFiles { get; set; }
    public DbSet<InvoiceAdvance> InvoiceAdvances { get; set; }
    public DbSet<ExternalAdvanceFile> ExternalAdvanceFiles { get; set; }
    public DbSet<InvoiceAdvanceDeduction> InvoiceAdvanceDeductions { get; set; }
    public DbSet<InvoiceReceipt> InvoiceReceipts { get; set; }
    public DbSet<ExternalSaleFile> ExternalSaleFiles { get; set; }
    public DbSet<InvoiceItem> InvoiceItems { get; set; }
    public DbSet<InvoiceHistory> InvoiceHistory { get; set; }
    public DbSet<SalesReport> SalesReports { get; set; }
    public DbSet<SalesReportSource> SalesReportSources { get; set; }

    private static void ConfigureInvoices(ModelBuilder model)
    {
        const string amounts = "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount]";
        const string original = "DATALENGTH([Contents]) BETWEEN 1 AND 5242880 AND LEN(LTRIM([FileName])) > 0";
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
            b.Property(i => i.ActorId).HasColumnName("CreateById").HasMaxLength(128);
            b.Property(i => i.UpdateById).HasMaxLength(128);
            b.Property(i => i.ActorName).HasMaxLength(256);
            b.ToTable("Invoices", t =>
            {
                // A report may net to zero or consist of returns from earlier periods.
                t.HasCheckConstraint("CK_Invoices_Amounts", "[NetAmount] + [VatAmount] = [TotalAmount] AND " +
                    "([InvoiceTypeN] = 6 OR ([InvoiceTypeN] = 2 AND [NetAmount] <= 0 AND [VatAmount] <= 0 AND [TotalAmount] < 0) OR " +
                    "([InvoiceTypeN] <> 2 AND [NetAmount] >= 0 AND [VatAmount] >= 0 AND ([TotalAmount] > 0 OR [InvoiceTypeN] = 1)))");
                t.HasCheckConstraint("CK_Invoices_Proforma",
                    "[InvoiceTypeN] <> 5 OR ([Direction] = 2 AND [InvoiceNumberN] = 2 AND [DueOn] IS NOT NULL " +
                    "AND [DueOn] >= [InvoiceDate] AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' " +
                    "AND TRY_CONVERT(bigint,[Number]) IS NOT NULL AND TRY_CONVERT(bigint,[Number]) > 0 AND " + RequiredPaymentMethod + ")");
                t.HasCheckConstraint("CK_Invoices_ReportSeries",
                    "[InvoiceTypeN] <> 6 OR ([Direction] = 2 AND [InvoiceNumberN] = 3)");
                t.HasCheckConstraint("CK_Invoices_Parties", "ISJSON([IssuerSnapshot]) = 1 AND ISJSON([PartnerSnapshot]) = 1");
                t.HasCheckConstraint("CK_Invoices_SalePayment", "[InvoiceTypeN] NOT IN (1, 2, 4) OR " + RequiredPaymentMethod);
                t.HasCheckConstraint("CK_Invoices_Number", "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND " +
                    "([InvoiceTypeN] NOT IN (1, 2, 4) OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND DATALENGTH([Number]) = 20 " +
                    "AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000'))");
            });
        });

        model.Entity<Proforma>(b =>
        {
            b.HasKey(p => p.InvoiceN);
            b.HasOne(p => p.Invoice).WithOne(i => i.Proforma)
                .HasForeignKey<Proforma>(p => p.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Partner>().WithMany().HasForeignKey(p => p.RecipientN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Order>().WithMany().HasForeignKey(p => p.OrderN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(p => p.ConvertedOrder).WithMany().HasForeignKey(p => p.ConvertedOrderN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(p => p.ConvertedOrderN).IsUnique().HasFilter("[ConvertedOrderN] IS NOT NULL");
            b.Property(p => p.ConvertedOrderN).IsConcurrencyToken();
            b.Property(p => p.Kind).HasMaxLength(16);
            b.Property(p => p.Remarks).HasMaxLength(250);
            b.Property(p => p.OrderTotal).HasPrecision(19, 2);
            b.Property(p => p.PaidAtIssue).HasPrecision(19, 2);
            b.ToTable("Proformas", t =>
            {
                t.HasCheckConstraint("CK_Proformas_Recipient", "ISJSON([RecipientSnapshot]) = 1");
                t.HasCheckConstraint("CK_Proformas_Source", "[PaidAtIssue] >= 0 AND [OrderTotal] > [PaidAtIssue] AND " +
                    "(([OrderN] IS NULL AND [Kind] = N'Full' AND [PaidAtIssue] = 0) OR " +
                    "([OrderN] IS NOT NULL AND [ConvertedOrderN] IS NULL AND [Kind] IN (N'Full',N'Deposit',N'Balance')))");
            });
        });

        model.Entity<StandaloneInvoice>(b =>
        {
            b.HasKey(s => s.InvoiceN);
            b.HasOne(s => s.Invoice).WithOne(i => i.Standalone)
                .HasForeignKey<StandaloneInvoice>(s => s.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Partner>().WithMany().HasForeignKey(s => s.RecipientN).OnDelete(DeleteBehavior.Restrict);
            b.ToTable("StandaloneInvoices", t =>
                t.HasCheckConstraint("CK_StandaloneInvoices_Recipient", "ISJSON([RecipientSnapshot]) = 1"));
        });

        model.Entity<StandalonePayment>(b =>
        {
            b.HasKey(p => p.N);
            b.HasOne(p => p.StandaloneInvoice).WithMany(s => s.Payments)
                .HasForeignKey(p => p.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PaymentMethod>().WithMany().HasForeignKey(p => p.MethodN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(p => p.SubmissionId).IsUnique();
            b.HasIndex(p => new { p.InvoiceN, p.N });
            b.HasIndex(p => new { p.PaidOn, p.N });
            b.Property(p => p.Amount).HasPrecision(19, 2);
            b.Property(p => p.MethodName).HasMaxLength(100);
            b.Property(p => p.Location).HasMaxLength(200);
            b.Property(p => p.ActorId).HasMaxLength(450);
            b.Property(p => p.ActorName).HasMaxLength(256);
            b.Property(p => p.Note).HasMaxLength(1000);
            b.ToTable("StandalonePayments", t =>
                t.HasCheckConstraint("CK_StandalonePayments_Receipt", "[Amount] > 0 AND LEN(LTRIM([MethodName])) > 0"));
        });

        model.Entity<SalesReport>(b =>
        {
            b.HasKey(r => r.InvoiceN);
            b.HasOne(r => r.Invoice).WithOne()
                .HasForeignKey<SalesReport>(r => new { r.InvoiceN, r.CompanyN })
                .HasPrincipalKey<Invoice>(i => new { i.N, i.CompanyN }).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(r => new { r.CompanyN, r.Period }).IsUnique().HasFilter("[IsSingle] = 0");
            b.Property(r => r.Fingerprint).HasMaxLength(64);
            b.ToTable("SalesReports", t =>
            {
                t.HasCheckConstraint("CK_SalesReports_Period", "DAY([Period]) = 1");
                t.HasCheckConstraint("CK_SalesReports_Snapshot",
                    "ISJSON([Snapshot]) = 1 AND LEN(LTRIM([Fingerprint])) > 0");
            });
        });

        model.Entity<SalesReportSource>(b =>
        {
            b.HasKey(s => s.N);
            b.HasOne(s => s.Report).WithMany(r => r.Sources)
                .HasForeignKey(s => s.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Document>().WithMany().HasForeignKey(s => s.DocumentN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Order>().WithMany().HasForeignKey(s => s.OrderN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OrderPayment>().WithMany().HasForeignKey(s => new { s.PaymentN, s.OrderN })
                .HasPrincipalKey(p => new { p.N, p.OrderN }).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(s => s.DocumentN).IsUnique().HasFilter("[DocumentN] IS NOT NULL");
            // A deposit can be reported once and deducted once, possibly months apart.
            b.HasIndex(s => new { s.PaymentN, s.Kind }).IsUnique().HasFilter("[PaymentN] IS NOT NULL");
            b.Property(s => s.Kind).HasMaxLength(16);
            b.Property(s => s.NetAmount).HasPrecision(19, 2);
            b.Property(s => s.VatAmount).HasPrecision(19, 2);
            b.Property(s => s.TotalAmount).HasPrecision(19, 2);
            b.ToTable("SalesReportSources", t =>
            {
                t.HasCheckConstraint("CK_SalesReportSources_Source",
                    "([Kind] IN ('Sale','Credit') AND [DocumentN] IS NOT NULL AND [PaymentN] IS NULL) OR " +
                    "([Kind] IN ('Deposit','Deduction','Refund') AND [DocumentN] IS NULL AND [PaymentN] IS NOT NULL)");
                t.HasCheckConstraint("CK_SalesReportSources_Amounts",
                    "[NetAmount] + [VatAmount] = [TotalAmount] AND " +
                    "(([Kind] IN ('Sale','Deposit') AND [TotalAmount] >= 0) OR " +
                    "([Kind] IN ('Credit','Deduction','Refund') AND [TotalAmount] <= 0))");
            });
        });

        model.Entity<InvoiceCreditNote>(b =>
        {
            b.HasKey(c => c.InvoiceN);
            b.HasOne(c => c.Invoice).WithOne(i => i.CreditNote).HasForeignKey<InvoiceCreditNote>(c => c.InvoiceN)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(c => c.SourceInvoice).WithMany().HasForeignKey(c => c.SourceInvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Order>().WithMany().HasForeignKey(c => c.OrderN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(c => c.Document).WithOne().HasForeignKey<InvoiceCreditNote>(c => c.DocumentN)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(c => c.SourceInvoiceItem).WithMany().HasForeignKey(c => c.SourceInvoiceItemN)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(c => c.Refund).WithOne().HasForeignKey<InvoiceCreditNote>(c => new { c.RefundN, c.OrderN })
                .HasPrincipalKey<OrderPayment>(p => new { p.N, p.OrderN }).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(c => c.DocumentN).IsUnique().HasFilter("[DocumentN] IS NOT NULL");
            b.HasIndex(c => c.RefundN).IsUnique().HasFilter("[RefundN] IS NOT NULL");
            b.Property(c => c.SourceNumber).HasMaxLength(64);
            b.Property(c => c.DocumentNumber).HasMaxLength(64);
            b.Property(c => c.Reason).HasMaxLength(1000);
            b.Property(c => c.Name).HasMaxLength(800);
            b.Property(c => c.Unit).HasMaxLength(20);
            b.Property(c => c.VatRate).HasPrecision(5, 2);
            b.ToTable("InvoiceCreditNotes", t =>
            {
                t.HasCheckConstraint("CK_InvoiceCreditNotes_Source",
                    "[InvoiceN] <> [SourceInvoiceN] AND LEN(LTRIM([SourceNumber])) > 0 AND " +
                    "(([DocumentN] IS NOT NULL AND [DocumentNumber] IS NOT NULL AND LEN(LTRIM([DocumentNumber])) > 0 " +
                    "AND [SourceInvoiceItemN] IS NOT NULL AND [RefundN] IS NULL) OR " +
                    "([DocumentN] IS NULL AND [DocumentNumber] IS NULL AND [SourceInvoiceItemN] IS NULL " +
                    "AND [RefundN] IS NOT NULL AND [Quantity] = 0))");
                t.HasCheckConstraint("CK_InvoiceCreditNotes_Line",
                    "LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([Name])) > 0 AND [Quantity] >= 0 AND [VatRate] = 20");
            });
        });

        model.Entity<ExternalCreditNoteFile>(b =>
        {
            b.HasKey(f => f.InvoiceN);
            b.HasOne(f => f.CreditNote).WithOne(c => c.ExternalFile)
                .HasForeignKey<ExternalCreditNoteFile>(f => f.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.Property(f => f.FileName).HasMaxLength(160);
            b.ToTable("ExternalCreditNoteFiles", t => t.HasCheckConstraint("CK_ExternalCreditNoteFiles_Original", original));
        });

        model.Entity<InvoiceAdvance>(b =>
        {
            b.HasKey(a => a.InvoiceN);
            b.HasOne(a => a.Invoice).WithOne(i => i.Advance).HasForeignKey<InvoiceAdvance>(a => a.InvoiceN)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(a => a.Order).WithMany().HasForeignKey(a => a.OrderN).OnDelete(DeleteBehavior.Restrict);
            // The order must own the payment, even if both keys exist independently.
            b.HasOne(a => a.Payment).WithOne().HasForeignKey<InvoiceAdvance>(a => new { a.PaymentN, a.OrderN })
                .HasPrincipalKey<OrderPayment>(p => new { p.N, p.OrderN }).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(a => a.PaymentN).IsUnique();
            b.HasIndex(a => a.OrderN);
            b.Property(a => a.Name).HasMaxLength(800);
            b.Property(a => a.VatRate).HasPrecision(5, 2);
            b.ToTable("InvoiceAdvances", t => t.HasCheckConstraint("CK_InvoiceAdvances_Line",
                "LEN(LTRIM([Name])) > 0 AND [VatRate] = 20"));
        });

        model.Entity<ExternalAdvanceFile>(b =>
        {
            b.HasKey(f => f.InvoiceN);
            b.HasOne(f => f.Advance).WithOne(a => a.ExternalFile)
                .HasForeignKey<ExternalAdvanceFile>(f => f.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.Property(f => f.FileName).HasMaxLength(160);
            b.ToTable("ExternalAdvanceFiles", t => t.HasCheckConstraint("CK_ExternalAdvanceFiles_Original", original));
        });

        model.Entity<InvoiceAdvanceDeduction>(b =>
        {
            b.HasKey(d => d.AdvanceInvoiceN);
            b.HasOne(d => d.Advance).WithOne().HasForeignKey<InvoiceAdvanceDeduction>(d => d.AdvanceInvoiceN)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(d => d.Invoice).WithMany(i => i.Deductions).HasForeignKey(d => d.InvoiceN)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne<InvoiceReceipt>().WithMany().HasForeignKey(d => new { d.InvoiceN, d.ReceiptDocumentN })
                .OnDelete(DeleteBehavior.Restrict);
            b.Property(d => d.Number).HasMaxLength(64);
            b.Property(d => d.NetAmount).HasPrecision(19, 2);
            b.Property(d => d.VatAmount).HasPrecision(19, 2);
            b.Property(d => d.TotalAmount).HasPrecision(19, 2);
            b.ToTable("InvoiceAdvanceDeductions", t =>
            {
                t.HasCheckConstraint("CK_InvoiceAdvanceDeductions_Amounts", amounts + " AND [TotalAmount] > 0");
                t.HasCheckConstraint("CK_InvoiceAdvanceDeductions_CreditNotes",
                    "[CreditNotes] IS NULL OR (ISJSON([CreditNotes]) = 1 AND LEFT(LTRIM([CreditNotes]), 1) = N'[')");
                t.HasCheckConstraint("CK_InvoiceAdvanceDeductions_Source",
                    "[InvoiceN] <> [AdvanceInvoiceN] AND LEN(LTRIM([Number])) > 0");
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

        model.Entity<ExternalSaleFile>(b =>
        {
            // One original per invoice, tied to the exact receipt that was verified.
            b.HasKey(f => f.InvoiceN);
            b.HasOne(f => f.Receipt).WithOne(r => r.ExternalFile)
                .HasForeignKey<ExternalSaleFile>(f => new { f.InvoiceN, f.DocumentN }).OnDelete(DeleteBehavior.Restrict);
            b.Property(f => f.FileName).HasMaxLength(160);
            b.ToTable("ExternalSaleFiles", t => t.HasCheckConstraint("CK_ExternalSaleFiles_Original", original));
        });

        model.Entity<InvoiceItem>(b =>
        {
            b.HasKey(i => i.N);
            b.HasOne(i => i.Invoice).WithMany(i => i.Items).HasForeignKey(i => i.InvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<InvoiceReceipt>().WithMany().HasForeignKey(i => new { i.InvoiceN, i.ReceiptDocumentN })
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne<DocumentItem>().WithMany().HasForeignKey(i => i.DocumentItemN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Product>().WithMany().HasForeignKey(i => i.ProductN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<ProductVariant>().WithMany().HasForeignKey(i => i.VariantN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(i => i.Proforma).WithMany().HasForeignKey(i => i.ProformaN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(i => i.StandaloneInvoice).WithMany()
                .HasForeignKey(i => i.StandaloneInvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(i => new { i.InvoiceN, i.DocumentItemN }).IsUnique().HasFilter("[DocumentItemN] IS NOT NULL");
            b.Property(i => i.GrossUnitPrice).HasPrecision(19, 2);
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
                t.HasCheckConstraint("CK_InvoiceItems_Source",
                    "([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND [GrossUnitPrice] IS NULL AND [DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL) OR " +
                    "((([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [InvoiceN]) OR " +
                    "([StandaloneInvoiceN] IS NULL AND [ProformaN] IS NOT NULL AND [ProformaN] = [InvoiceN])) AND [DocumentItemN] IS NULL " +
                    "AND [ReceiptDocumentN] IS NULL AND [GrossUnitPrice] IS NOT NULL AND [GrossUnitPrice] >= 0 " +
                    "AND ([ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL)))");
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
