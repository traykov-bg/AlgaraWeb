using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceGeocodingWithSettlementDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_TransportConfigurations_EnabledSecret",
                table: "TransportConfigurations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TransportConfigurations_Origin",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "GeocodingEnabled",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "OriginLatitude",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "OriginLongitude",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "ProtectedGeocodingKey",
                table: "TransportConfigurations");

            migrationBuilder.AddColumn<bool>(
                name: "Enabled",
                table: "TransportConfigurations",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "FreeCourierEnabled",
                table: "TransportConfigurations",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FreeCourierThreshold",
                table: "TransportConfigurations",
                type: "decimal(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 100m);

            migrationBuilder.AddColumn<string>(
                name: "FreeSettlementCodes",
                table: "TransportConfigurations",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "OfferTransportFallback",
                table: "TransportConfigurations",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OutsideFee",
                table: "TransportConfigurations",
                type: "decimal(12,2)",
                precision: 12,
                scale: 2,
                nullable: false,
                defaultValue: 100m);

            migrationBuilder.AddCheckConstraint(
                name: "CK_TransportConfigurations_Amounts",
                table: "TransportConfigurations",
                sql: "[OutsideFee] >= 0 AND [FreeCourierThreshold] >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A downgrade restores empty geocoder columns. Never silently discard a configured tariff.
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [TransportConfigurations]
                    WHERE [FreeSettlementCodes] <> N'' OR [OutsideFee] <> 100 OR [FreeCourierThreshold] <> 100
                       OR [Enabled] = 0 OR [OfferTransportFallback] = 0 OR [FreeCourierEnabled] = 0)
                    THROW 51092, N'Export and reset delivery settings before removing the settlement directory.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_TransportConfigurations_Amounts",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "Enabled",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "FreeCourierEnabled",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "FreeCourierThreshold",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "FreeSettlementCodes",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "OfferTransportFallback",
                table: "TransportConfigurations");

            migrationBuilder.DropColumn(
                name: "OutsideFee",
                table: "TransportConfigurations");

            migrationBuilder.AddColumn<bool>(
                name: "GeocodingEnabled",
                table: "TransportConfigurations",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "OriginLatitude",
                table: "TransportConfigurations",
                type: "decimal(10,7)",
                precision: 10,
                scale: 7,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OriginLongitude",
                table: "TransportConfigurations",
                type: "decimal(10,7)",
                precision: 10,
                scale: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProtectedGeocodingKey",
                table: "TransportConfigurations",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_TransportConfigurations_EnabledSecret",
                table: "TransportConfigurations",
                sql: "[GeocodingEnabled] = 0 OR ([OriginLatitude] IS NOT NULL AND [OriginLongitude] IS NOT NULL AND [ProtectedGeocodingKey] IS NOT NULL AND LEN([ProtectedGeocodingKey]) > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TransportConfigurations_Origin",
                table: "TransportConfigurations",
                sql: "([OriginLatitude] IS NULL AND [OriginLongitude] IS NULL) OR ([OriginLatitude] IS NOT NULL AND [OriginLongitude] IS NOT NULL AND [OriginLatitude] BETWEEN -90 AND 90 AND [OriginLongitude] BETWEEN -180 AND 180)");
        }
    }
}
