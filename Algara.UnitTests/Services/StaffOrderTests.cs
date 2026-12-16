using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
namespace Algara.UnitTests.Services;
public sealed class StaffOrderTests
{
    private static StaffOrderForm Form() => new() { PartnerN=1,ContactName="Test Customer",Phone="0888000000",Reason="Phone agreement",Lines=[new(1,null,1)] };

    [Fact]
    public void GuestInquiryAllowsAnotherPartnerButRequiresExplicitAccountAndANewPreview()
    {
        var draft = Form();
        draft.InquiryN = 9;
        draft.InquiryOfferN = 13;
        draft.PartnerSearch = "Нов обект";
        draft.Email = "original@example.test";
        draft.CustomerUserN = 12;
        draft.PreviewToken = "old";
        draft.CustomerAgreed = true;
        draft.ChangePartner(81);
        draft.DefaultSingleCustomer([42]);
        Assert.Equal(81, draft.PartnerN);
        Assert.Null(draft.PartnerSearch);
        Assert.Null(draft.CustomerUserN);
        Assert.Null(draft.PreviewToken);
        Assert.False(draft.CustomerAgreed);
        Assert.Equal("Test Customer", draft.ContactName);
        Assert.Equal("0888000000", draft.Phone);
        Assert.Equal("original@example.test", draft.Email);
        Assert.Equal(13, draft.InquiryOfferN);
    }

    [Fact]
    public void PhoneOrderOnlyDefaultsAnUnambiguousAccountAndClearsItOnPartnerChange()
    {
        var draft = Form();
        draft.DefaultSingleCustomer([]);
        Assert.Null(draft.CustomerUserN);
        draft.DefaultSingleCustomer([12]);
        Assert.Equal(12, draft.CustomerUserN);
        draft.ChangePartner(73);
        draft.DefaultSingleCustomer([42, 43]);
        Assert.Null(draft.CustomerUserN);
    }

    [Fact]
    public void RegisteredInquiryRetailChoiceKeepsTheOriginalCustomer()
    {
        const int userN = 12;
        var customer = new InquiryOrderCustomer(userN, "Клиент", [new(71, "Продажби на дребно")]);
        Assert.Equal(71, customer.DefaultPartnerN);
        Assert.Null(customer.Validate(userN, 71));
        Assert.NotNull(customer.Validate(27, 71));
        Assert.NotNull(customer.Validate(userN, 72));
    }

    [Fact]
    public void InquiryWithMultipleSitesRequiresAnExplicitCurrentMembership()
    {
        var one = new InquiryOrderCustomer(18, "Клиент", [new(7, "София", [1])]);
        Assert.Equal(7, one.DefaultPartnerN);
        var multiple = one with { Partners = [..one.Partners, new(8, "Пловдив", [2])] };
        Assert.Equal(0, multiple.DefaultPartnerN);
        Assert.Equal(InquiryOrderCustomer.ChooseSite, multiple.Validate(18, 0));
        Assert.Equal(InquiryOrderCustomer.ChooseSite, multiple.Validate(18, 12));
        Assert.Null(multiple.Validate(18, 8));
        Assert.NotNull(one.Validate(18, 8));
        Assert.NotNull(multiple.Validate(null, 8));
    }

    [Fact]
    public void MissingRetailConfigurationExplainsWhatToSetUpAndBlocksAnySubmittedPartner()
    {
        var unavailable = new InquiryOrderCustomer(12, "Клиент", [], InquiryOrderCustomer.ConfigureRetail);
        Assert.Equal(0, unavailable.DefaultPartnerN);
        Assert.Contains("Настройки", unavailable.Validate(12, 32));
    }

    [Fact]
    public void OrderListCountsGoodsByQuantityAndReportsOnlyAdditionalProductLines()
    {
        var row = new AdminOrderRowViewModel
        {
            Order = new()
            {
                OrderItems = [
                    new() { ProductN = 3, Quantity = 2 },
                    new() { ProductN = 3, Quantity = 1, IndividualManufacture = true },
                    new() { ProductN = 4, Quantity = 3 },
                    new() { ProductN = 5, IsService = true, Quantity = 1, ServiceRole = ServiceProductRoles.Assembly },
                    new() { ProductN = 6, IsService = true, Quantity = 1, ServiceRole = ServiceProductRoles.Delivery }
                ]
            },
            Preview = [("Лина", null), ("Лина", null)]
        };
        Assert.Equal(6, row.ItemCount);
        Assert.Equal(1, row.MoreItems);
    }

