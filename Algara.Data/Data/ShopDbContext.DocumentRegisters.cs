using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
using static Algara.Data.Models.DocumentDirection;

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
            b.ToTable("DocumentTypes", t => t.HasCheckConstraint("CK_DocumentTypes_Direction", "[Direction] IN (1, 2)"));
            b.HasData(
                new DocumentType { N = 1, Name = "Стокова разписка", Direction = Outgoing },
                new DocumentType { N = 2, Name = "Кредитна разписка", Direction = Outgoing },
                new DocumentType { N = DocumentType.Delivery, Name = "Доставка", Direction = Incoming },
                new DocumentType { N = 4, Name = "Връщане към доставчик", Direction = Outgoing },
                new DocumentType { N = DocumentType.TransferOut, Name = "Прехвърляне от склад", Direction = Outgoing },
                new DocumentType { N = DocumentType.TransferIn, Name = "Прехвърляне в склад", Direction = Incoming },
                new DocumentType { N = 7, Name = "Вход от производство", Direction = Incoming },
                new DocumentType { N = 8, Name = "Брак", Direction = Outgoing },
                new DocumentType { N = 9, Name = "Инвентаризация – излишък", Direction = Incoming },
                new DocumentType { N = 10, Name = "Инвентаризация – липса", Direction = Outgoing },
                new DocumentType { N = 11, Name = "Начални наличности", Direction = Incoming });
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
            b.ToTable("InvoiceTypes", t =>
            {
                t.HasCheckConstraint("CK_InvoiceTypes_Direction", "[Direction] IN (1, 2)");
                t.HasCheckConstraint("CK_InvoiceTypes_Series", "[InvoiceNumberN] > 0");
            });
            b.HasData(
                new InvoiceType { N = InvoiceType.Sale, Name = "Фактура", Direction = Outgoing, InvoiceNumberN = InvoiceNumber.Issued },
                new InvoiceType { N = InvoiceType.Credit, Name = "Кредитно известие", Direction = Outgoing, InvoiceNumberN = InvoiceNumber.Issued },
                new InvoiceType { N = 3, Name = "Дебитно известие", Direction = Outgoing, InvoiceNumberN = InvoiceNumber.Issued },
                new InvoiceType { N = InvoiceType.Advance, Name = "Авансова фактура", Direction = Outgoing, InvoiceNumberN = InvoiceNumber.Issued },
                new InvoiceType { N = 5, Name = "Проформа фактура", Direction = Outgoing, InvoiceNumberN = InvoiceNumber.Proforma },
                new InvoiceType { N = 6, Name = "Отчет за продажбите", Direction = Outgoing, InvoiceNumberN = InvoiceNumber.SalesReport },
                new InvoiceType { N = 7, Name = "Входяща фактура", Direction = Incoming, InvoiceNumberN = InvoiceNumber.Received },
                new InvoiceType { N = 8, Name = "Входящо кредитно известие", Direction = Incoming, InvoiceNumberN = InvoiceNumber.Received },
                new InvoiceType { N = 9, Name = "Входящо дебитно известие", Direction = Incoming, InvoiceNumberN = InvoiceNumber.Received });
        });
    }
}
