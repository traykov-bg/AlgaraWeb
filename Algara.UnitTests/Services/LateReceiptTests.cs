using Algara.Data.Models;
using Algara.Web.Services.Warehouse;

namespace Algara.UnitTests.Services;

public sealed class LateReceiptTests
{
    private static readonly DateOnly Old = new(2026, 11, 21);
    private static readonly DateOnly Activated = new(2026, 12, 21);
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static OrderItem Goods(int qty = 1, int deducted = 0) => new()
    {
        N = 14, ProductN = 9, OrderN = 16, Quantity = qty, ReservedQuantity = qty,
        DeductedQuantity = deducted, UnitPrice = 199.49m, ProductName = "Артикул"
    };

    private static StoreReservation Held(int qty = 1) => new()
    {
        OrderItemN = 14, Quantity = qty,
        StoreStock = new StoreStock { StoreN = 6, ProductN = 9, Quantity = 10, ReservedQuantity = 3 + qty }
    };

    [Fact]
    public void FirstHandoverReleasesOnlyTheOrderHold()
    {
        var view = new Algara.Web.ViewModels.Admin.HandoverStock("Стол", 10, 5, 2, 2);
        Assert.Equal(8, view.After);
        Assert.Equal(3, view.Other);
        Assert.Equal(5, view.Free);
    }

    [Fact]
    public void InternalIssuesProductionAndTransfersAreNotCustomerReceipts()
    {
        var documents = new[] { DocumentType.Transfer, DocumentType.Production, DocumentType.OrderIssue,
                DocumentType.Credit, DocumentType.Receipt }
            .SelectMany(t => Enum.GetValues<DocumentDirection>().Select(direction =>
                new Document { DocumentTypeN = t, OrderN = 5, Direction = direction })).AsQueryable();
        var sales = OrderIssueService.Sales(documents).ToArray();
        Assert.Equal(new[] { DocumentType.Credit, DocumentType.Receipt }, sales.Select(d => d.DocumentTypeN));
        Assert.All(sales, d => Assert.Equal(DocumentDirection.Outgoing, d.Direction));
        Assert.True(new WarehousePermissions { Stock = true }.CanOpen(DocumentType.OrderIssue, DocumentDirection.Outgoing));
        Assert.False(new WarehousePermissions { Sales = true }.CanOpen(DocumentType.OrderIssue, DocumentDirection.Outgoing));
    }

    [Fact]
    public void HistoricalOrder16KeepsBothDatesAndDoesNotInventAStockValueOrAnotherSale()
    {
        var row = Goods(deducted: 1);
        var plan = LateReceiptPlan.Decide([row], [], null, Old, Activated);
        Assert.NotNull(plan);
        Assert.Equal(LateIssue.Catalogue, plan.Kind);
        var receipt = new Document
        {
            N = 55, OrderN = 16, Direction = DocumentDirection.Outgoing, DocumentTypeN = DocumentType.Receipt,
            DocumentDate = Today, PostedOn = Today, TotalAmount = 199.49m, PaidAtIssue = 100m + 99.49m,
            NetAmount = 166.24m, VatAmount = 33.25m,
            Items = [WarehousePostingService.AgreedItem(row), WarehousePostingService.AgreedItem(
                new OrderItem { N = 15, ProductName = "Доставка", IsService = true, Quantity = 1 })]
        };
        plan.Apply(receipt);
        Assert.Equal(Old, receipt.HandoverOn);
        Assert.Equal(Today, receipt.DocumentDate);
        Assert.True(receipt.Items[0].IsCatalogueIssue);
        Assert.False(receipt.Items[1].IsCatalogueIssue);
        Assert.All(receipt.Items, line => { Assert.Null(line.StockValue); Assert.Null(line.OriginalItemN); });
        Assert.Equal(0m, receipt.TotalAmount - receipt.PaidAtIssue);
        var order = new Order { N = 16, Status = OrderStatus.Delivered, TotalAmount = receipt.TotalAmount };
        Assert.NotNull(SalesQueries.HandoverBlockReason(receipt, order, Today));
        Assert.Empty(SalesQueries.ReceiptsForInvoice(new[] { receipt }.AsQueryable(),
            new[] { order }.AsQueryable(), Array.Empty<InvoiceReceipt>().AsQueryable()));

        var sale = new ReportHandover(55, 16, "55", Old, Today.ToDateTime(TimeOnly.MinValue), Guid.NewGuid(), null)
        { Catalogue = true };
        var dec = new ReportAccount(new(2026, 12, 1), new(16, null, "Клиент", true, OrderStatus.Delivered, false,
            199.49m, false, false), new("retail", "Клиент"), [sale], [], [], [], [], [new(2026, 11, 1)], []);
        Assert.Empty(dec.Build([], [
            new(3, 16, PaymentEntryKind.Receipt, Old, Old.ToDateTime(new TimeOnly(12, 0)), Guid.NewGuid(), 100m, null, ""),
            new(16, 16, PaymentEntryKind.Receipt, new(2026, 12, 24), new(2026, 12, 24), Guid.NewGuid(), 99.49m, null, "")
        ]));
    }

