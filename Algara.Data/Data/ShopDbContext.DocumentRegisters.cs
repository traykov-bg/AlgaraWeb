using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<OwnCompanyRegister> OwnCompanyRegisters { get; set; }
    public DbSet<Store> Stores { get; set; }
    public DbSet<DocumentType> DocumentTypes { get; set; }
    public DbSet<DocumentNumber> DocumentNumbers { get; set; }
    public DbSet<InvoiceType> InvoiceTypes { get; set; }
    public DbSet<InvoiceLineTypeDefinition> InvoiceLineTypes { get; set; }
    public DbSet<InvoiceNumber> InvoiceNumbers { get; set; }

    private static void ConfigureDocumentRegisters(ModelBuilder model)
    {
        model.Entity<WarehouseActivation>(b =>
        {
            b.Property(a => a.StockDocumentsEnabled).HasDefaultValue(true).HasSentinel(true).IsConcurrencyToken();
            b.Property(a => a.AccountingDocumentsEnabled).HasDefaultValue(true).HasSentinel(true).IsConcurrencyToken();
            b.ToTable("WarehouseActivations", t => t.HasCheckConstraint("CK_WarehouseActivations_DocumentMode",
                "[AccountingDocumentsEnabled] = 0 OR [StockDocumentsEnabled] = 1"));
        });
        model.Entity<OwnCompanyRegister>(b =>
        {
            b.HasKey(r => r.N);
            b.Property(r => r.N).ValueGeneratedNever();
            b.Property(r => r.RowVersion).IsRowVersion();
            b.HasOne(r => r.Company).WithMany().HasForeignKey(r => r.CompanyN).OnDelete(DeleteBehavior.Restrict);
            b.ToTable("OwnCompanyRegisters", t => t.HasCheckConstraint("CK_OwnCompanyRegisters_Singleton", "[N] = 1"));
            b.HasData(new { N = OwnCompanyRegister.SingletonN });
        });
        model.Entity<Store>(b =>
        {
            b.HasKey(s => s.N);
            b.Property(s => s.N).ValueGeneratedNever();
            b.Property(s => s.StoreType).HasDefaultValue(StoreType.Warehouse).HasSentinel(StoreType.Warehouse).IsConcurrencyToken();
            b.Property(s => s.IncludeInAvailability).HasDefaultValue(true).IsConcurrencyToken();
            b.ToTable("Stores", t => t.HasCheckConstraint("CK_Stores_StoreType", "[StoreType] IN (1, 2, 3)"));
            b.HasOne(s => s.Partner).WithOne().HasForeignKey<Store>(s => s.N).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<DocumentNumber>(b =>
        {
            b.HasKey(c => c.StoreN);
            b.Property(c => c.StoreN).ValueGeneratedNever();
            b.HasOne<Store>().WithOne().HasForeignKey<DocumentNumber>(c => c.StoreN).OnDelete(DeleteBehavior.Restrict);
            b.Property(c => c.InNumber).IsConcurrencyToken();
            b.Property(c => c.OutNumber).IsConcurrencyToken();
            b.ToTable("DocumentNumbers", t => t.HasCheckConstraint("CK_DocumentNumbers_Values", "[InNumber] >= 0 AND [OutNumber] >= 0"));
        });
        model.Entity<DocumentType>(b =>
        {
            b.HasKey(t => t.N);
            b.Property(t => t.N).ValueGeneratedNever();
            b.Property(t => t.Name).HasMaxLength(100);
            b.HasData(
                new DocumentType { N = DocumentType.Receipt, Name = "Стокова разписка" },
                new DocumentType { N = DocumentType.Credit, Name = "Кредитна разписка" },
                new DocumentType { N = DocumentType.Transfer, Name = "Прехвърляне" },
                new DocumentType { N = DocumentType.Production, Name = "Вход от производство" },
                new DocumentType { N = DocumentType.Scrap, Name = "Брак" },
                new DocumentType { N = DocumentType.Inventory, Name = "Инвентаризация" },
                new DocumentType { N = DocumentType.Opening, Name = "Начални наличности" },
                new DocumentType { N = DocumentType.OrderIssue, Name = "Изписване по поръчка" });
        });
        model.Entity<InvoiceNumber>(b =>
        {
            b.HasKey(c => new { c.CompanyN, c.N });
            b.HasOne<Partner>().WithMany().HasForeignKey(c => c.CompanyN).OnDelete(DeleteBehavior.Restrict);
            b.Property(c => c.LastNumber).IsConcurrencyToken();
            b.ToTable("InvoiceNumbers", t => t.HasCheckConstraint("CK_InvoiceNumbers_Values",
                "[N] > 0 AND [LastNumber] >= 0 AND ([N] <> 1 OR [LastNumber] <= 9999999999)"));
        });
        model.Entity<InvoiceLineTypeDefinition>(b =>
        {
            b.HasKey(t => t.N);
            b.Property(t => t.N).ValueGeneratedNever();
            b.Property(t => t.Name).HasMaxLength(100).IsRequired();
            b.ToTable("InvoiceLineTypes", t => t.HasCheckConstraint("CK_InvoiceLineTypes_Name", "LEN(LTRIM([Name])) > 0"));
            b.HasData(
                new InvoiceLineTypeDefinition { N = InvoiceLineType.Sale, Name = "Стока или услуга по фактура или проформа" },
                new InvoiceLineTypeDefinition { N = InvoiceLineType.Advance, Name = "Аванс" },
                new InvoiceLineTypeDefinition { N = InvoiceLineType.AdvanceDeduction, Name = "Приспадане на аванс" },
                new InvoiceLineTypeDefinition { N = InvoiceLineType.Credit, Name = "Кредитно известие" },
                new InvoiceLineTypeDefinition { N = InvoiceLineType.Debit, Name = "Увеличение на цена по дебитно известие" },
                new InvoiceLineTypeDefinition { N = InvoiceLineType.AdditionalService, Name = "Допълнителна услуга по дебитно известие" });
        });
        model.Entity<InvoiceType>(b =>
        {
            b.HasKey(t => t.N);
            b.Property(t => t.N).ValueGeneratedNever();
            b.Property(t => t.Name).HasMaxLength(100);
            b.HasData(
                new InvoiceType { N = InvoiceType.Sale, Name = "Фактура" },
                new InvoiceType { N = InvoiceType.Credit, Name = "Кредитно известие" },
                new InvoiceType { N = InvoiceType.Debit, Name = "Дебитно известие" },
                new InvoiceType { N = InvoiceType.Advance, Name = "Авансова фактура" },
                new InvoiceType { N = InvoiceType.Proforma, Name = "Проформа фактура" },
                new InvoiceType { N = InvoiceType.SalesReport, Name = "Отчет за продажбите" });
        });
    }
}
