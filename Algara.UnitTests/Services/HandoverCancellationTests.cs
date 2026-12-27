using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Microsoft.AspNetCore.Mvc;
using System.Reflection;

namespace Algara.UnitTests.Services;

public sealed class HandoverCancellationTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);
    private static (Document Receipt, Order Order) Example()
    {
        var order = new Order
        {
            N = 8, TotalAmount = 120m, Status = OrderStatus.Delivered,
            OrderItems = [new() { N = 10, ProductN = 3, VariantN = 6, Quantity = 2 },
                new() { N = 11, ProductN = 4, Quantity = 1, IsService = true }]
        };
        var receipt = new Document
        {
            N = 7, OrderN = 8, TotalAmount = 120m, PostedOn = Today, DocumentTypeN = DocumentType.Receipt,
            Direction = DocumentDirection.Outgoing,
            Items = [new() { N = 4, ProductN = 3, VariantN = 6, OrderItemN = 10, Quantity = -2, CostPrice = 11.666667m, StockValue = -23.333333m },
                new() { N = 5, ProductN = 4, OrderItemN = 11, Quantity = 1, IsService = true }]
        };
        return (receipt, order);
    }

    [Theory]
    [InlineData("DirectSale", OrderStatus.Delivered)]
    [InlineData("InStore", OrderStatus.Delivered)]
    [InlineData("Online", OrderStatus.Shipped)]
    public void PaidHandoverCanBeUndoneRegardlessOfChannel(string channel, OrderStatus status)
    {
        var (receipt, order) = Example();
        order.Status = status;
        order.CreationChannel = channel;
        receipt.PaidAtIssue = 120m;
        Assert.Null(SalesQueries.HandoverBlockReason(receipt, order, Today));
        receipt.Items[0].CostPrice = receipt.Items[0].StockValue = 0m;
        Assert.Null(SalesQueries.HandoverBlockReason(receipt, order, Today));
    }

    [Theory]
    [InlineData("wrong direction")]
    [InlineData("credit")]
    [InlineData("prior month")]
    [InlineData("cancelled")]
    [InlineData("reopened")]
    [InlineData("credit amount")]
    [InlineData("old replacement")]
    [InlineData("duplicate order line")]
    [InlineData("different variant")]
    [InlineData("missing value")]
    [InlineData("wrong quantity")]
    [InlineData("service stock")]
    public void IneligibleReceiptCannotBeRemoved(string error)
    {
        var (receipt, order) = Example();
        var item = receipt.Items[0];
        switch (error)
        {
            case "wrong direction": receipt.Direction = DocumentDirection.Incoming; break;
            case "credit": receipt.DocumentTypeN = DocumentType.Credit; break;
            case "prior month": receipt.PostedOn = Today.AddMonths(-1); break;
            case "cancelled": receipt.IsCancelled = true; break;
            case "reopened": order.Status = OrderStatus.Confirmed; break;
            case "credit amount": order.CreditedAmount = 1; break;
            case "old replacement": item.OriginalItemN = 2; break;
            case "duplicate order line": item.OrderItemN = 11; break;
            case "different variant": item.VariantN = null; break;
            case "missing value": item.StockValue = null; break;
            case "wrong quantity": item.Quantity = 2; break;
            case "service stock": receipt.Items[1].StockValue = 0m; break;
        }
        Assert.NotNull(SalesQueries.HandoverBlockReason(receipt, order, Today));
    }

    [Fact]
    public void CorrectionNeedsBothPermissionsAndProtectedPost()
    {
        var method = typeof(AdminSalesController).GetMethod(nameof(AdminSalesController.ConfirmCancelHandover))!;
        var permissions = method.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(a => a.Permissions).ToArray();
        Assert.Contains(PermissionCatalog.Payments.Correct, permissions);
        Assert.Contains(PermissionCatalog.Orders.ChangeStatus, permissions);
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }
}
