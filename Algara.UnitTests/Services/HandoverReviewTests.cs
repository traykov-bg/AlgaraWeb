using System.Reflection;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class HandoverReviewTests
{
    [Theory]
    [InlineData(null, "Catalogue", "Leave", true)]
    [InlineData("Defer", "Catalogue", "Leave", true)]
    [InlineData("Reopen", "Warehouse", "Leave", true)]
    [InlineData("Reopen", "Services", "Leave", true)]
    [InlineData("Defer", "Reserved", "Leave", false)]
    [InlineData(null, null, "Leave", false)]
    [InlineData(null, null, "Defer", true)]
    [InlineData("Defer", null, "Defer", true)]
    [InlineData("Defer", "Reserved", "Defer", true)]
    [InlineData("Leave", null, "Defer", false)]
    [InlineData("Leave", "Catalogue", "Leave", false)]
    [InlineData("Leave", null, "Reopen", true)]
    [InlineData("Defer", "Catalogue", "Reopen", false)]
    [InlineData("Reopen", "Warehouse", "Reopen", false)]
    [InlineData(null, "Warehouse", "Receipt", false)]
    public void DecisionRequiresCompatibleEvidenceAndState(string? previous, string? evidence, string choice, bool expected)
    {
        LateIssue? kind = evidence == null ? null : Enum.Parse<LateIssue>(evidence);
        Assert.Equal(expected, HandoverReviewQueue.Accepts(previous, kind, choice));
    }

    [Theory]
    [InlineData(null, false, "Open", false)]
    [InlineData("Defer", false, "Defer", false)]
    [InlineData("Reopen", false, "Open", false)]
    [InlineData("Leave", false, "Leave", true)]
    [InlineData("Leave", true, "Receipt", true)]
    [InlineData("Defer", true, "Receipt", true)]
    [InlineData(null, true, "Receipt", true)]
    public void ActiveReceiptTakesPriorityAndOriginalHandoverWins(string? previous, bool issued, string state, bool done)
    {
        var entry = new HandoverReviewQueue.Entry
        {
            OrderN = 16, Status = OrderStatus.Delivered, Decision = previous,
            ReceiptN = issued ? 6 : null, Number = issued ? "6" : null,
            IssuedOn = issued ? new DateOnly(2026, 12, 28) : null,
            Delivered = new(2026, 11, 23), Shipped = new(2026, 11, 21, 22, 30, 0, DateTimeKind.Utc),
            Handover = issued ? new DateOnly(2026, 11, 21) : null
        };
        var row = entry.Row();
        Assert.Equal(16, row.OrderN);
        Assert.Equal(state, row.State);
        Assert.Equal(done, entry.Done);
        Assert.Equal(new DateOnly(2026, 11, issued ? 21 : 22), row.Day);
        Assert.Same(entry, HandoverReviewQueue.Group(new[] { entry }.AsQueryable(), done).Single());
        Assert.Empty(HandoverReviewQueue.Group(new[] { entry }.AsQueryable(), !done));
    }

    [Fact]
    public void NoManufacturedHandoverDateWhenEvidenceIsMissing()
    {
        var entry = new HandoverReviewQueue.Entry { IssuedOn = new(2026, 12, 28) };
        Assert.Null(entry.Row().Day);
    }

    [Fact]
    public void ReopeningChangesTheDataSignedForTheLateReceipt()
    {
        var proof = new LateReceiptPlan(LateIssue.Catalogue, new(2026, 11, 21), null);
        Assert.NotEqual(JsonSerializer.Serialize(proof), JsonSerializer.Serialize(proof with { ReviewN = 2 }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CandidateQueryIsPagedInSqlAndIndependentOfPaymentActivity(bool done)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var sql = HandoverReviewQueue.Group(HandoverReviewQueue.Entries(db, 7), done)
            .OrderByDescending(e => e.OrderN).Skip(12).Take(12).ToQueryString();
        Assert.Contains("HandoverReviews", sql);
        Assert.Contains("Documents", sql);
        Assert.Contains("OFFSET", sql);
        Assert.DoesNotContain("OrderPayments", sql);
        Assert.DoesNotContain("ContactName", sql);
        Assert.DoesNotContain("Reason", sql);
    }

    [Fact]
    public void StaffNeedDocumentAndOrderAccessAndAnAdditionalGrantToDecide()
    {
        var controller = typeof(AdminSalesController);
        Assert.Contains(PermissionCatalog.Sales.View, controller.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
        var read = controller.GetMethod(nameof(AdminSalesController.HandoverReviews))!;
        var post = controller.GetMethod(nameof(AdminSalesController.DecideHandoverReview))!;
        Assert.Equal(PermissionCatalog.Orders.View, Assert.Single(read.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions));
        Assert.Equal(new[] { PermissionCatalog.Orders.View, PermissionCatalog.Sales.Handover },
            post.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
        Assert.NotNull(post.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.Equal(read.GetCustomAttribute<HttpGetAttribute>()!.Template, post.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.Equal(OrderDocumentMode.OrdersOnly, AdminSalesController.RequiredMode(read.Name));
    }
}
