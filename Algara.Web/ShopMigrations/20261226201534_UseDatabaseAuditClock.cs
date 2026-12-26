using Microsoft.EntityFrameworkCore.Migrations;
using static Algara.Web.Migrations.DatabaseAuditV1;

namespace Algara.Web.ShopMigrations;

public partial class UseDatabaseAuditClock : Migration
{
    private static readonly Stamp[] Fields =
    [
        new("Categories", Original: Source.Local),
        new("SubCategories", Original: Source.Local),
        new("Products", Original: Source.Local),
        new("Promotions", Original: Source.Local),
        new("HeroSlides", Original: Source.Local),
        new("CustomerCarts", "UpdatedAt"),
        new("CustomerDossierEvents", "OccurredAt"),
        new("Documents"),
        new("Documents", "UpdatedAt", Nullable: true, PreviouslyRequired: true),
        new("DocumentHistory"),
        new("FurnitureInquiries"),
        new("FurnitureInquiries", "UpdatedAt"),
        new("InquiryEvents", "At"),
        new("InquiryOffers", "At"),
        new("Invoices"),
        new("InvoiceHistory"),
        new("Orders", Original: Source.Order),
        new("Orders", "UpdatedAt", Source.Order, Nullable: true),
        new("OrderEvents", "OccurredAt"),
        new("OrderPayments", "RecordedAt"),
        new("OrderPaymentDocuments", "UploadedAt"),
        new("PartnerCatalogChanges"),
        new("ScheduleVisits", "UpdatedAt"),
        new("ScheduleVisitEvents", "At"),
        new("StandalonePayments", "RecordedAt"),
        new("StoreReservations"),
        new("SupplierPayments")
    ];

    private static void AuditIndexes(MigrationBuilder m, bool create) => Indexes(m, create,
        ("CustomerDossierEvents", ["UserN", "OccurredAtUtc", "N"]),
        ("DocumentHistory", ["DocumentN", "CreatedAtUtc", "N"]),
        ("FurnitureInquiries", ["CustomerId", "CreatedAtUtc"]),
        ("FurnitureInquiries", ["Status", "CreatedAtUtc"]),
        ("InvoiceHistory", ["InvoiceN", "CreatedAtUtc", "N"]),
        ("OrderEvents", ["OrderN", "OccurredAtUtc"]),
        ("PartnerCatalogChanges", ["EntityType", "EntityN", "CreatedAtUtc"]),
        ("ScheduleVisitEvents", ["VisitN", "AtUtc"]));

