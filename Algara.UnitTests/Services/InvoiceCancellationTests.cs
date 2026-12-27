using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Services;

public sealed class InvoiceCancellationTests
{
    private static readonly InvoiceParty Original = new("Клиент", "ЕИК", "123", null, "София", "А");
    private static readonly InvoiceParty Other = new("Друга фирма", "ЕИК", "456", null, "Пловдив", "Б");

    private static CancellationForm Form(string kind = "client", int type = InvoiceType.Sale, bool standalone = true) => new()
    {
        Original = new(7, type, "0000000007", new(2026, 12, 21), Original, 100m, 20m, 120m,
            type is InvoiceType.Credit or InvoiceType.Debit ? "Транспорт" : null, "В брой", []),
        Input = new CancellationInput
        {
            SubmissionId = Guid.NewGuid(), CompanyN = 9, InvoiceN = 7, Kind = kind, Reason = "Грешка при издаване",
            Journal = "no", RetainedN = kind == "duplicate" ? 6 : null, Verified = kind == "duplicate"
        },
        Issuer = new("Издател", "ЕИК", "789", "BG789", "Пловдив", "В"),
        Recipient = Other, Standalone = standalone, Paid = 0m, NextNumber = "0000000008"
    };

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    [InlineData("maybe")]
    public void UnknownJournalStatusRequiresReview(string? value)
    {
        var form = Form();
        form.Input.Journal = value;
        Assert.NotNull(CancellationRules.Check(form));
    }

    [Fact]
    public void AReplacementNeedsTheOriginalNumberReasonAndANewNumber()
    {
        var form = Form();
        form.Input.Journal = "yes";
        Assert.Null(CancellationRules.Check(form));
        form.Input.InvoiceN++;
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.InvoiceN--;
        form.Input.Reason = " ";
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Reason = new string('а', 351);
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Reason = new string('а', 350);
        Assert.Null(CancellationRules.Check(form));
        form.NextNumber = null;
        Assert.NotNull(CancellationRules.Check(form));
    }

    [Theory]
    [InlineData(InvoiceType.Sale)]
    [InlineData(InvoiceType.Advance)]
    public void CorrectingPartyDetailsDiffersFromChangingTheBuyer(int type)
    {
        var form = Form("client", type);
        Assert.Null(CancellationRules.Check(form));
        form.Recipient = Original with { RegistrationNumber = " 123 ", Address = "Нов адрес" };
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Kind = "data";
        form.Recipient = Original;
        Assert.NotNull(CancellationRules.Check(form));
        form.Recipient = Original with { Address = "Нов адрес" };
        Assert.Null(CancellationRules.Check(form));
        form.Recipient = Original with { Address = " " };
        Assert.NotNull(CancellationRules.Check(form));
    }

    [Fact]
    public void AFinalInvoiceWithADeductionMustKeepTheAdvanceBuyer()
    {
        var form = Form();
        form.HasAdvance = true;
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Kind = "data";
        Assert.NotNull(CancellationRules.Check(form));
        form.Recipient = Original with { Address = "Нов адрес" };
        Assert.Null(CancellationRules.Check(form));
        form.Input.Kind = "amount";
        Assert.NotNull(CancellationRules.Check(form));
    }

    [Theory]
    [InlineData(InvoiceType.Credit)]
    [InlineData(InvoiceType.Debit)]
    public void AnIssuedNoteAllowsOnlyAChangeOfGrounds(int type)
    {
        var form = Form("client", type);
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Kind = "text";
        form.Input.Grounds = " Транспорт ";
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Grounds = new string('а', 251);
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Grounds = "Монтаж";
        Assert.Null(CancellationRules.Check(form));
    }

