using Algara.Identity.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Identity.Data;

public static class DeliveryConfigurationMapping
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<CourierConfiguration>(b =>
        {
            b.ToTable("CourierConfigurations", t =>
            {
                t.HasCheckConstraint("CK_CourierConfigurations_Provider", "[Id] IN (1,2)");
                t.HasCheckConstraint("CK_CourierConfigurations_Sandbox", "[UseSandbox] = 0 OR [Id] = 1");
                t.HasCheckConstraint("CK_CourierConfigurations_EnabledSecret", "[Enabled] = 0 OR ([ProtectedPassword] IS NOT NULL AND LEN([ProtectedPassword]) > 0)");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.UseSandbox).HasDefaultValue(false);
            b.Property(x => x.UserName).HasMaxLength(256);
            b.Property(x => x.ProtectedPassword).HasMaxLength(8192);
            b.Property(x => x.SenderClientNumber).HasMaxLength(64);
            b.Property(x => x.SenderOfficeCode).HasMaxLength(64);
            b.Property(x => x.SenderName).HasMaxLength(200);
            b.Property(x => x.SenderPhone).HasMaxLength(40);
            b.Property(x => x.RowVersion).IsRowVersion();
        });
        builder.Entity<TransportConfiguration>(b =>
        {
            b.ToTable("TransportConfigurations", t =>
            {
                t.HasCheckConstraint("CK_TransportConfigurations_Singleton", "[Id] = 1");
                t.HasCheckConstraint("CK_TransportConfigurations_ReturnFees", "([ReturnInsideFee] IS NULL AND [ReturnOutsideFee] IS NULL) OR ([ReturnInsideFee] IS NOT NULL AND [ReturnOutsideFee] IS NOT NULL AND [ReturnInsideFee] BETWEEN 0 AND 9999999999.99 AND [ReturnOutsideFee] BETWEEN 0 AND 9999999999.99 AND LEN([FreeSettlementCodes]) > 0)");
                t.HasCheckConstraint("CK_TransportConfigurations_Amounts", "[OutsideFee] >= 0 AND [FreeCourierThreshold] >= 0");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Enabled).HasDefaultValue(true);
            b.Property(x => x.OutsideFee).HasPrecision(12, 2).HasDefaultValue(100m).ValueGeneratedNever();
            b.Property(x => x.ReturnInsideFee).HasPrecision(18, 2);
            b.Property(x => x.ReturnOutsideFee).HasPrecision(18, 2);
            b.Property(x => x.FreeCourierThreshold).HasPrecision(12, 2).HasDefaultValue(100m).ValueGeneratedNever();
            b.Property(x => x.FreeCourierEnabled).HasDefaultValue(true);
            b.Property(x => x.OfferTransportFallback).HasDefaultValue(true);
            b.Property(x => x.FreeSettlementCodes).HasDefaultValue(string.Empty).IsRequired();
            b.Property(x => x.RowVersion).IsRowVersion();
        });
        builder.Entity<ReturnTransportTariff>(b =>
        {
            b.ToTable("ReturnTransportTariffs", t =>
            {
                t.UseSqlOutputClause(false);
                t.HasCheckConstraint("CK_ReturnTransportTariffs_Fees", "([InsideFee] IS NULL AND [OutsideFee] IS NULL AND LEN([FreeSettlementCodes]) = 0 AND LEN([ZoneDescription]) = 0) OR ([InsideFee] IS NOT NULL AND [OutsideFee] IS NOT NULL AND [InsideFee] BETWEEN 0 AND 9999999999.99 AND [OutsideFee] BETWEEN 0 AND 9999999999.99 AND LEN([FreeSettlementCodes]) > 0 AND LEN([ZoneDescription]) > 0)");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.InsideFee).HasPrecision(18, 2);
            b.Property(x => x.OutsideFee).HasPrecision(18, 2);
            b.Property(x => x.FreeSettlementCodes).IsRequired();
            b.Property(x => x.ZoneDescription).IsRequired();
        });
        builder.Entity<Settlement>(b =>
        {
            b.ToTable("Settlements", "dbo", t => t.HasCheckConstraint(
                "CK_Settlements_Code", "[Code] LIKE '[0-9][0-9][0-9][0-9][0-9]'"));
            b.HasKey(x => x.Code);
            b.Property(x => x.Code).HasMaxLength(5).IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
            b.Property(x => x.Type).HasMaxLength(16).IsRequired();
            b.Property(x => x.Name).HasMaxLength(100).UseCollation("Cyrillic_General_100_CI_AS").IsRequired();
            b.Property(x => x.Municipality).HasMaxLength(100).UseCollation("Cyrillic_General_100_CI_AS").IsRequired();
            b.Property(x => x.Region).HasMaxLength(100).UseCollation("Cyrillic_General_100_CI_AS").IsRequired();
            b.Property(x => x.LatinName).HasMaxLength(100).UseCollation("Cyrillic_General_100_CI_AS").IsRequired();
            b.HasIndex(x => x.Name);
            b.HasIndex(x => x.LatinName);
            b.HasIndex(x => new { x.Region, x.Municipality });
        });
    }
}
