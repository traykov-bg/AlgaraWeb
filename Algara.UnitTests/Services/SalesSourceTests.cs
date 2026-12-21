using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class SalesSourceTests
{
    [Theory]
    [InlineData(nameof(AdminSalesController.Orders), false)]
    [InlineData(nameof(AdminSalesController.Receipts), true)]
    public void SelectionRequiresTheSamePermissionAsTheOperation(string action, bool credit)
    {
        var method = typeof(AdminSalesController).GetMethod(action)!;
        var input = credit ? new SaleInput { SourceDocumentN = 9 } : new SaleInput { OrderN = 5 };
        Assert.Contains(WarehousePostingService.SalePermission(input),
            method.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
    }

    [Fact]
    public void OnlyConfirmedOrdersWithoutAnIssuedReceiptCanBeSelected()
    {
        var orders = Enum.GetValues<OrderStatus>().Select(s => new Order { N = (int)s + 1, Status = s })
            .Append(new Order { N = 99, Status = OrderStatus.Confirmed }).AsQueryable();
        var documents = new[] { new Document { OrderN = 99, DocumentTypeN = DocumentType.Sale } };
        var order = Assert.Single(SalesQueries.OrdersForReceipt(orders, documents.AsQueryable()));
        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.NotEqual(99, order.N);
    }

    [Theory]
    [InlineData(OrderStatus.Delivered, true, false, 100, 0, true)]
    [InlineData(OrderStatus.Shipped, true, false, 100, 1, true)]
    [InlineData(OrderStatus.Delivered, true, false, 100, 2, false)]
    [InlineData(OrderStatus.Delivered, true, true, 100, 0, false)]
    [InlineData(OrderStatus.Delivered, true, true, 25, 0, true)]
    [InlineData(OrderStatus.Delivered, false, false, 0, 0, false)]
    [InlineData(OrderStatus.Cancelled, true, false, 0, 0, false)]
    public void CreditPickerRespectsBothRemainingValueAndPhysicalUnits(OrderStatus status, bool active,
        bool service, int credited, int returned, bool eligible)
    {
        var order = new Order { N = 7, Status = status, TotalAmount = 100, CreditedAmount = credited };
        var sale = new Document
        {
            N = 10, DocumentTypeN = DocumentType.Sale, OrderN = order.N,
            Store = new Store { Partner = new Partner { IsActive = active } },
            Items = [new DocumentItem { N = 22, Quantity = 2, IsService = service }]
        };
        var credit = new Document { N = 11, OrderN = order.N, DocumentTypeN = DocumentType.Credit, Store = sale.Store };
        var items = new[]
        {
            new DocumentItem { Document = credit, SourceDocumentItemN = 22, Quantity = 1, ValueOnly = true },
            new DocumentItem { Document = credit, SourceDocumentItemN = 22, Quantity = returned },
            new DocumentItem { Document = credit, SourceDocumentItemN = 23, Quantity = 3 }
        };
        var choices = SalesQueries.ReceiptsForCredit(new[] { sale, credit }.AsQueryable(),
            new[] { order }.AsQueryable(), items.AsQueryable());
        if (eligible) Assert.Same(sale, Assert.Single(choices));
        else Assert.Empty(choices);
    }

    [Fact]
    public void BothSourceFiltersRunInSqlBeforePaging()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var orders = SalesQueries.OrdersForReceipt(db.Orders, db.Documents).OrderBy(o => o.N).Take(10);
        var receipts = SalesQueries.ReceiptsForCredit(db.Documents, db.Orders, db.DocumentItems).OrderBy(d => d.N).Take(10);
        Assert.Contains("NOT EXISTS", orders.ToQueryString());
        Assert.Contains("[SourceDocumentItemN]", receipts.ToQueryString());
    }
}
