using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class ProformaOrderTests
{
    private static readonly DateOnly Day = new(2026, 12, 26);

    private static Proforma Issue(params StandaloneLine[] lines)
    {
        if (lines.Length == 0) lines =
        [
            new() { ProductN = 9, VariantN = 22, UnitPrice = 190m, Quantity = 2, Discount = 10m },
            new() { ProductN = 10, UnitPrice = 78m, Quantity = 1 }
        ];
        var (totals, error) = StandaloneInvoiceRules.Calculate(lines,
        [
            new(9, 22, "Маса · Дъб", "T22", 190m, 0, false),
            new(10, null, "Монтаж", "M", 78m, 0, true)
        ]);
        Assert.Null(error);
        Assert.NotNull(totals);
        var draft = new ProformaPreview
        {
            CompanyN = 4, Issuer = new("Издател", "EIK", "111222333", null, "Варна", "Адрес 1"),
            BillingPartnerN = 11, RecipientN = 12, Recipient = new("Клиент", "EIK", "123456789", null, "София", "Адрес 2"),
            RecipientSnapshot = "{}", InvoiceDate = Day, DueOn = Day.AddDays(14), Kind = "Full",
            MethodN = 2, PaymentMethod = "В брой", LastNumber = 25, Totals = totals, OrderTotal = totals.Total
        };
        var invoice = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000026", "issuer", "Ива", DateTime.UnixEpoch);
        var source = Assert.IsType<Proforma>(invoice.Proforma);
        source.Invoice = invoice;
        source.InvoiceN = invoice.N = 17;
        for (var i = 0; i < invoice.Items.Count; i++) invoice.Items[i].N = 11 + i;
        return source;
    }

    private static Dictionary<int, Product> Catalog() => new()
    {
        [9] = new Product
        {
            N = 9, Name = "Маса", Price = 250m, OptionKind = ProductOptionKind.Color,
            Variants = [new ProductVariant { N = 22, ProductN = 9, Color = new() { Name = "Дъб" } }]
        },
        [10] = new Product { N = 10, Name = "Монтаж", Price = 105m, IsService = true }
    };

    private static Dictionary<string, Product> Services() => new()
    {
        [ServiceProductRoles.Assembly] = Catalog()[10],
        [ServiceProductRoles.Additional] = new Product { N = 33, Name = "Друга услуга", IsService = true }
    };

    [Fact]
    public void MixedOrderUsesTheAcceptedGrossPricesAndReservesOnlyAvailableGoods()
    {
        var source = Issue();
        Assert.Null(ProformaOrderRules.BlockReason(source, Day));
        var (items, error) = ProformaOrderRules.PrepareItems(source.Invoice.Items, Catalog(), Services(),
            new Dictionary<(int, int?), int> { [(9, 22)] = 1 });
        Assert.Null(error);
        Assert.NotNull(items);
        Assert.Equal(420m, items.Sum(i => i.Quantity * i.UnitPrice));
        Assert.Equal(2, items.Count);
        var table = items[0];
        Assert.Equal("Маса", table.ProductName);
        Assert.Equal("Дъб", table.VariantName);
        Assert.Equal("T22", table.Sku);
        Assert.Equal((9, 22, 2), (table.ProductN, table.VariantN!.Value, table.Quantity));
        Assert.Equal(190m, table.CatalogUnitPrice);
        Assert.Equal(171m, table.UnitPrice);
        Assert.Equal(1, table.ReservedQuantity);
        Assert.True(table.RequiresManufacturing);
        Assert.Equal(0, table.DeductedQuantity);
        Assert.Equal(ServiceProductRoles.Assembly, items[1].ServiceRole);
        Assert.Equal(78m, items[1].UnitPrice);
        Assert.Equal("issuer", source.Invoice.ActorId);
        Assert.Null(source.Invoice.UpdateById);
        Assert.Null(source.ConvertedOrderN);
        Assert.Equal(10m, source.Invoice.Items.First().Discount);
    }

    [Fact]
    public void ServiceOnlyOrderKeepsQuantitiesInTheDescriptionAndDoesNotRequireStock()
    {
        var source = Issue(new StandaloneLine { Name = "Оглед", Quantity = 3, UnitPrice = 19.95m, Discount = 10m });
        Assert.Null(ProformaOrderRules.BlockReason(source, Day.AddDays(14)));
        var (items, error) = ProformaOrderRules.PrepareItems(source.Invoice.Items, new Dictionary<int, Product>(),
            Services(), new Dictionary<(int, int?), int>());
        Assert.Null(error);
        Assert.NotNull(items);
        var service = Assert.Single(items);
        Assert.True(service.IsService);
        Assert.Equal(33, service.ProductN);
        Assert.Equal(ServiceProductRoles.Additional, service.ServiceRole);
        Assert.Equal("Оглед (3 бр.)", service.ProductName);
        Assert.Equal(1, service.Quantity);
        Assert.Equal(53.88m, service.UnitPrice);
        Assert.Equal(service.UnitPrice, source.OrderTotal);
        Assert.Equal(0, service.ReservedQuantity);
        Assert.False(service.RequiresManufacturing);
        var order = new Order { OrderItems = items };
        Assert.False(PaymentRules.RequiresDeposit(order));
        Assert.False(OrderLifecycleService.WaitingForManufacture(order));
        Assert.True(OrderLifecycleService.Allows(order.Status, OrderStatus.Confirmed));
        Assert.False(StaffOrderService.ValidLines(new StaffOrderForm()));
    }

    [Fact]
    public void RepeatedVariantsKeepTheirPricesAndNeverOverReserve()
    {
        var source = Issue(
            new StandaloneLine { ProductN = 9, VariantN = 22, Quantity = 2, UnitPrice = 150m },
            new StandaloneLine { ProductN = 9, VariantN = 22, Quantity = 2, UnitPrice = 140m });
        var free = new Dictionary<(int, int?), int> { [(9, 22)] = 3 };
        var (items, error) = ProformaOrderRules.PrepareItems(source.Invoice.Items.AsEnumerable().Reverse(), Catalog(), Services(), free);
        Assert.Null(error);
        Assert.NotNull(items);
        Assert.Equal([2, 1], items.Select(i => i.ReservedQuantity));
        Assert.Equal([150m, 140m], items.Select(i => i.UnitPrice));
        Assert.Equal(3, free[(9, 22)]);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("future")]
    [InlineData("no-expiry")]
    [InlineData("converted")]
    [InlineData("linked")]
    [InlineData("deposit")]
    [InlineData("payment")]
    [InlineData("total")]
    public void OnlyCurrentUnlinkedFullProformasCanBecomeOrders(string reason)
    {
        var source = Issue();
        switch (reason)
        {
            case "expired": source.Invoice.DueOn = Day.AddDays(-1); break;
            case "future": source.Invoice.InvoiceDate = Day.AddDays(1); break;
            case "no-expiry": source.Invoice.DueOn = null; break;
            case "converted": source.ConvertedOrderN = 5; break;
            case "linked": source.OrderN = 4; break;
            case "deposit": source.Kind = "Deposit"; break;
            case "payment": source.PaidAtIssue = 0.01m; break;
            case "total": source.OrderTotal -= 0.01m; break;
        }
        Assert.NotNull(ProformaOrderRules.BlockReason(source, Day));
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("variant")]
    [InlineData("service")]
    [InlineData("price")]
    [InlineData("total")]
    [InlineData("product")]
    public void InvalidRowsRejectTheEntireDraft(string field)
    {
        var source = Issue();
        var catalog = Catalog();
        var line = source.Invoice.Items.First();
        switch (field)
        {
            case "inactive": catalog[9].IsActive = false; break;
            case "variant": catalog[9].Variants.Single().IsActive = false; break;
            case "service": catalog[10].IsService = false; break;
            case "price": line.GrossUnitPrice = null; break;
            case "total": line.TotalAmount += 0.01m; break;
            case "product": line.ProductN = null; break;
        }
        var (items, error) = ProformaOrderRules.PrepareItems(source.Invoice.Items, catalog, Services(), new Dictionary<(int, int?), int>());
        Assert.Null(items);
        Assert.NotNull(error);
    }

    [Fact]
    public void OneHundredRowsCanUseTheDocumentQuantityLimitIndependentlyOfTheStorefrontCart()
    {
        var lines = Enumerable.Range(1, 100).Select(i => new StandaloneLine
        {
            ProductN = 9, VariantN = 22, Quantity = 9999, UnitPrice = i
        }).ToArray();
        var source = Issue(lines);
        Assert.Null(ProformaOrderRules.BlockReason(source, Day));
        var (items, error) = ProformaOrderRules.PrepareItems(source.Invoice.Items, Catalog(), Services(),
            new Dictionary<(int, int?), int> { [(9, 22)] = 999899 });
        Assert.Null(error);
        Assert.NotNull(items);
        Assert.Equal(100, items.Count);
        Assert.Equal(999900, items.Sum(i => i.Quantity));
        Assert.Equal(999899, items.Sum(i => i.ReservedQuantity));
        Assert.Equal(9998, Assert.Single(items, i => i.RequiresManufacturing).ReservedQuantity);
        Assert.Equal(50494950m, items.Sum(i => i.UnitPrice * i.Quantity));
        Assert.Equal(source.OrderTotal, items.Sum(i => i.UnitPrice * i.Quantity));
    }

    [Fact]
    public void TheFreeTextServiceUsesAnActiveRegisteredProductOrRejectsTheWholeOrder()
    {
        var source = Issue(new StandaloneLine { Name = "Монтаж", Quantity = 9999, UnitPrice = 80m });
        var services = Services();
        services[ServiceProductRoles.Additional].IsActive = false;
        var (items, error) = ProformaOrderRules.PrepareItems(source.Invoice.Items, Catalog(), services,
            new Dictionary<(int, int?), int>());
        Assert.Null(items);
        Assert.NotNull(error);
        services[ServiceProductRoles.Additional].IsActive = true;
        var (accepted, problem) = ProformaOrderRules.PrepareItems(source.Invoice.Items, Catalog(), services,
            new Dictionary<(int, int?), int>());
        Assert.Null(problem);
        Assert.NotNull(accepted);
        Assert.Equal(799920m, Assert.Single(accepted).UnitPrice);
    }

    [Fact]
    public void EditingLimitsAreVisibleBeforeAcceptanceWithoutChangingTheAgreedLines()
    {
        var lines = Issue().Invoice.Items;
        Assert.Null(ProformaOrderRules.EditingNotice(lines));
        lines[0].Quantity = 100;
        Assert.Contains("99", ProformaOrderRules.EditingNotice(lines));
        Assert.Equal(100, lines[0].Quantity);
        lines[0].Quantity = 1;
        lines[1].Name = new string('у', 101);
        Assert.Contains("100", ProformaOrderRules.EditingNotice(lines));
        Assert.Contains("само за услуги", ProformaOrderRules.EditingNotice([lines[1]]));
        Assert.Contains("30", ProformaOrderRules.EditingNotice(Enumerable.Repeat(lines[0], 31).ToList()));
    }

    [Fact]
    public void PreviewIsBoundToTheSpecificProformaPartnerVersionAndPrices()
    {
        var source = Issue();
        var partner = new Partner { N = 12, SiteName = "Обект", CompanyPartnerN = 11,
            Company = new() { N = 11, CompanyPartnerN = 11, SiteName = "Клиент" } };
        string SignedData() => ProformaOrderRules.Fingerprint(source, partner);
        var initial = SignedData();
        partner.RowVersion = [1];
        Assert.NotEqual(initial, SignedData());
        partner.RowVersion = [];
        Assert.Equal(initial, SignedData());
        source.InvoiceN++;
        Assert.NotEqual(initial, SignedData());
        source.InvoiceN--;
        source.Invoice.Items.First().GrossUnitPrice = 191m;
        Assert.NotEqual(initial, SignedData());
    }
}