    [Theory]
    [InlineData(InvoiceType.Sale)]
    [InlineData(InvoiceType.Advance)]
    public void AnOperatorErrorRequiresNoNewNumberBuyerOrDuplicate(int type)
    {
        var form = Form("operator", type, standalone: false);
        form.NextNumber = null;
        form.Recipient = null;
        form.Input.Reason = "Операторска грешка";
        if (type == InvoiceType.Sale)
        {
            form.Receipts.Add(new(13, "11", new(2026, 12, 26), 1029, "Магазин", "Фирма", 330m, null));
            form.Paid = 330m;
            form.Due = 0m;
        }
        Assert.False(form.Input.IssuesReplacement);
        Assert.Null(CancellationRules.Check(form));
        form.Input.Journal = "yes";
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Journal = "unknown";
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Journal = "no";
        form.Input.Reason = " ";
        Assert.NotNull(CancellationRules.Check(form));
    }

    [Theory]
    [InlineData(InvoiceType.Credit)]
    [InlineData(InvoiceType.Debit)]
    [InlineData(InvoiceType.Proforma)]
    [InlineData(InvoiceType.SalesReport)]
    public void AnOperatorErrorCannotCancelANoteOrReport(int type)
    {
        Assert.NotNull(CancellationRules.Check(Form("operator", type)));
    }

    [Fact]
    public void AnOperatorErrorCannotOrphanStandalonePaymentsOrHandover()
    {
        var form = Form("operator");
        Assert.Null(CancellationRules.Check(form));
        form.Paid = 10m;
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Kind = "duplicate";
        Assert.Null(form.OperatorProblem);
        form.Input.Kind = "operator";
        form.Paid = 0m;
        form.HasStandalonePayments = true;
        Assert.NotNull(CancellationRules.Check(form));
        form.HasStandalonePayments = false;
        form.Receipts.Add(new(321, "321", new(2026, 12, 22), null, "Магазин", "Клиент", 120m, null));
        Assert.NotNull(CancellationRules.Check(form));
    }

    [Fact]
    public void OnlyAVerifiedDuplicateCanBeCancelledWithoutAnotherNumber()
    {
        var form = Form("duplicate");
        form.NextNumber = null;
        Assert.NotNull(CancellationRules.Check(form));
        form.Duplicates.Add(new(6, "0000000006"));
        Assert.Null(CancellationRules.Check(form));
        form.Input.Verified = false;
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Verified = true;
        form.Input.Journal = "yes";
        Assert.NotNull(CancellationRules.Check(form));
        form.Input.Journal = "no";
        form.Receipts.Add(new(321, "321", new(2026, 12, 22), null, "Магазин", "Клиент", 120m, null));
        Assert.NotNull(CancellationRules.Check(form));
    }

    private static Invoice Sale(int id) => new()
    {
        N = id, CompanyN = 9, PartnerN = 11, InvoiceTypeN = InvoiceType.Sale, Direction = DocumentDirection.Outgoing,
        Number = id.ToString("D10"), InvoiceDate = new(2026, 12, id), Standalone = new() { RecipientN = 21 },
        NetAmount = 100m, VatAmount = 20m, TotalAmount = 120m,
        Items =
        [
            new() { N = id * 10, Name = "Стол", Unit = "бр.", ProductN = 17, VariantN = 23, Quantity = 1,
                UnitPrice = 80m, GrossUnitPrice = 96m, VatRate = 20m, NetAmount = 80m, VatAmount = 16m, TotalAmount = 96m },
            new() { N = id * 10 + 1, Name = "Монтаж", Unit = "бр.", IsService = true, Quantity = 1,
                UnitPrice = 20m, GrossUnitPrice = 24m, VatRate = 20m, NetAmount = 20m, VatAmount = 4m, TotalAmount = 24m }
        ]
    };

