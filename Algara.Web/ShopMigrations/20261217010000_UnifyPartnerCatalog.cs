using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations;

public partial class UnifyPartnerCatalog : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("CompanyPartnerN", "Partners", type: "int", nullable: true);
        migrationBuilder.AddColumn<string>("Address", "Partners", type: "nvarchar(1500)", maxLength: 1500, nullable: true);
        migrationBuilder.AddColumn<string>("CountryCode", "Partners", type: "nvarchar(2)", maxLength: 2, nullable: true);
        migrationBuilder.AddColumn<string>("RegistrationType", "Partners", type: "nvarchar(20)", maxLength: 20, nullable: true);
        migrationBuilder.AddColumn<string>("RegistrationNumber", "Partners", type: "nvarchar(64)", maxLength: 64,
            nullable: true, collation: "Latin1_General_100_BIN2");
        migrationBuilder.AddColumn<string>("VatNumber", "Partners", type: "nvarchar(64)", maxLength: 64, nullable: true);

        // Keep both key spaces until all links are verified. A legacy company can have the
        // same N as an unrelated partner. Never infer a head office from a site name or ID.
        Execute(migrationBuilder, """
            DECLARE @now datetime2 = SYSUTCDATETIME();
            DECLARE @actor nvarchar(128) = N'20261217010000_UnifyPartnerCatalog';
            DECLARE @spaces nvarchar(32) = NCHAR(9)+NCHAR(10)+NCHAR(11)+NCHAR(12)+NCHAR(13)+NCHAR(133)+NCHAR(160)
                +NCHAR(5760)+NCHAR(8192)+NCHAR(8193)+NCHAR(8194)+NCHAR(8195)+NCHAR(8196)+NCHAR(8197)+NCHAR(8198)
                +NCHAR(8199)+NCHAR(8200)+NCHAR(8201)+NCHAR(8202)+NCHAR(8232)+NCHAR(8233)+NCHAR(8239)+NCHAR(8287)+NCHAR(12288);
            DECLARE @blanks nvarchar(32) = REPLICATE(N' ', DATALENGTH(@spaces)/2);
            CREATE TABLE #Titulars (
                [CompanyN] int NOT NULL PRIMARY KEY,
                [Name] nvarchar(400) COLLATE Cyrillic_General_100_CS_AS NOT NULL,
                [NormalizedName] nvarchar(400) COLLATE Latin1_General_100_BIN2 NULL,
                [RegistrationNumber] nvarchar(64) COLLATE Latin1_General_100_BIN2 NULL,
                [PartnerN] int NULL
            );
            INSERT INTO #Titulars ([CompanyN], [Name], [RegistrationNumber])
            SELECT c.[N], TRIM(TRANSLATE(CONCAT_WS(N' ', c.[Name], c.[LegalForm]), @spaces, @blanks)),
                NULLIF(UPPER(REPLACE(TRANSLATE(COALESCE(NULLIF(c.[NormalizedRegistrationNumber] COLLATE DATABASE_DEFAULT, N''), c.[RegistrationNumber]),
                    @spaces, @blanks) COLLATE Cyrillic_General_100_CS_AS, N' ', N'')), N'')
            FROM [Companies] c WITH (TABLOCKX, HOLDLOCK);
            WHILE EXISTS (SELECT 1 FROM #Titulars WHERE CHARINDEX(N'  ', [Name]) > 0)
                UPDATE #Titulars SET [Name] = REPLACE([Name], N'  ', N' ');
            UPDATE #Titulars SET [NormalizedName] = UPPER([Name]);
            CREATE INDEX IX_Titulars_Name ON #Titulars ([NormalizedName]);

            DECLARE @error nvarchar(2048);
            SELECT TOP (1) @error = CONCAT(N'Фирма № ', t.[CompanyN],
                CASE WHEN LEN(t.[Name]) = 0 THEN N' е без име.'
                     WHEN p.[N] IS NOT NULL THEN CONCAT(N' има същото име като контрагент № ', p.[N], N'.')
                     ELSE CONCAT(N' има същото име като фирма № ', other.[CompanyN], N'.') END,
                N' Уточнете имената преди обединяването.')
            FROM #Titulars t
            LEFT JOIN [Partners] p WITH (TABLOCKX, HOLDLOCK) ON p.[NormalizedSiteName] = t.[NormalizedName]
            LEFT JOIN #Titulars other ON other.[NormalizedName] = t.[NormalizedName] AND other.[CompanyN] < t.[CompanyN]
            WHERE LEN(t.[Name]) = 0 OR p.[N] IS NOT NULL OR other.[CompanyN] IS NOT NULL
            ORDER BY t.[CompanyN], other.[CompanyN];
            IF @error IS NOT NULL THROW 51037, @error, 1;

            -- Preserve the discarded address components, second address and old identifiers
            -- privately in the existing audit store, outside the ordinary edit history.
            INSERT [PartnerCatalogChanges] ([EntityType], [EntityN], [ActorId], [ActorName], [CreatedAtUtc], [BeforeJson], [AfterJson])
            SELECT N'PartnerArchive', p.[N], @actor, N'Обединяване на контрагентите', @now,
                (SELECT p.[CompanyN], p.[Kind], p.[FirstName], p.[MiddleName], p.[LastName],
                    p.[NormalizedFirstName], p.[NormalizedLastName], p.[Address_Country], p.[Address_PostalCode],
                    p.[Address_City], p.[Address_Street], p.[Address_Building], p.[Address_Entrance], p.[Address_Floor],
                    p.[Address_Apartment], p.[Address_Details], p.[DeliveryAddress_Country], p.[DeliveryAddress_PostalCode],
                    p.[DeliveryAddress_City], p.[DeliveryAddress_Street], p.[DeliveryAddress_Building],
                    p.[DeliveryAddress_Entrance], p.[DeliveryAddress_Floor], p.[DeliveryAddress_Apartment],
                    p.[DeliveryAddress_Details] FOR JSON PATH, INCLUDE_NULL_VALUES, WITHOUT_ARRAY_WRAPPER),
                CONVERT(nvarchar(32), p.[N])
            FROM [Partners] p;

            -- Allocate identity values normally and skip any manually reserved codes.
            DECLARE @company int = (SELECT MIN([CompanyN]) FROM #Titulars);
            DECLARE @code nvarchar(32), @number bigint;
            WHILE @company IS NOT NULL
            BEGIN
                WHILE 1=1
                BEGIN
                    SET @number = NEXT VALUE FOR [PartnerCodeNumbers];
                    SET @code = CONVERT(nvarchar(32), @number);
                    IF LEN(@code) < 6 SET @code = RIGHT(N'000000' + @code, 6);
                    IF NOT EXISTS (SELECT 1 FROM [Partners] WHERE [Code] = @code) BREAK;
                END;
                INSERT [Partners] ([Code], [Kind], [GroupN], [SiteName], [NormalizedSiteName], [Phone], [Email],
                    [ContactPerson], [Notes], [IsActive], [AllowAccountLinks], [DeferredPaymentDays], [DepositExempt],
                    [CountryCode], [RegistrationType], [RegistrationNumber], [VatNumber], [Address_City], [Address_Street],
                    [Address_Building], [Address_Entrance], [Address_Floor], [Address_Apartment], [Address_Details])
                SELECT @code, 0, 0, t.[Name], t.[NormalizedName], c.[Phone], c.[Email],
                    c.[Representative], c.[Notes], c.[IsActive], 0, 0, 0,
                    c.[CountryCode], c.[RegistrationType], t.[RegistrationNumber], c.[VatNumber], c.[Address_City],
                    c.[Address_Street], c.[Address_Building], c.[Address_Entrance], c.[Address_Floor],
                    c.[Address_Apartment], c.[Address_Details]
                FROM [Companies] c JOIN #Titulars t ON t.[CompanyN] = c.[N] WHERE c.[N] = @company;
                UPDATE #Titulars SET [PartnerN] = CONVERT(int, SCOPE_IDENTITY()) WHERE [CompanyN] = @company;
                SET @company = (SELECT MIN([CompanyN]) FROM #Titulars WHERE [CompanyN] > @company);
            END;
            CREATE UNIQUE INDEX IX_Titulars_PartnerN ON #Titulars ([PartnerN]);

            -- The old company number remains the lookup key for historical links and
            -- Company events. AfterJson is a JSON integer containing the new partner N.
            INSERT [PartnerCatalogChanges] ([EntityType], [EntityN], [ActorId], [ActorName], [CreatedAtUtc], [BeforeJson], [AfterJson])
            SELECT N'CompanyMap', t.[CompanyN], @actor, N'Обединяване на контрагентите', @now,
                (SELECT c.* FROM [Companies] c WHERE c.[N] = t.[CompanyN] FOR JSON PATH, INCLUDE_NULL_VALUES, WITHOUT_ARRAY_WRAPPER),
                CONVERT(nvarchar(32), t.[PartnerN])
            FROM #Titulars t;

            UPDATE p SET [CompanyPartnerN] = COALESCE(t.[PartnerN], self.[PartnerN]),
                [Address] = NULLIF(CONCAT_WS(N', ',
                    NULLIF(CONCAT_WS(N' ', NULLIF(TRIM(p.[Address_Street]), N''), NULLIF(TRIM(p.[Address_Building]), N'')), N''),
                    N'вх. ' + NULLIF(TRIM(p.[Address_Entrance]), N''),
                    N'ет. ' + NULLIF(TRIM(p.[Address_Floor]), N''),
                    N'ап. ' + NULLIF(TRIM(p.[Address_Apartment]), N''),
                    NULLIF(TRIM(p.[Address_Details]), N'')), N'')
            FROM [Partners] p
            LEFT JOIN #Titulars t ON t.[CompanyN] = p.[CompanyN]
            LEFT JOIN #Titulars self ON self.[PartnerN] = p.[N]
            WHERE p.[CompanyN] IS NOT NULL OR self.[PartnerN] IS NOT NULL OR p.[Address_Street] IS NOT NULL
                OR p.[Address_Building] IS NOT NULL OR p.[Address_Entrance] IS NOT NULL OR p.[Address_Floor] IS NOT NULL
                OR p.[Address_Apartment] IS NOT NULL OR p.[Address_Details] IS NOT NULL;

            IF EXISTS (SELECT 1 FROM [Partners] p LEFT JOIN #Titulars t ON t.[CompanyN] = p.[CompanyN]
                WHERE p.[CompanyN] IS NOT NULL AND (t.[PartnerN] IS NULL OR p.[CompanyPartnerN] IS NULL OR p.[CompanyPartnerN] <> t.[PartnerN]))
              OR EXISTS (SELECT 1 FROM #Titulars t LEFT JOIN [Partners] p ON p.[N] = t.[PartnerN]
                WHERE p.[CompanyPartnerN] IS NULL OR p.[CompanyPartnerN] <> p.[N])
                THROW 51038, N'Непълно прехвърляне на връзките между фирми и обекти.', 1;
            DROP TABLE #Titulars;
            """);

        migrationBuilder.DropForeignKey("FK_Partners_Companies_CompanyN", "Partners");
        migrationBuilder.DropCheckConstraint("CK_Partners_Kind", "Partners");
        migrationBuilder.DropCheckConstraint("CK_Partners_Identity", "Partners");
        migrationBuilder.DropIndex("IX_Partners_CompanyN", "Partners");
        migrationBuilder.DropTable("Companies");
        foreach (var column in new[] { "CompanyN", "Kind", "FirstName", "MiddleName", "LastName", "NormalizedFirstName", "NormalizedLastName" })
            migrationBuilder.DropColumn(column, "Partners");
        foreach (var field in new[] { "Country", "PostalCode", "City", "Street", "Building", "Entrance", "Floor", "Apartment", "Details" })
        {
            migrationBuilder.DropColumn("DeliveryAddress_" + field, "Partners");
            if (field != "City") migrationBuilder.DropColumn("Address_" + field, "Partners");
        }
        migrationBuilder.RenameColumn(name: "Address_City", table: "Partners", newName: "City");
        migrationBuilder.RenameColumn(name: "SiteName", table: "Partners", newName: "Name");
        migrationBuilder.RenameColumn(name: "NormalizedSiteName", table: "Partners", newName: "NormalizedName");
        migrationBuilder.RenameIndex(name: "IX_Partners_NormalizedSiteName", table: "Partners", newName: "IX_Partners_NormalizedName");
        migrationBuilder.CreateIndex("IX_Partners_CompanyPartnerN", "Partners", "CompanyPartnerN");
        migrationBuilder.CreateIndex("IX_Partners_CountryCode_RegistrationType_RegistrationNumber", "Partners",
            columns: new[] { "CountryCode", "RegistrationType", "RegistrationNumber" },
            unique: true, filter: "[RegistrationNumber] IS NOT NULL");
        migrationBuilder.AddForeignKey("FK_Partners_Partners_CompanyPartnerN", "Partners", "CompanyPartnerN",
            "Partners", principalColumn: "N", onDelete: ReferentialAction.Restrict);

        Execute(migrationBuilder, """
            ALTER TABLE [Partners] ADD CONSTRAINT [CK_Partners_Identity]
                CHECK (LEN(LTRIM(RTRIM([Name]))) > 0 AND LEN([NormalizedName]) > 0);
            ALTER TABLE [Partners] ADD CONSTRAINT [CK_Partners_Registration]
                CHECK ((([CompanyPartnerN] IS NULL OR [CompanyPartnerN] <> [N]) AND [CountryCode] IS NULL AND [RegistrationType] IS NULL AND [RegistrationNumber] IS NULL AND [VatNumber] IS NULL) OR ([CompanyPartnerN] = [N] AND [CompanyPartnerN] IS NOT NULL AND [CountryCode] IS NOT NULL AND DATALENGTH([CountryCode]) = 4 AND [CountryCode] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^A-Z]%' AND [RegistrationType] IS NOT NULL AND [RegistrationType] IN (N'EIK', N'BULSTAT', N'FOREIGN')));
            """);

        // A self FK ensures existence only. Also reject chains, cycles and attempts to
        // turn a head office with sites into a person or a site of another company.
        Execute(migrationBuilder, """
            CREATE OR ALTER TRIGGER [TR_Partners_Titular] ON [Partners]
            AFTER INSERT, UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF NOT UPDATE([CompanyPartnerN]) RETURN;
                IF EXISTS (SELECT 1 FROM inserted i
                    JOIN [Partners] t WITH (UPDLOCK, HOLDLOCK) ON t.[N] = i.[CompanyPartnerN]
                    WHERE t.[CompanyPartnerN] IS NULL OR t.[CompanyPartnerN] <> t.[N])
                  OR EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[N] = i.[N]
                    JOIN [Partners] p WITH (UPDLOCK, HOLDLOCK) ON p.[CompanyPartnerN] = i.[N]
                    WHERE d.[CompanyPartnerN] = d.[N] AND (i.[CompanyPartnerN] IS NULL OR i.[CompanyPartnerN] <> i.[N]))
                    THROW 51039, N'Всеки фирмен обект трябва да сочи пряко към фирма титуляр.', 1;
            END;
            """);
    }

    // Defer name binding in idempotent scripts. Rethrow even deferred compilation errors
    // at the caller's level so the migration cannot continue on to the destructive DDL.
    private static void Execute(MigrationBuilder migrationBuilder, string sql) =>
        migrationBuilder.Sql("BEGIN TRY EXEC(N'" + sql.Replace("'", "''") + "'); END TRY BEGIN CATCH THROW; END CATCH;");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Връщането на отделните фирми изисква резервно копие отпреди обединяването.");
}