    [Fact]
    public void DraftCommandsPreserveInvalidPricesAndQuantitiesAcrossRowRemoval()
    {
        var form = Form();
        form.Services.Add(new("Монтаж", 0));
        var state = new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary();
        state.SetModelValue("Services[1].Amount", new Microsoft.AspNetCore.Mvc.ModelBinding.ValueProviderResult("invalid"));
        state.AddModelError("Services[1].Amount", "Invalid price.");
        state.SetModelValue("Lines[1].Quantity", new Microsoft.AspNetCore.Mvc.ModelBinding.ValueProviderResult("bad quantity"));
        state.AddModelError("Lines[1].Quantity", "Invalid quantity.");
        state.AddModelError("ContactName", "Required");
        form.RefreshDraftState(state, 0, 0);
        Assert.False(state.IsValid);
        Assert.Equal("invalid", state["Services[0].Amount"]?.AttemptedValue);
        Assert.Equal("bad quantity", state["Lines[0].Quantity"]?.AttemptedValue);
        Assert.False(state.ContainsKey("ContactName"));
        form.RefreshDraftState(state);
        Assert.Equal("invalid", state["Services[0].Amount"]?.AttemptedValue);
    }

    [Fact]
    public void SpecificationIsBoundToPreviewAndCannotReplaceAnAcceptedOfferOrStorefrontCart()
    {
        var form = Form();
        form.Specifications.Add(new() { IndividualManufacture = true });
        Assert.False(StaffOrderService.Valid(form));
        form.Specifications[0].Comment = "Ширина 90 см";
        Assert.True(StaffOrderService.Valid(form));
        string Fingerprint() => StaffOrderService.Fingerprint(form, new(), new DeliveryQuote(10, 0, DateTimeOffset.UtcNow), "partner", null);
        var initial = Fingerprint();
        form.Specifications[0].Comment = "Ширина 120 см";
        Assert.NotEqual(initial, Fingerprint());
        form.Specifications[0].Comment = "Ширина 90 см";
        form.Specifications[0].IndividualManufacture = false;
        Assert.NotEqual(initial, Fingerprint());
        form.Storefront = true;
        Assert.False(StaffOrderService.Valid(form));
        form.Storefront = false;
        form.InquiryN = 9;
        Assert.False(StaffOrderService.Valid(form));
    }

    [Fact]
    public void CustomBuildIsIndependentOfWarehouseStockAndCannotUseCatalogueParcels()
    {
        var product = new Product { N = 1, Price = 100, IsActive = true, StockQuantity = 3, AllowsCourier = true };
        var entry = new CartEntry(1, null, 2);
        var standard = StaffOrderService.EvaluateStaffLine(entry, product, DateTime.Today, 2, false);
        Assert.Equal(CartLineIssue.InsufficientStock, standard.Issue);
        var custom = StaffOrderService.EvaluateStaffLine(entry, product, DateTime.Today, 2, true);
        Assert.True(custom.IndividualManufacture);
        Assert.Equal(CartLineIssue.None, custom.Issue);
        Assert.Equal(100m, custom.UnitPrice);
        var cart = new CartSnapshot { Lines = [custom] };
        Assert.False(DeliveryQuoteService.AllowsCourier(cart));
        Assert.True(DeliveryQuoteService.AllowsOwnTransport(cart));
        Assert.Equal(3, product.StockQuantity);
    }

    [Fact]
    public void ManufactureNeverMakesAnInvalidProductPriceQuantityOrVariantSellable()
    {
        var product = new Product { N = 1, Price = 100 };
        CartLineIssue Evaluate(int? variant = null, int quantity = 1) =>
            StaffOrderService.EvaluateStaffLine(new(1, variant, quantity), product, DateTime.Today, 0, true).Issue;
        Assert.Equal(CartLineIssue.InvalidQuantity, Evaluate(quantity: 100));
        Assert.Equal(CartLineIssue.InvalidVariant, Evaluate(123));
        product.IsStaffOnly = true;
        Assert.Equal(CartLineIssue.InactiveProduct, Evaluate());
        product.IsStaffOnly = false;
        product.Price = 0;
        Assert.Equal(CartLineIssue.InvalidPrice, Evaluate());
        product.IsActive = false;
        Assert.Equal(CartLineIssue.InactiveProduct, Evaluate());
    }

    [Fact]
    public void CopyPreservesDistinctSpecificationsAndStillRejectsDuplicateStandardRows()
    {
        var order = new Order { N = 5, OrderItems = [
            new() { ProductN = 1, Quantity = 1, IndividualManufacture = true, ExecutionComment = "90 см", ReadyQuantity = 1 },
            new() { ProductN = 1, Quantity = 2, IndividualManufacture = true, ExecutionComment = "120 см" },
            new() { ProductN = 1, Quantity = 1 }
        ] };
        var form = StaffOrderService.CopyForm(order, "new");
        Assert.Equal(3, form.Lines.Count);
        Assert.Equal("90 см", form.Specifications[0].Comment);
        Assert.Equal("120 см", form.Specifications[1].Comment);
        Assert.True(StaffOrderService.ValidLines(form));
        form.Specifications[0].IndividualManufacture = false;
        Assert.False(StaffOrderService.ValidLines(form));
    }