    [Fact]
    public void DuplicatesMatchFrozenRowsRegardlessOfOrderButRequireTheSameFirmAndSite()
    {
        var original = Sale(6);
        var duplicate = Sale(7);
        duplicate.Items.Reverse();
        Assert.True(CancellationRules.SameSale(original, duplicate));
        Assert.False(CancellationRules.SameSale(original, original));
        duplicate.Direction = DocumentDirection.Incoming;
        Assert.False(CancellationRules.SameSale(original, duplicate));
        duplicate.Direction = DocumentDirection.Outgoing;
        duplicate.Items[1].VariantN++;
        Assert.False(CancellationRules.SameSale(original, duplicate));
        duplicate = Sale(7);
        duplicate.Standalone!.RecipientN++;
        Assert.False(CancellationRules.SameSale(original, duplicate));
        duplicate = Sale(7);
        duplicate.PartnerN++;
        Assert.False(CancellationRules.SameSale(original, duplicate));
        duplicate = Sale(7);
        duplicate.CompanyN++;
        Assert.False(CancellationRules.SameSale(original, duplicate));
        duplicate = Sale(7);
        duplicate.Status = "Cancelled";
        Assert.False(CancellationRules.SameSale(original, duplicate));
    }

    [Fact]
    public void ReviewIncludesSourceKeysAndFrozenDetailsEvenWithUnchangedAmounts()
    {
        var invoice = Sale(7);
        static string Signature(Invoice invoice) => CancellationRules.Hash(CancellationRules.Lines(invoice));
        var reviewed = Signature(invoice);
        invoice.Items.Reverse();
        Assert.Equal(reviewed, Signature(invoice));
        invoice.Items[0].SourceInvoiceItemN = 87;
        Assert.NotEqual(reviewed, Signature(invoice));
        var source = Signature(invoice);
        invoice.Items[0].Details = new() { PreviousPrice = 24m, NewPrice = 48m, PreviousTotal = 24m };
        Assert.NotEqual(source, Signature(invoice));
    }

    [Fact]
    public void OneActionPerOriginalAndOneOriginalPerReplacementPreserveTheWholeHistory()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var actions = model.FindEntityType(typeof(InvoiceCancellation))!;
        var receipts = model.FindEntityType(typeof(ReceiptReplacement))!;
        Assert.Equal(nameof(InvoiceCancellation.InvoiceN), Assert.Single(actions.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(nameof(ReceiptReplacement.DocumentN), Assert.Single(receipts.FindPrimaryKey()!.Properties).Name);
        Assert.Contains(actions.GetIndexes(), x => x.IsUnique && x.Properties.Single().Name == nameof(InvoiceCancellation.SubmissionId));
        Assert.Contains(actions.GetForeignKeys(), f => !f.IsUnique && f.Properties.Single().Name == nameof(InvoiceCancellation.RetainedN));
        foreach (var entity in new[] { actions, receipts })
        {
            Assert.Empty(entity.GetSeedData());
            Assert.All(entity.GetForeignKeys(), f => Assert.Equal(DeleteBehavior.Restrict, f.DeleteBehavior));
            Assert.Contains(entity.GetForeignKeys(), f => f.IsUnique && f.Properties.Single().Name == "ReplacementN");
        }
        Assert.Contains(actions.GetCheckConstraints(), c => c.Name == "CK_InvoiceCancellations_Target" &&
            c.Sql.Contains("[InJournal] = 0") && c.Sql.Contains("[RetainedN] <> [InvoiceN]") &&
            c.Sql.Contains("[Kind] = 'operator' AND [ReplacementN] IS NULL AND [RetainedN] IS NULL AND [InJournal] = 0"));
    }

    [Theory]
    [InlineData(typeof(StandaloneInvoice), nameof(StandaloneInvoice.LedgerN))]
    [InlineData(typeof(DocumentItem), nameof(DocumentItem.OriginalItemN))]
    public void AReplacementCanReferBackToTheFirstLedgerOrStockLine(Type type, string key)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var table = db.Model.FindEntityType(type)!;
        var link = Assert.Single(table.GetForeignKeys(), f => f.Properties.Count == 1 && f.Properties[0].Name == key);
        Assert.Equal(table, link.PrincipalEntityType);
        Assert.False(link.IsRequired);
        Assert.Equal(DeleteBehavior.Restrict, link.DeleteBehavior);
    }

