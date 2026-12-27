using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class DebitNoteRulesTests
{
    private static readonly DateOnly Day = new(2026, 12, 26);
    private static DebitSourceLine Goods => new(12, "Стол", "Дъб", "бр.", false, 2, 1, 400m)
        { ProductN = 72, VariantN = 9, Sku = "CH-OAK" };
    private static DebitLineInput Price(decimal price, int n = 12) => new() { SourceInvoiceItemN = n, Price = price };
    private static DebitLineInput Service(string name, decimal price) => new() { Name = name, Price = price };

    private static DebitNotePreview Example()
    {
        var (lines, error) = DebitNoteRules.Calculate([Goods], [Price(230m), Service(" Монтаж ", 60m)], 400m);
        Assert.Null(error);
        return new(1, 2, new("Издател", "ЕИК", "123", null, "Пловдив", "А"),
            new("Клиент", "ЕИК", "456", null, "София", "Б"), 3, "0000000007", Day.AddDays(-1),
            4, "80", 5, Day, Day, "Промяна по договор", 1, "В брой", lines, 100, 20, 120, 0);
    }

    [Fact]
    public void OneNoteCombinesRemainingUnitsAndSeparateServices()
    {
        var note = Example();
        Assert.Equal(120, note.DueAfter);
        Assert.Collection(note.Lines,
            item => Assert.Equal((12, 2, 200m, 230m, 60m), (item.SourceInvoiceItemN!.Value,
                item.Quantity, item.PreviousPrice, item.Price, item.Total)),
            service => Assert.Equal((null, "Монтаж", true, 1, 60m),
                (service.SourceInvoiceItemN, service.Name, service.IsService, service.Quantity, service.Total)));
        Assert.Equal(note.Net, note.Lines.Sum(l => l.Net));
        Assert.Equal(note.Vat, note.Lines.Sum(l => l.Vat));
    }

    [Fact]
    public void ValueOnlyCreditOfOneCentIsPreservedAcrossThreeUnits()
    {
        var (lines, error) = DebitNoteRules.Calculate(
            [Goods with { Quantity = 3, Amount = 599.99m }], [Price(210)], 599.99m);
        Assert.Null(error);
        var row = Assert.Single(lines);
        Assert.Equal(199.996667m, row.PreviousPrice);
        Assert.Equal(30.01m, row.Total);
        Assert.Equal(30.01m, row.Net + row.Vat);
        var note = Example() with { Lines = lines, Total = row.Total, Net = row.Net, Vat = row.Vat };
        var invoice = DebitNoteRules.Create(note, Guid.NewGuid(), "0000000008", "a", "Автор", DateTime.Now, "abc");
        var line = Assert.Single(invoice.Items);
        Assert.Equal(InvoiceLineType.Debit, line.LineType);
        Assert.Equal(30.01m, line.TotalAmount);
        var prices = Assert.IsType<InvoiceItemDetail>(line.Details);
        Assert.Equal(599.99m, prices.PreviousTotal);
        Assert.Equal(199.996667m, prices.PreviousPrice);
        Assert.Equal(210m, prices.NewPrice);
        Assert.Null(prices.CreditNotes);
    }

    [Fact]
    public void VatIsDistributedAtDocumentLevel()
    {
        var (lines, error) = DebitNoteRules.Calculate([Goods],
            [Price(200.01m), Service("Монтаж", 0.02m), Service("Доставка", 0.02m)], 400m);
        Assert.Null(error);
        Assert.Equal(0.06m, lines.Sum(l => l.Total));
        Assert.Equal(0.05m, lines.Sum(l => l.Net));
        Assert.Equal(0.01m, lines.Sum(l => l.Vat));
        Assert.All(lines, l => Assert.Equal(l.Total, l.Net + l.Vat));
    }

    [Fact]
    public void InvalidOrAmbiguousRequestsProduceNoPartialLines()
    {
        DebitLineInput[][] inputs = [[], [Price(230), Price(250)], [Price(250, 13)], [Price(200)], [Price(199)],
            [Price(250), Service(" ", 50)], [Service("Монтаж", 0)], [Price(201.001m)], [Price(10000000)],
            [new() { SourceInvoiceItemN = 12, Name = "Подмяна", Price = 201m }],
            [Service(new string('a', 151), 50)], [Service("а\nб", 50)], [new()],
            Enumerable.Repeat(Service("Монтаж", 20), 101).ToArray()];
        foreach (var input in inputs)
        {
            var (rows, error) = DebitNoteRules.Calculate([Goods], input, 400m);
            Assert.NotNull(error);
            Assert.Empty(rows);
        }
        Assert.NotNull(DebitNoteRules.Calculate([Goods with { Quantity = 0 }], [Price(230)], 0m).Error);
        Assert.NotNull(DebitNoteRules.Calculate([Goods], [Price(230)], 999999998m).Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IssuedDocumentRetainsOriginalPartiesReferenceAndDueAtIssue(bool standalone)
    {
        var note = Example();
        if (standalone) note = note with { OrderN = null, ReceiptN = null, ReceiptNumber = null, DueBefore = -20m };
        var invoice = DebitNoteRules.Create(note, Guid.NewGuid(), "0000000008", "a", "Автор", DateTime.Now, "abc");
        Assert.Equal(InvoiceType.Debit, invoice.InvoiceTypeN);
        Assert.Equal(InvoiceNumber.Issued, invoice.InvoiceNumberN);
        Assert.Equal("DebitNoteIssued", Assert.Single(invoice.History).Action);
        var details = Assert.IsType<InvoiceDetail>(invoice.Details);
        Assert.Equal(InvoiceType.Debit, details.InvoiceTypeN);
        Assert.Equal(3, details.SourceInvoiceN);
        Assert.Equal(note.OrderN, details.OrderN);
        Assert.Equal(note.ReceiptN, details.DocumentN);
        Assert.Equal(note.ReceiptNumber, details.DocumentNumber);
        Assert.Equal(note.DueBefore, details.DueBefore);
        Assert.Null(details.PaymentN);
        Assert.Empty(invoice.Receipts);
        Assert.Collection(invoice.Items, increase =>
        {
            Assert.Equal(InvoiceLineType.Debit, increase.LineType);
            Assert.Equal(12, increase.SourceInvoiceItemN);
            Assert.Equal((Goods.ProductN, Goods.VariantN, Goods.Sku), (increase.ProductN, increase.VariantN, increase.Sku));
            Assert.Equal(2, increase.Quantity);
            Assert.Equal(25m, increase.UnitPrice);
            Assert.Equal((50m, 10m, 60m), (increase.NetAmount, increase.VatAmount, increase.TotalAmount));
            var prices = Assert.IsType<InvoiceItemDetail>(increase.Details);
            Assert.Equal(400m, prices.PreviousTotal);
            Assert.Equal(200m, prices.PreviousPrice);
            Assert.Equal(230m, prices.NewPrice);
        }, service =>
        {
            Assert.Equal(InvoiceLineType.AdditionalService, service.LineType);
            Assert.Null(service.SourceInvoiceItemN);
            Assert.Null(service.Details);
            Assert.Null(service.ProductN);
            Assert.Equal(50m, service.UnitPrice);
            Assert.True(service.IsService);
            Assert.Equal(("Монтаж", 1, 60m), (service.Name, service.Quantity, service.TotalAmount));
        });
        Assert.Equal(invoice.TotalAmount, invoice.Items.Sum(l => l.TotalAmount));
        var issued = DebitNoteRules.Read(invoice);
        Assert.Equal(note.Lines.ToArray(), issued.Lines.ToArray());
        Assert.Equal(note with { Number = "0000000008", IssuedBy = "Автор", Lines = issued.Lines }, issued);
    }

    [Fact]
    public void OnlyTheSelectedPartAndItsActualBalanceAffectConfirmation()
    {
        var form = new DebitNoteForm
        {
            Input = new(), Preview = Example(), Lines = [Goods], Selected = new(4, "80", 5, 600, 200, 0, 400)
        };
        var fingerprint = DebitNoteRules.Fingerprint(form);
        form.Token = "protected";
        form.Parts.Add(new(8, "84", 6, 800, 0, 0, 0));
        Assert.Equal(fingerprint, DebitNoteRules.Fingerprint(form));
        form.Selected = form.Selected with { Paid = 410 };
        Assert.NotEqual(fingerprint, DebitNoteRules.Fingerprint(form));
        form.Selected = form.Selected with { Paid = 400 };
        form.Lines[0] = Goods with { Amount = 399.99m };
        Assert.NotEqual(fingerprint, DebitNoteRules.Fingerprint(form));
    }

    [Fact]
    public void SubsequentReturnsUseIncreasedValueWithoutInstallationOrAlreadyReturnedUnits()
    {
        var item = new DocumentItem { N = 44, Quantity = -3, UnitPrice = 200m };
        var previous = new DocumentItem { SourceDocumentItemN = 44, Quantity = 1, UnitPrice = 200m };
        var increases = new Dictionary<int, decimal> { [44] = 60m, [45] = 90m };
        var rest = Assert.Single(SaleRules.Remaining([item], [previous], increases));
        Assert.Equal((2, 460m), (rest.Quantity, rest.Amount));
        var returned = SaleRules.CreditLine(item, rest, new() { Quantity = 1 })!;
        Assert.Equal(230m, returned.SaleLineTotal);
        var last = Assert.Single(SaleRules.Remaining([item], [previous, returned], increases));
        Assert.Equal((1, 230m), (last.Quantity, last.Amount));
        Assert.Null(SaleRules.CreditLine(item, last, new() { ValueOnly = true, CreditAmount = 230.01m }));
        Assert.Empty(SaleRules.Remaining([item], [previous, returned, returned], increases));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AmountDueCannotBeRaisedWithoutTheCorrespondingNewNote(bool standalone)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        if (standalone)
        {
            var bill = new StandaloneInvoice { InvoiceN = 3 };
            db.Attach(bill);
            bill.DebitedAmount = 10m;
        }
        else
        {
            var order = new Order { N = 5 };
            db.Attach(order);
            order.DebitedAmount = 10m;
        }
        var error = Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        Assert.Contains("requires a debit note", error.Message);
    }

    [Fact]
    public void ChangingTheRecipientAlongsideAValidIncreaseIsRejected()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var bill = new StandaloneInvoice { InvoiceN = 3, RecipientN = 2 };
        db.Attach(bill);
        var note = Example() with { OrderN = null, ReceiptN = null, ReceiptNumber = null };
        db.Add(DebitNoteRules.Create(note, Guid.NewGuid(), "0000000008", "a", "Автор", DateTime.Now, "abc"));
        bill.DebitedAmount = note.Total;
        bill.RecipientN = 7;
        var error = Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        Assert.Contains("recipients", error.Message);
    }

    [Fact]
    public void ServiceAddedOnNoteCannotKeepAFullyReturnedReceiptInPicker()
    {
        var order = new Order { N = 8, Status = OrderStatus.Delivered, TotalAmount = 200, DebitedAmount = 90, CreditedAmount = 230 };
        var doc = new Document { N = 6, OrderN = 8, DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing,
            Store = new Store { Partner = new Partner { IsActive = true } } };
        var note = new Invoice { Status = "Issued", InvoiceTypeN = InvoiceType.Debit, Direction = DocumentDirection.Outgoing,
            Details = new() { OrderN = 8, InvoiceTypeN = InvoiceType.Debit } };
        var lines = new InvoiceItem[]
        {
            new() { Invoice = note, LineType = InvoiceLineType.Debit, SourceInvoiceItemN = 7, TotalAmount = 30 },
            new() { Invoice = note, LineType = InvoiceLineType.AdditionalService, IsService = true, TotalAmount = 60 }
        };
        Assert.Empty(SalesQueries.ReceiptsForCredit(new[] { doc }.AsQueryable(), new[] { order }.AsQueryable(),
            Array.Empty<DocumentItem>().AsQueryable(), lines.AsQueryable()));
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var query = SalesQueries.ReceiptsForCredit(db.Documents, db.Orders, db.DocumentItems, db.InvoiceDebitLines);
        var sql = query.ToQueryString();
        Assert.Contains("[InvoiceItems]", sql);
        Assert.Contains("[InvoiceDetails]", sql);
        Assert.Contains("[LineType]", sql);
        order.CreditedAmount -= 0.01m;
        Assert.Single(SalesQueries.ReceiptsForCredit(new[] { doc }.AsQueryable(), new[] { order }.AsQueryable(),
            Array.Empty<DocumentItem>().AsQueryable(), lines.AsQueryable()));
    }
}