    [Fact]
    public void StockLookupDoesNotSubstituteTheParentOrADifferentVariant()
    {
        var product = new Product { N = 4, StockQuantity = 88, OptionKind = ProductOptionKind.Color,
            Variants = [new() { N = 10, StockQuantity = 1 }, new() { N = 11, StockQuantity = null }] };
        var stock = new OrderStock();
        Assert.Equal(1, stock.Available(product, 10));
        Assert.Null(stock.Available(product, 11));
        Assert.Null(stock.Available(product, 12));
        Assert.Null(stock.Available(product, null));
    }

    [Fact]
    public void CopyUsesOrderContactsExactVariantsAndDestinationButRequiresFreshAgreement()
    {
        var order=new Order {N=12,PartnerN=3,UserN=4,ContactName="Recipient",ContactPhone="0888000000",ContactEmail="buyer@example.test",
            CreationChannel="InStore",Comment="Call first",InvoiceDetails="Invoice data",Status=OrderStatus.Shipped,WaybillNumber="OLD",
            TotalAmount=999,DeliveryAmount=50,SubmissionId=Guid.NewGuid(),CreatedByStaffId="old-staff",TermsAcceptedAtUtc=DateTime.UtcNow,
            DeliverySnapshot="""{"Method":2,"City":"Plovdiv","PostalCode":"4000","Address":null,"AddressDetails":"Ask for recipient","Office":{"Code":"123","Name":"Old office","Address":"Old address"},"IsTest":true}""",
            OrderItems=[new(){N=1,ProductN=10,VariantN=20,Quantity=2,UnitPrice=100,ReservedQuantity=2,DeductedQuantity=2}]
        };
        var form=StaffOrderService.CopyForm(order,"fresh-token");
        Assert.Equal(12,form.CopiedFromOrderN);Assert.Equal(3,form.PartnerN);Assert.Equal(4,form.CustomerUserN);
        Assert.Equal("Recipient",form.ContactName);Assert.Equal(order.ContactPhone,form.Phone);Assert.Equal(order.ContactEmail,form.Email);
        Assert.Equal("InStore",form.Channel);Assert.Equal(order.Comment,form.Comment);Assert.Equal(order.InvoiceDetails,form.InvoiceDetails);
        Assert.Equal(new CartEntry(10,20,2),Assert.Single(form.Lines));
        Assert.Equal(DeliveryMethod.EcontOffice,form.Destination.Method);Assert.Equal("Plovdiv",form.Destination.City);Assert.Equal("123",form.Destination.OfficeCode);
        Assert.Equal("Ask for recipient",form.Destination.AddressDetails);Assert.Empty(form.Destination.Offices);
        Assert.Equal("fresh-token",form.SubmissionToken);Assert.Null(form.PreviewToken);Assert.Null(form.Quote);Assert.False(form.CustomerAgreed);Assert.False(form.Storefront);
        Assert.Equal(OrderStatus.Shipped,order.Status);Assert.Equal("OLD",order.WaybillNumber);Assert.Equal(2,Assert.Single(order.OrderItems).DeductedQuantity);
    }
    [Fact]
    public void CopyPreservesAddressAndMergesRepeatedExactVariants()
    {
        var order=new Order {N=3,DeliverySnapshot="""{"Method":3,"City":"Plovdiv","Address":"Street 1","PostalCode":"4000"}""",
            OrderItems=[new(){ProductN=1,VariantN=2,Quantity=1},new(){ProductN=1,VariantN=2,Quantity=2},new(){ProductN=1,VariantN=3,Quantity=1}]};
        var form=StaffOrderService.CopyForm(order,"new");
        Assert.Equal(0,form.PartnerN);Assert.Null(form.CustomerUserN);Assert.Equal("Phone",form.Channel);
        Assert.Equal("Street 1",form.Destination.Address);Assert.Equal("4000",form.Destination.PostalCode);
        Assert.Equal(2,form.Lines.Count);Assert.Equal(new CartEntry(1,2,3),form.Lines[0]);Assert.Equal(new CartEntry(1,3,1),form.Lines[1]);
    }
    [Theory]
    [InlineData(null,true)] [InlineData("",true)] [InlineData("buyer@example.test",true)] [InlineData("bad",false)]
    public void EmailIsOptionalButMustBeValidWhenProvided(string? email,bool valid)
    { var form=Form();form.Email=email;Assert.Equal(valid,StaffOrderService.Valid(form)); }
    [Theory]
    [InlineData("Phone",true)] [InlineData("InStore",true)] [InlineData("Web",false)] [InlineData("",false)]
    public void ChannelMustRepresentActualStaffSale(string channel,bool valid)
    { var form=Form();form.Channel=channel;Assert.Equal(valid,StaffOrderService.Valid(form)); }
    [Fact]
    public void DuplicateLinesAndLimitsCannotBypassInventoryRules()
    {
        var form=Form();form.Lines.Add(new(1,null,1));Assert.False(StaffOrderService.Valid(form));
        form.Lines=[new(1,null,100)];Assert.False(StaffOrderService.Valid(form));
        form.Lines=[new(1,null,0)];Assert.False(StaffOrderService.Valid(form));
        form.Lines=Enumerable.Range(1,31).Select(n=>new CartEntry(n,null,1)).ToList();Assert.False(StaffOrderService.Valid(form));
    }
    [Fact]
    public void RequiredCustomerAndAgreementDetailsCannotBeWhitespace()
    {
        var form=Form();form.ContactName=" ";Assert.False(StaffOrderService.Valid(form));
        form=Form();form.Reason=" ";Assert.False(StaffOrderService.Valid(form));
        form=Form();form.Phone=" ";Assert.False(StaffOrderService.Valid(form));
        form=Form();form.PartnerN=0;Assert.False(StaffOrderService.Valid(form));
        form=Form();form.Destination.Method=(DeliveryMethod)99;Assert.False(StaffOrderService.Valid(form));
    }
    [Theory]
    [InlineData(StaffRoles.Moderator)] [InlineData(StaffRoles.OrderManager)] [InlineData(StaffRoles.CatalogEditor)]
    public void CreateRequiresExplicitGrant(string role) => Assert.DoesNotContain(PermissionCatalog.Orders.Create,PermissionCatalog.DefaultGrants(role));
    [Fact]
    public void SubmissionIsSeparatedFromCheckoutAndOtherSessions()
    {
        var actor=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"staff"),new Claim("SessionId","one"),new Claim("SecurityStamp","stamp")],"test"));
        var tokens=new CheckoutTokens(new EphemeralDataProtectionProvider(),TimeProvider.System);
        var token=tokens.Issue(StaffOrderService.Owner(actor));
        Assert.NotNull(tokens.Read(token,StaffOrderService.Owner(actor)));
        Assert.Null(tokens.Read(token,CheckoutService.Owner(actor)));
        ((ClaimsIdentity)actor.Identity!).RemoveClaim(actor.FindFirst("SessionId")!);
        ((ClaimsIdentity)actor.Identity!).AddClaim(new Claim("SessionId","two"));
        Assert.Null(tokens.Read(token,StaffOrderService.Owner(actor)));
    }
    [Fact]
    public void PreviewBindsCustomerContactAgreementLocationAndPrice()
    {
        var form=Form();
        var cart=new CartSnapshot { Lines=[new CartLine { Entry=new(1,null,1),Product=new Product { N=1,Name="Chair",Price=10 },UnitPrice=10 }] };
        var quote=new DeliveryQuote(10,0,DateTimeOffset.UtcNow);
        string Fingerprint()=>StaffOrderService.Fingerprint(form,cart,quote,"partner-v1","link-v1");
        var original=Fingerprint();
        form.Storefront=true;Assert.NotEqual(original,Fingerprint());form.Storefront=false;
        form.CopiedFromOrderN=12;Assert.NotEqual(original,Fingerprint());form.CopiedFromOrderN=null;
        form.CustomerUserN=3;Assert.NotEqual(original,Fingerprint());form.CustomerUserN=null;
        form.Email="new@example.test";Assert.NotEqual(original,Fingerprint());form.Email=null;
        form.Reason="Different agreement";Assert.NotEqual(original,Fingerprint());form.Reason="Phone agreement";
        form.Destination.AddressDetails="Second floor";Assert.NotEqual(original,Fingerprint());form.Destination.AddressDetails=null;
        Assert.NotEqual(original,StaffOrderService.Fingerprint(form,cart,quote,"partner-v2","link-v1"));
        Assert.NotEqual(original,StaffOrderService.Fingerprint(form,cart,quote,"partner-v1","link-v2"));
        Assert.NotEqual(original,StaffOrderService.Fingerprint(form,cart,quote with { DeliveryAmount=5 },"partner-v1","link-v1"));
        Assert.Equal(original,Fingerprint());
    }
}