    [Fact]
    public void AnOriginalAndItsReplacementCanInvoiceTheSameDocumentItem()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var item = db.Model.FindEntityType(typeof(InvoiceItem))!;
        var source = Assert.Single(item.GetForeignKeys(), f => f.PrincipalEntityType.ClrType == typeof(DocumentItem));
        Assert.False(source.IsUnique);
        Assert.Equal(nameof(InvoiceItem.DocumentItemN), Assert.Single(source.Properties).Name);
        var index = Assert.Single(item.GetIndexes(), x => x.IsUnique &&
            x.Properties.Any(p => p.Name == nameof(InvoiceItem.DocumentItemN)));
        Assert.Equal(new[] { nameof(InvoiceItem.InvoiceN), nameof(InvoiceItem.DocumentItemN) },
            index.Properties.Select(p => p.Name));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, 11)]
    [InlineData(true, null)]
    [InlineData(true, 11)]
    public void MovingATrackedReceiptLineChangesOnlyItsHeaderAndStandaloneSource(bool standalone, int? legacy)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var line = new DocumentItem
        {
            N = 20, OriginalItemN = legacy, ProductN = 9, Quantity = -2, UnitPrice = 120m,
            CostPrice = legacy.HasValue ? null : 53.123456m, StockValue = legacy.HasValue ? null : -106.246912m,
            SourceInvoiceItemN = standalone ? 21 : null
        };
        var original = new Document { N = 1, Items = [line], IsCancelled = true };
        db.Attach(original);
        var replacement = new Document { N = 2 };
        db.Add(replacement);
        if (standalone) line.SourceInvoiceItemN = 22;
        line.Document = replacement;
        db.ChangeTracker.DetectChanges();

        Assert.Empty(original.Items);
        Assert.Same(line, Assert.Single(replacement.Items));
        Assert.Equal(legacy, line.OriginalItemN);
        Assert.Equal(20, line.N);
        Assert.Equal(replacement.N, line.DocumentN);
        var entry = Assert.Single(db.ChangeTracker.Entries<DocumentItem>());
        Assert.Equal(EntityState.Modified, entry.State);
        var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name).Order();
        Assert.Equal(standalone ? new[] { nameof(DocumentItem.DocumentN), nameof(DocumentItem.SourceInvoiceItemN) }
            : new[] { nameof(DocumentItem.DocumentN) }, changed);
    }

    [Fact]
    public void OnlyOperationalQueriesHideCancelledRows()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        Assert.DoesNotContain("WHERE", db.Invoices.Select(i => i.N).ToQueryString());
        Assert.DoesNotContain("WHERE", db.Documents.Select(d => d.N).ToQueryString());
        Assert.Contains("Cancelled", db.ActiveInvoices.Select(i => i.N).ToQueryString());
        Assert.Contains("IsCancelled", db.ActiveDocuments.Select(d => d.N).ToQueryString());
        Assert.Contains("IsCancelled", db.ActiveInvoiceReceipts.Select(r => r.InvoiceN).ToQueryString());
        Assert.Contains("IsCancelled", db.InvoiceAdvances.Select(d => d.InvoiceN).ToQueryString());
        Assert.Contains("IsCancelled", db.InvoiceCreditNotes.Select(d => d.InvoiceN).ToQueryString());
        Assert.Contains("IsCancelled", db.InvoiceDebitNotes.Select(d => d.InvoiceN).ToQueryString());
        Assert.Contains("IsCancelled", db.InvoiceDebitLines.Select(l => l.N).ToQueryString());
        Assert.Contains("IsCancelled", db.InvoiceAdvanceDeductions.Select(l => l.N).ToQueryString());
    }
}
