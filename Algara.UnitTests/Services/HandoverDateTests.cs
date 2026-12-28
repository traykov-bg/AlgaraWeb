using System.Reflection;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;

namespace Algara.UnitTests.Services;

public sealed class HandoverDateTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private static readonly DateOnly Day = new(2026, 11, 7);
    private static readonly DateTime Sent = new(2026, 11, 7, 21, 19, 50, DateTimeKind.Utc);
    private static readonly HandoverDateRules.StatusEvent Delivered =
        new(4, "StatusChanged", OrderStatus.Delivered, Sent.AddSeconds(29));
    private static Order Missing() => new()
    {
        N = 1, Status = OrderStatus.Delivered, CreatedAt = Sent.AddHours(-2), TotalAmount = 650m
    };
    private static HandoverReviewQueue.Entry Entry() => new() { OrderN = 1, Status = OrderStatus.Delivered, Shipped = Sent };
    private static HandoverDateRequest Request(string source, DateOnly? date = null) =>
        new(Guid.NewGuid(), 7, 1, "version", source, date, "Проверка по подписан протокол", true);

    [Fact]
    public void EventSuggestsOnlyTheLocalDayAndDoesNotMutateTheOrder()
    {
        var order = Missing();
        var entry = Entry();
        var review = HandoverDateRules.Review(order, entry, 650m, [Delivered], Today)!;
        Assert.Equal(Day, review.Earliest);
        Assert.Equal(Day, review.Proposed);
        Assert.Equal(4L, review.EventN);
        Assert.Equal(29, review.SecondsAfterShipment);
        Assert.Null(review.Ticket);
        Assert.Null(review.Problem);
        Assert.Null(order.DeliveredOn);
        Assert.Null(order.PaymentDueOn);
        Assert.Null(entry.Row().DeliveredOn);
        Assert.Equal(Day, entry.Row().Day);
        Assert.Equal(Day, HandoverDateRules.Resolve(review, Request("Event")));
        Assert.Equal(Day.AddDays(1), HandoverDateRules.Resolve(review, Request("Other", Day.AddDays(1))));
    }

    [Fact]
    public void ElapsedTimeUsesFractionalTimestampsBeforeRounding()
    {
        var entry = new HandoverReviewQueue.Entry { Shipped = Sent.AddMilliseconds(922) };
        var review = HandoverDateRules.Review(Missing(), entry, 650m,
            [Delivered with { OccurredAtUtc = Sent.AddSeconds(29).AddMilliseconds(180) }], Today)!;
        Assert.Equal(28, review.SecondsAfterShipment);
        Assert.Equal(Day, review.Proposed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfirmedDateDoesNotMakeAHistoricalReceiptAnInvoiceSource(bool external)
    {
        var order = Missing();
        order.InvoiceDetails = "Поискана фактура";
        order.DeliveredOn = Day.AddDays(1);
        var receipt = new Document
        {
            N = 5, DocumentTypeN = DocumentType.Receipt, OrderN = order.N,
            Direction = DocumentDirection.Outgoing, HandoverOn = Day, DocumentDate = Today,
            TotalAmount = 650m, PaidAtIssue = 650m, Items = [new DocumentItem { IsCatalogueIssue = true }]
        };
        var eligible = SalesQueries.ReceiptsForInvoice(new[] { receipt }.AsQueryable(),
            new[] { order }.AsQueryable(), Array.Empty<InvoiceReceipt>().AsQueryable(), external);
        Assert.Empty(eligible);
        receipt.Items[0].IsCatalogueIssue = false;
        Assert.Same(receipt, Assert.Single(eligible));
    }

    [Fact]
    public void DayAfterShipmentIsAnIndependentDayInSofia()
    {
        var received = Sent.AddHours(1);
        var review = HandoverDateRules.Review(Missing(), Entry(), 650m, [Delivered with { OccurredAtUtc = received }], Today)!;
        Assert.Equal(Day.AddDays(1), review.Proposed);
        var row = new HandoverReviewQueue.Entry
        {
            Status = OrderStatus.Delivered, Shipped = Sent, Delivered = review.Proposed
        }.Row();
        Assert.Equal(Day, row.Day);
        Assert.Equal(Day.AddDays(1), row.DeliveredOn);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(51, true)]
    [InlineData(52, false)]
    public void OnlyThePermittedIntervalIsAccepted(int offset, bool accepted)
    {
        var actual = Day.AddDays(offset);
        var review = HandoverDateRules.Review(Missing(), Entry(), 650m, [], Today)!;
        Assert.Null(review.Proposed);
        Assert.Null(HandoverDateRules.Resolve(review, Request("Event")));
        Assert.Equal(accepted ? actual : (DateOnly?)null, HandoverDateRules.Resolve(review, Request("Other", actual)));
    }

    [Fact]
    public void RespectCreationAndRecordedStockIssueEvenWithoutAShipment()
    {
        var order = Missing();
        var review = HandoverDateRules.Review(order, new(), 650m, [], Today)!;
        Assert.Equal(Day, review.Earliest);
        var issued = new HandoverReviewQueue.Entry { Handover = Day.AddDays(1), Shipped = Sent };
        var later = HandoverDateRules.Review(order, issued, 650m, [Delivered], Today)!;
        Assert.Null(later.Proposed);
        Assert.Equal(Day.AddDays(1), later.Earliest);
        Assert.Null(HandoverDateRules.Resolve(later, Request("Other", Day)));
        order.CreatedAt = Sent.AddMonths(3);
        Assert.NotNull(HandoverDateRules.Review(order, Entry(), 650m, [Delivered], Today)!.Problem);
    }

    [Fact]
    public void DoNotTrustOldOrConflictingEvents()
    {
        foreach (var last in new[]
        {
            Delivered with { Action = "HandoverCancelled" },
            Delivered with { Status = OrderStatus.Shipped },
            Delivered with { OccurredAtUtc = Sent.AddSeconds(-1) },
            Delivered with { OccurredAtUtc = Sent.AddMonths(3) }
        })
        {
            var review = HandoverDateRules.Review(Missing(), Entry(), 650m, [Delivered, last], Today)!;
            Assert.Null(review.Proposed);
            Assert.Null(review.EventN);
            Assert.Null(review.SecondsAfterShipment);
        }
    }

    [Theory]
    [InlineData(649.99, false)]
    [InlineData(650.01, false)]
    [InlineData(650, true)]
    public void FinancialExceptionsRequireSeparateReview(decimal paid, bool hasDueDate)
    {
        var order = Missing();
        if (hasDueDate) order.PaymentDueOn = Today;
        var review = HandoverDateRules.Review(order, Entry(), paid, [Delivered], Today)!;
        Assert.Equal(HandoverDateRules.FinancialReview, review.Problem);
        Assert.Null(HandoverDateRules.Resolve(review, Request("Event")));
        Assert.Null(HandoverDateRules.Resolve(review, Request("Other", Day)));
    }

    [Fact]
    public void NoOverwriteOfExistingDateOrCompletedReview()
    {
        var order = Missing();
        Assert.Null(HandoverDateRules.Review(order, new() { ReceiptN = 9 }, 650, [Delivered], Today));
        Assert.Null(HandoverDateRules.Review(order, new() { Decision = "Leave" }, 650, [Delivered], Today));
        Assert.NotNull(HandoverDateRules.Review(order, new() { Decision = "Defer" }, 650, [Delivered], Today));
        order.DeliveredOn = Day;
        Assert.Null(HandoverDateRules.Review(order, Entry(), 650, [Delivered], Today));
        order.DeliveredOn = null;
        foreach (var status in Enum.GetValues<OrderStatus>().Where(s => s != OrderStatus.Delivered))
        {
            order.Status = status;
            Assert.Null(HandoverDateRules.Review(order, Entry(), 650, [Delivered], Today));
        }
    }

    [Theory]
    [InlineData("2026-11-07", true)]
    [InlineData("2026-11-31", false)]
    [InlineData("07.11.2026", false)]
    [InlineData("2026-11-07 00:00", false)]
    [InlineData("", false)]
    public void OnlyCalendarDatesInFormFormat(string input, bool valid)
    {
        Assert.Equal(valid, HandoverDateRules.TryParse(input, out var day));
        Assert.Equal(valid ? Day : (DateOnly?)null, day);
    }

    [Fact]
    public void RequireAnUnambiguousChoiceReasonAndConfirmation()
    {
        Assert.False(HandoverDateRules.Valid(null, Day, "OK", true));
        Assert.False(HandoverDateRules.Valid("Other", null, "OK", true));
        Assert.False(HandoverDateRules.Valid("Event", Day, "OK", true));
        Assert.False(HandoverDateRules.Valid("Event", null, "OK", false));
        Assert.False(HandoverDateRules.Valid("Other", Day, " \t ", true));
        Assert.False(HandoverDateRules.Valid("Other", Day, new string('я', 501), true));
        Assert.True(HandoverDateRules.Valid("Other", Day, new string('я', 500), true));
    }

    [Fact]
    public void EventReplayAndRestrictedHistoryAreDistinct()
    {
        var request = Request("Other", Day);
        var saved = new HandoverDateRules.Confirmation(request.SubmissionId, 7, "Автор", request.Source,
            null, null, Day, request.Reason);
        Assert.Equal(saved, HandoverDateRules.Confirmation.Read(JsonSerializer.Serialize(saved)));
        Assert.True(saved.Matches(request));
        Assert.False(saved.Matches(request with { DeliveredOn = Today }));
        Assert.False(saved.Matches(request with { Source = "Event", DeliveredOn = null }));
        Assert.False(saved.Matches(request with { Reason = "Друго" }));
        Assert.False(saved.Matches(request with { CompanyN = 9 }));
        Assert.DoesNotContain(request.Reason, saved.Summary(false));
        Assert.Contains(request.Reason, saved.Summary(true));
        Assert.Null(HandoverDateRules.Confirmation.Read("bad"));
    }

    [Fact]
    public void SeparateAuthenticatedPostRequiresBothOperationalGrants()
    {
        var method = typeof(AdminSalesController).GetMethod(nameof(AdminSalesController.ConfirmHandoverDate))!;
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.Equal("handover-reviews/date", method.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.Equal(new[] { PermissionCatalog.Orders.View, PermissionCatalog.Sales.Handover, PermissionCatalog.Orders.ChangeStatus },
            method.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
        Assert.Equal(OrderDocumentMode.OrdersOnly, AdminSalesController.RequiredMode(method.Name));
    }
}
