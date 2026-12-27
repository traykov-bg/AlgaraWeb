using Algara.Data.Data;
using Algara.Data.Models;
using Algara.UnitTests.Controllers;
using Algara.Web.Controllers;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Algara.UnitTests.Controllers.StaffAccessTestContext;

namespace Algara.UnitTests.Services;

public sealed class CustomerDocumentAccessTests : IDisposable
{
    private readonly Partner _sofia = Site(11);
    private readonly Partner _plovdiv = Site(12);
    private readonly PartnerAccountLink _link;
    private readonly Order _order = new() { N = 587, UserN = 2, PartnerN = 12 };
    private readonly Document _receipt;
    private readonly Invoice _invoice;
    private readonly ShopDbContext _shop;
    private readonly CustomerDocumentAccess _access;

    private static Partner Site(int n) =>
        new() { N = n, CompanyPartnerN = 10, SiteName = $"Обект {n}", AllowAccountLinks = true };

    private static PartnerAccountLink Link(Partner p, int user = 1) =>
        new() { UserN = user, PartnerN = p.N, Partner = p, CanViewSiteOrders = true };

    private static Document Receipt(int n, int orderN, Partner buyer, decimal total) => new()
    {
        N = n, Number = n.ToString(), OrderN = orderN, PartnerN = buyer.N, Partner = buyer,
        DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing,
        Store = new Store { Partner = new Partner { CompanyPartnerN = 20 } },
        IssuerSnapshot = """{"SiteName":"Продавач"}""", PartnerSnapshot = """{"SiteName":"Купувач"}""",
        TotalAmount = total, Note = "Private comment", CreatedById = "Private id",
        Items = [new DocumentItem
        {
            N = n, Name = "Стол", UnitPrice = total, Quantity = -1, Specification = "Private",
            StockValue = -100, CostPrice = 100
        }]
    };

    public CustomerDocumentAccessTests()
    {
        _link = Link(_plovdiv);
        var titular = Site(10);
        var retail = new Partner { N = 30 };
        var first = Receipt(108, 584, _sofia, 180);
        _receipt = Receipt(112, _order.N, _plovdiv, 240);
        _invoice = new Invoice
        {
            N = 124, Number = "0000000124", CompanyN = 20, PartnerN = titular.N,
            Direction = DocumentDirection.Outgoing, InvoiceTypeN = InvoiceType.Sale,
            IssuerSnapshot = """{"Name":"Издател"}""", PartnerSnapshot = """{"Name":"Фирма"}""",
            NetAmount = 350, VatAmount = 70, TotalAmount = 420
        };
        foreach (var doc in new[] { first, _receipt })
        {
            _invoice.Receipts.Add(new()
            {
                InvoiceN = 124, OrderN = doc.OrderN!.Value, DocumentN = doc.N,
                Number = doc.Number, Document = doc
            });
            _invoice.Items.Add(new()
            {
                ReceiptDocumentN = doc.N, DocumentItemN = doc.N, ProductN = doc.N,
                Name = "Стол", Specification = "Private", Quantity = 1, TotalAmount = doc.TotalAmount
            });
        }
        _shop = new ShopDbContext(new DbContextOptions<ShopDbContext>())
        {
            Partners = CreateSet<Partner>([titular, _sofia, _plovdiv, retail]),
            PartnerAccountLinks = CreateSet<PartnerAccountLink>([
                Link(titular), Link(_sofia), Link(_sofia, 2), _link, Link(_plovdiv, 2)
            ]),
            RetailPartnerRegisters = CreateSet<RetailPartnerRegister>([new() { PartnerN = retail.N }]),
            Stores = CreateSet<Store>([]),
            Orders = CreateSet<Order>([
                new() { N = 584, UserN = 2, PartnerN = _sofia.N }, _order, new() { N = 591, UserN = 1 }
            ]),
            Documents = CreateSet<Document>([first, _receipt, Receipt(117, 591, retail, 60)]),
            Invoices = CreateSet<Invoice>([_invoice])
        };
        _access = new(_shop, 1, true);
    }

    [Fact]
    public async Task CombinedInvoiceChecksSourcesOutsideTheFilteredPage()
    {
        var links = await _access.LinksAsync([584], default);
        Assert.Equal(108, Assert.Single(links, l => !l.Invoice).N);
        var combined = Assert.Single(links, l => l.Combined);
        Assert.Equal(420m, combined.Total);
        Assert.Equal(_invoice.Number, combined.Number);
        var page = await _access.InvoiceAsync(combined.N, default);
        Assert.True(page!.Combined);
        Assert.Equal(new[] { 108, 112 }, page.Groups.Select(p => p.Receipt.N));
        Assert.All(page.Totals.Lines, line => Assert.Null(line.Item.Specification));
        _link.IsActive = false;
        Assert.Null(await _access.InvoiceAsync(combined.N, default));
        Assert.Null(await _access.ReceiptAsync(112, default));
        Assert.Equal(108, Assert.Single(await _access.LinksAsync([584,587], default)).N);
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("noSharing")]
    [InlineData("inactiveSite")]
    [InlineData("blockedSite")]
    [InlineData("store")]
    [InlineData("otherSite")]
    [InlineData("cancelled")]
    [InlineData("incoming")]
    [InlineData("credit")]
    [InlineData("standalone")]
    public async Task InaccessibleReceiptCannotContributeToAVisibleInvoice(string reason)
    {
        switch (reason)
        {
            case "inactive": _link.IsActive = false; break;
            case "noSharing": _link.CanViewSiteOrders = false; break;
            case "inactiveSite": _plovdiv.IsActive = false; break;
            case "blockedSite": _plovdiv.AllowAccountLinks = false; break;
            case "store": _shop.Stores = CreateSet<Store>([new() { N = _plovdiv.N }]); break;
            case "otherSite": _receipt.Partner = _sofia; _receipt.PartnerN = _sofia.N; break;
            case "cancelled": _receipt.IsCancelled = true; break;
            case "incoming": _receipt.Direction = DocumentDirection.Incoming; break;
            case "credit": _receipt.DocumentTypeN = DocumentType.Credit; break;
            case "standalone": _receipt.StandaloneInvoiceN = 11; break;
        }
        Assert.Null(await _access.InvoiceAsync(124, default));
        Assert.Null(await _access.ReceiptAsync(112, default));
        var links = await _access.LinksAsync([584, 587, 591], default);
        Assert.Equal(new[] { 108, 117 }, links.Select(d => d.N));
        Assert.DoesNotContain(links, l => l.Invoice || l.Total == 420m || l.Number == _invoice.Number);
    }