    [Fact]
    public void ExistingWarehouseIssueIsLinkedWithoutMovingTheUnitsOrChangingItsCost()
    {
        var row = Goods(2);
        row.ReservedQuantity = 0;
        var line = WarehousePostingService.AgreedItem(row);
        line.N = 900;
        line.CostPrice = 33.333333m;
        line.StockValue = -66.666666m;
        var issue = new Document
        {
            StoreN = 6, PostedOn = Today.AddDays(-1), CreatedAtUtc = new DateTime(2026, 12, 28, 10, 0, 0),
            SubmissionId = Guid.NewGuid(), Items = [line]
        };
        var plan = LateReceiptPlan.Decide([row], [], issue, Today.AddDays(-2), Activated);
        Assert.NotNull(plan);
        var receipt = new Document { Items = [WarehousePostingService.AgreedItem(row)], DocumentDate = Today };
        plan.Apply(receipt);
        Assert.Equal(Today.AddDays(-2), receipt.HandoverOn);
        Assert.Equal(issue.PostedOn, receipt.PostedOn);
        Assert.Equal(6, plan.StoreN);
        Assert.Equal(900, receipt.Items.Single().OriginalItemN);
        Assert.Null(receipt.Items.Single().StockValue);
        Assert.Equal(-66.666666m, line.StockValue);
        Assert.Equal(issue.SubmissionId, receipt.OriginalSubmissionId);
        Assert.Null(LateReceiptPlan.Decide([row], [Held(2)], issue, Today, Activated));
        line.Quantity = -1;
        Assert.Null(LateReceiptPlan.Decide([row], [], issue, Today, Activated));
        line.Quantity = -2;
        line.VariantN = 81;
        Assert.Null(LateReceiptPlan.Decide([row], [], issue, Today, Activated));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, false)]
    [InlineData(0, 2, true)]
    [InlineData(1, 0, false)]
    [InlineData(1, 1, false)]
    [InlineData(2, 0, false)]
    [InlineData(2, 2, false)]
    public void OnlyAnExactLiveHoldCanCauseAFirstWithdrawal(int deducted, int held, bool accepted)
    {
        var row = Goods(2, deducted);
        var plan = LateReceiptPlan.Decide([row], held == 0 ? [] : [Held(held)], null, Today, Activated);
        Assert.Equal(accepted, plan?.Kind == LateIssue.Reserved);
    }

    [Fact]
    public void RefuseMismatchedStoreVariantOrShortageEvenWithEnoughHistoricalReservedUnits()
    {
        var row = Goods(2);
        var hold = Held(2);
        hold.StoreStock.VariantN = 12;
        Assert.Null(LateReceiptPlan.Decide([row], [hold], null, Today, Activated));
        hold.StoreStock.VariantN = null;
        hold.StoreStock.Quantity = 4;
        Assert.Null(LateReceiptPlan.Decide([row], [hold], null, Today, Activated));
        hold.StoreStock.Quantity = 10;
        var other = Goods();
        other.N++;
        var another = Held();
        another.OrderItemN++;
        another.StoreStock.StoreN++;
        Assert.Null(LateReceiptPlan.Decide([row, other], [hold, another], null, Today, Activated));
        Assert.Null(LateReceiptPlan.Decide([row], [hold], null, Old, Activated));
        Assert.Null(LateReceiptPlan.Decide([Goods(2, 1)], [], null, Old, Activated));
        Assert.Equal(LateIssue.Services, LateReceiptPlan.Decide([], [], null, Today, Activated)?.Kind);
    }
}