    protected override void Up(MigrationBuilder m)
    {
        m.RenameColumn(name: "ActorId", table: "Invoices", newName: "CreateById");
        m.RenameColumn(name: "CreatedById", table: "Documents", newName: "CreateById");
        m.AddColumn<string>("CreateById", "Orders", maxLength: 450, nullable: true);
        m.AddColumn<string>("UpdateById", "Orders", maxLength: 450, nullable: true);
        m.AddColumn<string>("UpdateById", "Documents", maxLength: 128, nullable: true);
        m.AddColumn<string>("UpdateById", "Invoices", maxLength: 128, nullable: true);
        m.AddColumn<DateTimeOffset>("UpdatedAt", "Invoices", type: "datetimeoffset(7)", nullable: true);
        ProjectUtc(m, new("Invoices", "UpdatedAt", Nullable: true));
        Batch(m, """
            -- Only linked actions at the stored instant establish a historical actor.
            ;WITH Evidence AS (
                SELECT o.N, N'C' AS Operation, e.ActorId
                FROM [Orders] AS o
                JOIN [OrderEvents] AS e ON e.OrderN = o.N AND e.OccurredAtUtc = o.CreatedAt
                WHERE o.CreateById IS NULL
                  AND ((o.SplitFromN IS NULL AND e.[Action] IN (N'Submitted', N'StaffCreated', N'DirectSale'))
                    OR (o.SplitFromN IS NOT NULL AND e.[Action] = N'Split'
                        AND TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON(e.Details) = 1 THEN e.Details END, '$.Child')) = o.N
                        AND TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON(e.Details) = 1 THEN e.Details END, '$.Parent')) = o.SplitFromN))
                  AND (e.ActorId <> N'guest' OR e.[Action] = N'Submitted')
                  AND e.ActorId <> N'system'
                UNION ALL
                -- A split inherits the original staff ID, which is not the author of the new order.
                SELECT o.N, N'C', o.CreatedByStaffId
                FROM [Orders] AS o
                WHERE o.CreateById IS NULL AND o.SplitFromN IS NULL
                  AND o.CreatedByStaffId NOT IN (N'guest', N'system')
                UNION ALL
                -- PaymentRecorded touched rowversion but does not identify an editor of the order.
                SELECT o.N, N'U', e.ActorId
                FROM [Orders] AS o
                JOIN [OrderEvents] AS e ON e.OrderN = o.N AND e.OccurredAtUtc = o.UpdatedAt
                WHERE o.UpdateById IS NULL AND e.ActorId <> N'guest'
                  AND (e.[Action] IN (N'OrderEdited', N'StatusChanged', N'WaybillUpdated', N'ManufactureReady',
                                      N'Expired', N'WarehouseActivated', N'CreditIssued')
                    OR (e.[Action] = N'Split'
                        AND TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON(e.Details) = 1 THEN e.Details END, '$.Parent')) = o.N))
                UNION ALL
                SELECT o.N, N'U', r.ActorId
                FROM [Orders] AS o
                JOIN [OrderRevisions] AS r ON r.OrderN = o.N AND r.AgreedAtUtc = o.UpdatedAt
                WHERE o.UpdateById IS NULL AND r.ActorId <> N'guest'
            ), Proven AS (
                SELECT N, Operation, MIN(ActorId) AS ActorId
                FROM Evidence
                WHERE NULLIF(LTRIM(RTRIM(ActorId)), N'') IS NOT NULL AND ActorId <> N'invalid'
                GROUP BY N, Operation
                HAVING COUNT(DISTINCT ActorId COLLATE Latin1_General_100_BIN2) = 1
            ), Authors AS (
                SELECT N, MAX(CASE WHEN Operation = N'C' THEN ActorId END) AS Creator,
                          MAX(CASE WHEN Operation = N'U' THEN ActorId END) AS Editor
                FROM Proven
                GROUP BY N
            )
            UPDATE o
            SET CreateById = COALESCE(o.CreateById, a.Creator),
                UpdateById = COALESCE(o.UpdateById, a.Editor)
            FROM [Orders] AS o
            JOIN Authors AS a ON a.N = o.N
            WHERE (o.CreateById IS NULL AND a.Creator IS NOT NULL)
               OR (o.UpdateById IS NULL AND a.Editor IS NOT NULL);
            """);

        AuditIndexes(m, false);
        foreach (var field in Fields) Upgrade(m, field);
        // Original postings and subsequent payments, transfers and credits also used to
        // change the timestamp. Only replacing the supplier's number edited the record.
        Batch(m, """
            UPDATE d SET UpdateById = lastEdit.ActorId, UpdatedAt = lastEdit.CreatedAt
            FROM Documents d
            OUTER APPLY (
                SELECT TOP (1) h.ActorId, h.CreatedAt
                FROM DocumentHistory h
                WHERE h.DocumentN = d.N AND h.[Action] = N'SupplierNumber'
                ORDER BY h.CreatedAt DESC, h.N DESC
            ) lastEdit
            WHERE lastEdit.ActorId IS NOT NULL OR d.UpdatedAt = d.CreatedAt
                OR EXISTS (SELECT 1 FROM DocumentHistory h WHERE h.DocumentN = d.N AND h.CreatedAt = d.UpdatedAt
                           AND h.[Action] IN (N'SupplierPayment', N'TransferReversed', N'Credited'));
            """);
        AuditIndexes(m, true);
    }

    protected override void Down(MigrationBuilder m)
    {
        AuditIndexes(m, false);
        foreach (var field in Fields.Reverse()) Downgrade(m, field);
        AuditIndexes(m, true);
        m.DropColumn("UpdatedAtUtc", "Invoices");
        m.DropColumn("UpdatedAt", "Invoices");
        m.DropColumn("UpdateById", "Invoices");
        m.DropColumn("UpdateById", "Documents");
        m.DropColumn("UpdateById", "Orders");
        m.DropColumn("CreateById", "Orders");
        m.RenameColumn(name: "CreateById", table: "Documents", newName: "CreatedById");
        m.RenameColumn(name: "CreateById", table: "Invoices", newName: "ActorId");
    }
}