    [Theory]
    [InlineData("otherBuyer")]
    [InlineData("otherSeller")]
    [InlineData("otherOrder")]
    [InlineData("cancelled")]
    [InlineData("cancelledLink")]
    [InlineData("external")]
    [InlineData("incoming")]
    [InlineData("proforma")]
    [InlineData("noSources")]
    public async Task InvalidOrPrivateInvoiceDoesNotHideTheCustomersOwnReceipts(string reason)
    {
        switch (reason)
        {
            case "otherBuyer": _invoice.PartnerN = 77; break;
            case "otherSeller": _invoice.CompanyN = 21; break;
            case "otherOrder": _invoice.Receipts[0].OrderN = 591; break;
            case "cancelled": _invoice.Status = "Cancelled"; break;
            case "cancelledLink": _invoice.Receipts[0].IsCancelled = true; break;
            case "external": _invoice.Receipts[0].ExternalFile = new(); break;
            case "incoming": _invoice.Direction = DocumentDirection.Incoming; break;
            case "proforma": _invoice.InvoiceTypeN = InvoiceType.Proforma; break;
            case "noSources": _invoice.Receipts.Clear(); break;
        }
        Assert.Null(await _access.InvoiceAsync(124, default));
        Assert.Equal(new[] { 108, 112, 117 }, (await _access.LinksAsync([584,587,591], default)).Select(l => l.N));
    }

    [Fact]
    public async Task OwnCompanyOrderDoesNotReplaceMembershipAfterRevocation()
    {
        _order.UserN = 1;
        _link.CanViewSiteOrders = false;
        Assert.NotNull(await _access.InvoiceAsync(124, default));
        _link.IsActive = false;
        Assert.Contains(CustomerOrderAccess.OrdersForDetails(_shop, 1, true), o => o.N == 587);
        Assert.Null(await _access.InvoiceAsync(124, default));
        Assert.NotNull(await _access.ReceiptAsync(117, default));
    }

    [Fact]
    public async Task PersonalOrderRetainsRetailReceiptButNeverInheritsAnUnrelatedCompany()
    {
        _order.UserN = 1;
        _order.PartnerN = null;
        Assert.Null(await _access.ReceiptAsync(112, default));
        Assert.Null(await _access.InvoiceAsync(124, default));
        Assert.NotNull(await _access.ReceiptAsync(117, default));
        var outsider = new CustomerDocumentAccess(_shop, 3, true);
        Assert.Empty(await outsider.LinksAsync([584,587,591], default));
    }

    [Fact]
    public async Task SharedReceiptContainsNoCostsOrOperationalNotes()
    {
        var page = await _access.ReceiptAsync(112, default);
        var sale = page!.Document;
        Assert.Null(sale.Note);
        Assert.Empty(sale.CreatedById);
        var item = Assert.Single(sale.Items);
        Assert.Null(item.CostPrice);
        Assert.Null(item.StockValue);
        Assert.Null(item.Specification);
        Assert.Equal(240m, item.SaleLineTotal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectLinksAndPrintRequireLiveSessionAndRecheckAccess(bool print)
    {
        using var identity = new StaffAccessTestContext("User");
        var controller = new AccountController(null!, identity, _shop, null!, null!, null!)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = Principal() } }
        };
        var result = Assert.IsType<ViewResult>(await controller.Invoice(124, print));
        Assert.Equal(print, Assert.IsType<ProfileDocumentPage>(result.Model).Print);
        Assert.Equal("no-referrer", controller.Response.Headers["Referrer-Policy"].ToString());
        _link.IsActive = false;
        Assert.IsType<NotFoundResult>(await controller.Invoice(124, print));
        Assert.IsType<NotFoundResult>(await controller.Receipt(112, print));
        Assert.IsType<ViewResult>(await controller.Receipt(117, print));
        identity.PrimaryUser.SecurityStamp = "changed";
        Assert.IsType<NotFoundResult>(await controller.Receipt(117, print));
    }

    [Theory]
    [InlineData(nameof(AccountController.Receipt))]
    [InlineData(nameof(AccountController.Invoice))]
    public void DocumentEndpointsArePrivateAndUncached(string action)
    {
        var method = typeof(AccountController).GetMethod(action)!;
        Assert.True(method.IsDefined(typeof(AuthorizeAttribute), true));
        Assert.True(method.IsDefined(typeof(HttpGetAttribute), true));
        var cache = Assert.Single(method.GetCustomAttributes(typeof(ResponseCacheAttribute), true).Cast<ResponseCacheAttribute>());
        Assert.True(cache.NoStore);
        Assert.Equal(ResponseCacheLocation.None, cache.Location);
    }

    public void Dispose() => _shop.Dispose();
}
