using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class OrderEditingTests
{
    [Theory]
    [InlineData(OrderStatus.Pending, true)]
    [InlineData(OrderStatus.Confirmed, true)]
    [InlineData(OrderStatus.Shipped, false)]
    [InlineData(OrderStatus.Delivered, false)]
    [InlineData(OrderStatus.Cancelled, false)]
    public void EditingStopsAtDispatch(OrderStatus status, bool allowed) => Assert.Equal(allowed, OrderEditingService.CanEdit(new() { Status = status }));

    [Fact]
    public void AdditionalRowsStaySeparateAndDeliveryIsEditedOnce()
    {
        var order = new Order { DeliveryAmount = 20, OrderItems = [
            new() { N = 1, ProductN = 3, ProductName = "Стока", Quantity = 2, UnitPrice = 400 },
            new() { N = 2, ProductN = 17, IsService = true, ServiceRole = ServiceProductRoles.Additional, ProductName = "Качване", Quantity = 1, UnitPrice = 50 },
            new() { N = 3, ProductN = 17, IsService = true, ServiceRole = ServiceProductRoles.Additional, ProductName = "Опаковка", Quantity = 1, UnitPrice = 30 },
            new() { N = 4, ProductN = 18, IsService = true, ServiceRole = ServiceProductRoles.Delivery, ProductName = "Доставка", Quantity = 1, UnitPrice = 20 }
        ] };
        var form = OrderEditingService.FromOrder(order);
        Assert.Equal(3, form.Lines.Count);
        Assert.Equal(new[] { "Качване", "Опаковка" }, form.Lines.Where(l => l.IsService).Select(l => l.Name));
        Assert.Equal("20.00", form.DeliveryAmount);
        Assert.Equal("400.00", form.Lines[0].UnitPrice);
        Assert.False(form.CustomerAgreed);
        Assert.Null(form.PreviewToken);
    }

    [Theory]
    [InlineData("10,25", false, true)]
    [InlineData("10.25", false, true)]
    [InlineData("0", true, true)]
    [InlineData("0", false, false)]
    [InlineData("1.001", true, false)]
    [InlineData("-1", true, false)]
    [InlineData("1e2", false, false)]
    [InlineData("1,000.00", false, false)]
    public void AmountsAreExactCentsAndOnlyServicesCanBeFree(string input, bool service, bool expected) =>
        Assert.Equal(expected, OrderEditingService.TryAmount(input, service, out _));

    [Fact]
    public void AddedUnitsDoNotInheritManufactureReadiness()
    {
        var original = new OrderItem { IndividualManufacture = true, Quantity = 3, ReadyQuantity = 2, ExecutionComment = "Размер 200" };
        Assert.Equal(2, OrderEditingService.RetainedReady(original, 5, "Размер 200"));
        Assert.Equal(1, OrderEditingService.RetainedReady(original, 1, "Размер 200"));
        Assert.Equal(0, OrderEditingService.RetainedReady(original, 3, "Размер 240"));
        Assert.Equal(0, OrderEditingService.RetainedReady(null, 3, "Размер 200"));
    }

    [Theory]
    [InlineData(StaffRoles.Moderator)]
    [InlineData(StaffRoles.OrderManager)]
    [InlineData(StaffRoles.CatalogEditor)]
    public void EditingRequiresItsOwnExplicitGrant(string role) => Assert.DoesNotContain(PermissionCatalog.Orders.Edit, PermissionCatalog.DefaultGrants(role));

    [Fact]
    public void ChangesToTheRecipientKeepOwnershipButInvalidateOldGuestLinks()
    {
        var order = new Order { ContactName = "Име", ContactPhone = "0888111222", ContactEmail = "old@example.test",
            GuestTokenHash = "issued", PartnerN = 9, UserN = 17, CreationChannel = "Phone", Status = OrderStatus.Confirmed };
        var details = OrderEditingService.FromOrder(order).Details;
        Assert.True(OrderEditingService.ValidDetails(details));
        details.ContactName = " Нов получател ";
        details.Comment = "Етаж 3";
        details.InvoiceDetails = "Фирма";
        OrderEditingService.ApplyDetails(order, details, null);
        Assert.Equal("issued", order.GuestTokenHash);
        Assert.Equal("Нов получател", order.ContactName);
        Assert.Equal("Етаж 3", order.Comment);
        Assert.Equal("Фирма", order.InvoiceDetails);
        details.Email = "other@example.test";
        OrderEditingService.ApplyDetails(order, details, null);
        Assert.Null(order.GuestTokenHash);
        Assert.Equal("other@example.test", order.ContactEmail, ignoreCase: true);
        Assert.Equal(17, order.UserN);
        Assert.Equal(9, order.PartnerN);
        Assert.Equal("Phone", order.CreationChannel);
        Assert.Equal(OrderStatus.Confirmed, order.Status);
    }

    [Fact]
    public void LegacyMissingContactsArePreservedWithoutAllowingExistingDataToBeErased()
    {
        var old = new Order { ContactName = "Buyer" };
        var details = OrderEditingService.FromOrder(old).Details;
        Assert.True(OrderEditingService.ValidDetails(details, old));
        details.ContactName = null;
        Assert.False(OrderEditingService.ValidDetails(details, old));
        details.ContactName = "Buyer";
        old.ContactPhone = "0888111222";
        Assert.False(OrderEditingService.ValidDetails(details, old));
    }

    [Fact]
    public void InvalidRecipientCannotBeSaved()
    {
        var details = new OrderEditDetails { ContactName = "Test", Phone = "0888111222" };
        Assert.True(OrderEditingService.ValidDetails(details));
        details.Email = "invalid";
        Assert.False(OrderEditingService.ValidDetails(details));
        details.Email = null;
        details.ContactName = "name\nname";
        Assert.False(OrderEditingService.ValidDetails(details));
        details.ContactName = "Test";
        details.Destination.Method = (DeliveryMethod)88;
        Assert.False(OrderEditingService.ValidDetails(details));
    }

    [Fact]
    public void DestinationComparisonsIgnoreHiddenFieldsAndNoticeDeliveryScopeChanges()
    {
        var original = new SplitDestination { Method = DeliveryMethod.EcontOffice, OfficeCode = "42", City = "София" };
        var draft = new SplitDestination { Method = DeliveryMethod.EcontOffice, OfficeCode = "42", City = "София", Address = "old street" };
        Assert.False(OrderEditingService.DestinationChanged(original, draft));
        draft.OfficeCode = "13";
        Assert.True(OrderEditingService.DestinationChanged(original, draft));
        draft.Method = DeliveryMethod.Pickup;
        Assert.True(OrderEditingService.DestinationChanged(original, draft));
        original.Method = DeliveryMethod.Pickup;
        Assert.False(OrderEditingService.DestinationChanged(original, draft));
        original.Method = draft.Method = DeliveryMethod.OwnTransport;
        Assert.True(OrderEditingService.DestinationChanged(original, draft));
        original.Address = draft.Address;
        Assert.False(OrderEditingService.DestinationChanged(original, draft));
        draft.AddressDetails = "Втори вход";
        Assert.True(OrderEditingService.DestinationChanged(original, draft));
    }

    [Fact]
    public void ChangingDeliveryKeepsOriginalTermsAndDropsObsoleteAddressAndOffice()
    {
        const string original = """{"Method":2,"Payment":"OnReceipt","TermsPolicyVersion":"2","City":"Varna","Office":{"Code":"5"}}""";
        var updated = OrderEditingService.UpdateDestination(original, new() { Method = DeliveryMethod.Pickup },
            new DeliveryQuote(10, 0, DateTimeOffset.UtcNow));
        using var snapshot = System.Text.Json.JsonDocument.Parse(updated);
        Assert.Equal("2", snapshot.RootElement.GetProperty("TermsPolicyVersion").GetString());
        Assert.Equal("OnReceipt", snapshot.RootElement.GetProperty("Payment").GetString());
        var destination = OrderSplitService.ReadDestination(updated);
        Assert.Equal(DeliveryMethod.Pickup, destination.Method);
        Assert.Null(destination.City);
        Assert.Null(destination.OfficeCode);
    }

    [Fact]
    public void SplitPreservesDistinctDocumentVersionsAndDropsTheOldBalanceRequest()
    {
        var order = new Order
        {
            TermsAcceptedAtUtc = DateTime.UnixEpoch,
            DeliverySnapshot = """
                {"Method":1,"Payment":"BankSplit","PaymentPlan":"v1","MerchantN":15,"BalanceRequested":true,
                 "TermsPolicyVersion":"2.3","PrivacyPolicyVersion":"1.4"}
                """
        };
        var quote = new DeliveryQuote(10, 0, DateTimeOffset.UnixEpoch);
        foreach (var method in new[] { DeliveryMethod.Pickup, DeliveryMethod.OwnTransport })
        {
            var split = OrderSplitService.RevisedDestination(order, new() { Method = method }, quote);
            using var snapshot = System.Text.Json.JsonDocument.Parse(split);
            var root = snapshot.RootElement;
            Assert.Equal("2.3", root.GetProperty("TermsPolicyVersion").GetString());
            Assert.Equal("1.4", root.GetProperty("PrivacyPolicyVersion").GetString());
            Assert.Equal("BankSplit", root.GetProperty("Payment").GetString());
            Assert.Equal(15, root.GetProperty("MerchantN").GetInt32());
            Assert.False(root.TryGetProperty("BalanceRequested", out _));
        }
        Assert.Equal(DateTime.UnixEpoch, order.TermsAcceptedAtUtc);
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("invalid", null, null, null)]
    [InlineData("""{"Method":1,"Payment":"OnReceipt"}""", "staff", null, null)]
    [InlineData("""{"Method":1,"Payment":"OnReceipt","TermsPolicyVersion":"1.0"}""", null, "1.0", null)]
    [InlineData("""{"Method":1,"PrivacyPolicyVersion":"1.2"}""", null, null, "1.2")]
    public void EditingAndSplittingWithoutAPaymentPlanKeepOnlyRecordedVersions(
        string? original, string? staff, string? terms, string? privacy)
    {
        var order = new Order { DeliverySnapshot = original, CreatedByStaffId = staff };
        var destination = new SplitDestination { Method = DeliveryMethod.Pickup };
        var quote = new DeliveryQuote(10, 0, DateTimeOffset.UnixEpoch);
        var edited = OrderEditingService.UpdateDestination(original, destination, quote);
        var split = OrderSplitService.RevisedDestination(order, destination, quote);
        foreach (var json in new[] { edited, split })
        {
            using var snapshot = System.Text.Json.JsonDocument.Parse(json);
            var root = snapshot.RootElement;
            Assert.False(root.TryGetProperty("PaymentPlan", out _));
            Assert.Equal(terms != null, root.TryGetProperty("TermsPolicyVersion", out var recordedTerms));
            Assert.Equal(privacy != null, root.TryGetProperty("PrivacyPolicyVersion", out var recordedPrivacy));
            if (terms != null) Assert.Equal(terms, recordedTerms.GetString());
            if (privacy != null) Assert.Equal(privacy, recordedPrivacy.GetString());
        }
        Assert.Null(order.TermsAcceptedAtUtc);
    }

    [Fact]
    public void HistoryReadsLegacyLineArraysAndNewSnapshotsWithoutLiveOrderData()
    {
        var legacy = OrderEditingService.ReadSnapshot("""[{"Quantity":1,"ProductName":"Old product"}]""");
        Assert.Null(legacy.Details);
        Assert.Equal("Old product", Assert.Single(legacy.Lines).ProductName);
        var order = new Order { ContactName = "Клиент", Comment = "Договорка", DeliverySnapshot = """{"Method":1,"City":"София"}""" };
        var snapshot = OrderEditingService.WriteSnapshot(order, [new OrderItem { Quantity = 2, UnitPrice = 30 }]);
        order.Comment = "Променена договорка";
        var saved = OrderEditingService.ReadSnapshot(snapshot);
        Assert.Equal("Договорка", saved.Details?.Comment);
        Assert.Equal("София", saved.Details?.Destination.City);
        Assert.Equal(2, Assert.Single(saved.Lines).Quantity);
    }
}
