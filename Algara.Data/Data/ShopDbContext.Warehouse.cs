using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<StoreStock> StoreStocks { get; set; }
    public DbSet<StoreReservation> StoreReservations { get; set; }
    public DbSet<Document> Documents { get; set; }
    public DbSet<DocumentItem> DocumentItems { get; set; }
    public DbSet<DocumentHistory> DocumentHistory { get; set; }
    public DbSet<HandoverReview> HandoverReviews => Set<HandoverReview>();
    public DbSet<StockMovement> StockMovements { get; set; }
    public DbSet<SupplierPayment> SupplierPayments { get; set; }

    private static void ConfigureWarehouse(ModelBuilder model)
    {
        model.Entity<Order>().Property(o => o.CreditedAmount).HasPrecision(18, 2).HasDefaultValue(0m);
        model.Entity<Order>().Property(o => o.DebitedAmount).HasPrecision(18, 2).HasDefaultValue(0m);
        model.Entity<Order>().ToTable("Orders", t => t.HasCheckConstraint("CK_Orders_Credits",
            "[DebitedAmount] >= 0 AND [CreditedAmount] >= 0 AND ([CreditedAmount] = 0 OR [CreditedAmount] <= [TotalAmount] + [DebitedAmount])"));
        model.Entity<HandoverReview>(b =>
        {
            b.HasKey(r => r.N);
            b.Property(r => r.N).UseIdentityColumn();
            b.HasOne<Partner>().WithMany().HasForeignKey(r => r.CompanyN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Order>().WithMany().HasForeignKey(r => r.OrderN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(r => r.SubmissionId).IsUnique();
            b.HasIndex(r => new { r.CompanyN, r.OrderN, r.N }).IsDescending(false, false, true);
            b.Property(r => r.Action).HasMaxLength(6);
            b.Property(r => r.Reason).HasMaxLength(400);
            b.Property(r => r.ActorId).HasMaxLength(450);
            b.Property(r => r.ActorName).HasMaxLength(256);
            b.Property(r => r.Created).HasDefaultValueSql("SYSDATETIMEOFFSET()");
            b.ToTable("HandoverReviews", t =>
            {
                t.HasCheckConstraint("CK_HandoverReviews_Action",
                    "[Action] COLLATE Latin1_General_100_BIN2 IN (N'Defer', N'Leave', N'Reopen') AND DATALENGTH([Action]) = 2 * LEN([Action])");
                t.HasCheckConstraint("CK_HandoverReviews_Reason",
                    "LEN(TRIM(NCHAR(9) + NCHAR(10) + NCHAR(13) + NCHAR(32) + NCHAR(160) FROM [Reason])) > 0");
            });
        });
        model.Entity<StoreStock>(b =>
        {
            b.HasKey(s => s.N);
            b.HasIndex(s => new { s.StoreN, s.ProductN, s.VariantN }).IsUnique().HasFilter(null);
            b.HasOne(s => s.Store).WithMany().HasForeignKey(s => s.StoreN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(s => s.Product).WithMany().HasForeignKey(s => s.ProductN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(s => s.Variant).WithMany().HasForeignKey(s => s.VariantN).OnDelete(DeleteBehavior.Restrict);
            b.Property(s => s.StockValue).HasPrecision(22, 6);
            b.Property(s => s.RowVersion).IsRowVersion();
            b.ToTable("StoreStocks", t =>
            {
                t.HasTrigger("TR_StoreStocks_Position");
                t.UseSqlOutputClause(false);
                t.HasCheckConstraint("CK_StoreStocks_Reservation", "[ReservedQuantity] >= 0 AND [Quantity] >= [ReservedQuantity]");
                t.HasCheckConstraint("CK_StoreStocks_Value", "[StockValue] >= 0 AND ([Quantity] > 0 OR [StockValue] = 0)");
            });
        });
        model.Entity<StoreReservation>(b =>
        {
            b.HasKey(r => r.N);
            b.HasIndex(r => new { r.StoreStockN, r.OrderItemN }).IsUnique();
            b.HasOne(r => r.StoreStock).WithMany().HasForeignKey(r => r.StoreStockN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(r => r.OrderItem).WithMany().HasForeignKey(r => r.OrderItemN).OnDelete(DeleteBehavior.Restrict);
            b.Property(r => r.ActorId).HasMaxLength(128);
            b.Property(r => r.RowVersion).IsRowVersion();
            b.ToTable("StoreReservations", t => t.HasCheckConstraint("CK_StoreReservations_Positive", "[Quantity] > 0"));
        });
        model.Entity<Document>(b =>
        {
            b.HasKey(d => d.N);
            b.HasOne(d => d.Store).WithMany().HasForeignKey(d => d.StoreN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(d => d.Partner).WithMany().HasForeignKey(d => d.PartnerN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<DocumentType>().WithMany().HasForeignKey(d => d.DocumentTypeN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Order>().WithMany().HasForeignKey(d => d.OrderN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(d => d.StandaloneInvoice).WithOne(s => s.Receipt)
                .HasForeignKey<Document>(d => d.StandaloneInvoiceN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(d => d.StandaloneInvoiceN).IsUnique().HasFilter("[StandaloneInvoiceN] IS NOT NULL");
            b.HasOne<PaymentMethod>().WithMany().HasForeignKey(d => d.PayType).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(d => d.PayType);
            b.Property(d => d.PaymentMethod).HasMaxLength(256);
            b.HasOne(d => d.SourceDocument).WithMany().HasForeignKey(d => d.SourceDocumentN).OnDelete(DeleteBehavior.Restrict);
            b.Property(d => d.Number).HasMaxLength(64);
            b.Property(d => d.Note).HasMaxLength(2000);
            b.Property(d => d.CreatedById).HasColumnName("CreateById").HasMaxLength(128);
            b.Property(d => d.UpdateById).HasMaxLength(128);
            b.Property(d => d.CreatedByName).HasMaxLength(256);
            b.Property(d => d.NetAmount).HasPrecision(19, 2);
            b.Property(d => d.VatAmount).HasPrecision(19, 2);
            b.Property(d => d.TotalAmount).HasPrecision(19, 2);
            b.Property(d => d.PaidAtIssue).HasPrecision(19, 2);
            b.Property(d => d.DueAtIssue).HasPrecision(19, 2);
            b.Property(d => d.DepositAtIssue).HasPrecision(19, 2);
            b.HasIndex(d => d.OrderN, "UX_OrderIssue_Order").IsUnique().HasFilter("[DocumentTypeN] = 12");
            b.HasIndex(d => d.OrderN, "UX_Sale_Order").IsUnique()
                .HasFilter("[DocumentTypeN] = 1 AND [Direction] = 2 AND [OrderN] IS NOT NULL AND [IsCancelled] = 0");
            b.HasIndex(d => new { d.OrderN, d.DocumentTypeN });
            b.Property(d => d.RowVersion).IsRowVersion();
            b.HasIndex(d => d.SubmissionId).IsUnique();
            b.HasIndex(d => new { d.SourceDocumentN, d.Direction }).IsUnique()
                .HasFilter("[SourceDocumentN] IS NOT NULL AND [DocumentTypeN] = 5");
            b.HasIndex(d => new { d.StoreN, d.Direction, d.Number }).IsUnique().HasFilter("[IsSupplierNumber] = 0");
            b.HasIndex(d => new { d.PartnerN, d.DocumentTypeN, d.Number }).HasFilter("[IsSupplierNumber] = 1");
            b.HasIndex(d => new { d.StoreN, d.PostedOn, d.N });
            b.HasIndex(d => new { d.DocumentTypeN, d.DueOn, d.N });
            b.ToTable("Documents", t =>
            {
                t.HasCheckConstraint("CK_Documents_OrderIssue", "[DocumentTypeN] <> 12 OR ([OrderN] IS NOT NULL AND " +
                    "[Direction] = 2 AND [IsCancelled] = 0 AND [SourceDocumentN] IS NULL AND [PartnerN] IS NULL)");
                t.HasCheckConstraint("CK_Documents_HandoverOn", "[HandoverOn] IS NULL OR ([DocumentTypeN] = 1 AND " +
                    "[Direction] = 2 AND [OrderN] IS NOT NULL AND [HandoverOn] <= [DocumentDate])");
                t.HasCheckConstraint("CK_Documents_Number", "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND ([IsSupplierNumber] = 0 OR ([Direction] = 1 AND [PartnerN] IS NOT NULL))");
                t.HasCheckConstraint("CK_Documents_Delivery", "[DocumentTypeN] NOT IN (1, 2) OR [Direction] <> 1 OR " +
                    "([PartnerN] IS NOT NULL AND [OrderN] IS NULL AND [StandaloneInvoiceN] IS NULL)");
                t.HasCheckConstraint("CK_Documents_InternalDirection", "([DocumentTypeN] NOT IN (7, 11) OR [Direction] = 1) " +
                    "AND ([DocumentTypeN] <> 8 OR [Direction] = 2)");
                t.HasCheckConstraint("CK_Documents_Amounts", "[NetAmount] + [VatAmount] = [TotalAmount]");
                t.HasCheckConstraint("CK_Documents_Sale",
                    "([StandaloneInvoiceN] IS NULL AND ([DocumentTypeN] NOT IN (1, 2) OR [Direction] = 1 OR " +
                    "([Direction] = 2 AND [OrderN] IS NOT NULL AND (([DocumentTypeN] = 1 AND [SourceDocumentN] IS NULL) OR " +
                    "([DocumentTypeN] = 2 AND [SourceDocumentN] IS NOT NULL))))) OR " +
                    "([StandaloneInvoiceN] IS NOT NULL AND [DocumentTypeN] = 1 AND [Direction] = 2 AND " +
                    "[OrderN] IS NULL AND [SourceDocumentN] IS NULL AND [PartnerN] IS NOT NULL)");
                t.HasCheckConstraint("CK_Documents_SalePayment", "[DocumentTypeN] <> 1 OR [Direction] = 1 OR " + RequiredPaymentMethod);
            });
        });
        model.Entity<DocumentItem>(b =>
        {
            b.HasKey(i => i.N);
            b.HasOne(i => i.Document).WithMany(d => d.Items).HasForeignKey(i => i.DocumentN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(i => i.Product).WithMany().HasForeignKey(i => i.ProductN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(i => i.Variant).WithMany().HasForeignKey(i => i.VariantN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(i => i.SourceDocumentItem).WithMany().HasForeignKey(i => i.SourceDocumentItemN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<InvoiceItem>().WithOne().HasForeignKey<DocumentItem>(i => i.SourceInvoiceItemN)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(i => i.SourceInvoiceItemN).IsUnique().HasFilter("[SourceInvoiceItemN] IS NOT NULL");
            // The order editor can replace historical lines. Only active reservations need a live FK.
            b.HasIndex(i => i.OrderItemN);
            b.HasIndex(i => new { i.ProductN, i.VariantN, i.DocumentN });
            b.Property(i => i.Name).HasMaxLength(800);
            b.Property(i => i.Sku).HasMaxLength(64);
            b.Property(i => i.Unit).HasMaxLength(20);
            b.Property(i => i.UnitPrice).HasPrecision(18, 6);
            b.Property(i => i.CostPrice).HasPrecision(22, 6);
            b.Property(i => i.StockValue).HasPrecision(22, 6);
            b.Property(i => i.Discount).HasPrecision(5, 2);
            b.Property(i => i.VatRate).HasPrecision(5, 2);
            b.ToTable("DocumentItems", t =>
            {
                t.HasCheckConstraint("CK_DocumentItems_InvoiceSource", "[SourceInvoiceItemN] IS NULL OR " +
                    "([OrderItemN] IS NULL AND [SourceDocumentItemN] IS NULL AND [ValueOnly] = 0 AND [IsService] = 0)");
                t.HasTrigger("TR_DocumentItems_Totals");
                t.UseSqlOutputClause(false);
                t.HasCheckConstraint("CK_DocumentItems_Values", "[Quantity] <> 0 AND [Quantity] > -2147483648 AND [UnitPrice] >= 0 AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20)");
                t.HasCheckConstraint("CK_DocumentItems_CatalogueIssue", "[IsCatalogueIssue] = 0 OR " +
                    "([OrderItemN] IS NOT NULL AND [IsService] = 0 AND [ValueOnly] = 0 AND [OriginalItemN] IS NULL " +
                    "AND [Quantity] < 0 AND [StockValue] IS NULL AND [CostPrice] IS NULL)");
                t.HasCheckConstraint("CK_DocumentItems_Stock",
                    "([StockValue] IS NULL AND [CostPrice] IS NULL AND " +
                    "([IsService] = 1 OR [ValueOnly] = 1 OR [OriginalItemN] IS NOT NULL OR [IsCatalogueIssue] = 1)) OR " +
                    "([StockValue] IS NOT NULL AND [CostPrice] IS NOT NULL AND [CostPrice] >= 0 AND " +
                    "[IsService] = 0 AND [ValueOnly] = 0 AND [OriginalItemN] IS NULL AND " +
                    "(([Quantity] < 0 AND [StockValue] <= 0) OR ([Quantity] > 0 AND [StockValue] >= 0)))");
            });
        });
        model.Entity<DocumentHistory>(b =>
        {
            b.HasKey(h => h.N);
            b.HasOne(h => h.Document).WithMany(d => d.History).HasForeignKey(h => h.DocumentN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(h => new { h.DocumentN, h.CreatedAtUtc, h.N });
            b.Property(h => h.Action).HasMaxLength(80);
            b.Property(h => h.ActorId).HasMaxLength(128);
            b.Property(h => h.ActorName).HasMaxLength(256);
        });
        model.Entity<StockMovement>(b =>
        {
            b.HasNoKey().ToView("StockMovements");
            b.HasOne(m => m.StoreStock).WithMany().HasForeignKey(m => m.StoreStockN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(m => m.DocumentItem).WithMany().HasForeignKey(m => m.DocumentItemN).OnDelete(DeleteBehavior.Restrict);
            b.Property(m => m.Value).HasPrecision(22, 6);
            b.Property(m => m.StockValueAfter).HasPrecision(22, 6);
            b.Property(m => m.Revaluation).HasPrecision(22, 6);
        });
        model.Entity<SupplierPayment>(b =>
        {
            b.HasKey(p => p.N);
            b.HasOne(p => p.Document).WithMany(d => d.SupplierPayments).HasForeignKey(p => p.DocumentN)
                .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(p => p.Invoice).WithMany().HasForeignKey(p => p.InvoiceN)
                .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            // The invoice must be an expense. A goods invoice or a correction cannot
            // receive a second payment alongside the one made against the delivery.
            b.Property<bool?>("InvoiceIsExpense").HasComputedColumnSql(
                "CASE WHEN [InvoiceN] IS NOT NULL THEN CONVERT(bit, 1) END", stored: true);
            b.HasOne<SupplierInvoiceDetail>().WithMany().HasForeignKey(nameof(SupplierPayment.InvoiceN), "InvoiceIsExpense")
                .HasPrincipalKey(d => new { d.InvoiceN, d.IsExpense }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PaymentMethod>().WithMany().HasForeignKey(p => p.MethodN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(p => p.SubmissionId).IsUnique();
            b.HasIndex(p => new { p.PaidOn, p.N });
            b.Property(p => p.Amount).HasPrecision(19, 2);
            b.Property(p => p.ActorId).HasMaxLength(128);
            b.Property(p => p.ActorName).HasMaxLength(256);
            b.Property(p => p.MethodName).HasMaxLength(256);
            b.Property(p => p.Note).HasMaxLength(2000);
            b.ToTable("SupplierPayments", t =>
            {
                t.HasCheckConstraint("CK_SupplierPayments_Amount", "[Amount] <> 0");
                t.HasCheckConstraint("CK_SupplierPayments_Source",
                    "([DocumentN] IS NULL AND [InvoiceN] IS NOT NULL) OR ([DocumentN] IS NOT NULL AND [InvoiceN] IS NULL)");
            });
        });
        ConfigureSupplierReturns(model);
    }
}
