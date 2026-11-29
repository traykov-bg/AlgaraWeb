using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
namespace Algara.UnitTests.Services;

public sealed class ServiceOrderCreationTests
{
    [Fact]
    public void OldOfferServicesDefaultToGenericRoleWithoutInventingProduct()
    {
        var service=Assert.Single(AgreedOffer.Services("""[{"Name":"Монтаж","Amount":0}]"""));
        Assert.Equal(ServiceProductRoles.Additional,service.ServiceRole);
        Assert.Null(service.ProductN);
        Assert.True(AgreedOffer.ValidServices([service]));
    }

    [Fact]
    public void AcceptedOfferServiceSnapshotSurvivesRoundTrip()
    {
        var service=new AgreedService("Монтаж по проект",0,ServiceProductRoles.Assembly,17);
        Assert.Equal(service,Assert.Single(AgreedOffer.Services(JsonSerializer.Serialize(new[]{service}))));
        Assert.True(AgreedOffer.ValidServices([service]));
        Assert.False(AgreedOffer.ValidServices([service with { ServiceRole=ServiceProductRoles.Delivery }]));
        Assert.False(AgreedOffer.ValidServices([service with { ServiceRole="unrecognized" }]));
    }

    [Fact]
    public void CopyKeepsNamedGenericServicesSeparateAndRequotesDelivery()
    {
        var order=new Order { OrderItems=[
            new() { ProductN=1,Quantity=2 },
            new() { ProductN=17,IsService=true,ServiceRole=ServiceProductRoles.Additional,ProductName="Стълби",Quantity=1,UnitPrice=20 },
            new() { ProductN=17,IsService=true,ServiceRole=ServiceProductRoles.Additional,ProductName="Укрепване",Quantity=1,UnitPrice=30 },
            new() { ProductN=18,IsService=true,ServiceRole=ServiceProductRoles.Assembly,ProductName="Монтаж",Quantity=1,UnitPrice=0 },
            new() { ProductN=19,IsService=true,ServiceRole=ServiceProductRoles.Delivery,ProductName="Доставка",Quantity=1,UnitPrice=40 }] };
        var form=StaffOrderService.CopyForm(order,"fresh");
        Assert.Equal(new CartEntry(1,null,2),Assert.Single(form.Lines));
        Assert.Equal(new[]{"Стълби","Укрепване","Монтаж"},form.Services.Select(s=>s.Name));
        Assert.Equal(new[]{20m,30m,0m},form.Services.Select(s=>s.Amount));
        Assert.All(form.Services,s=>Assert.Null(s.ProductN));
    }

    [Fact]
    public void AgreementFingerprintBindsServiceNameRoleAndProductEvenAtSamePrice()
    {
        var form=new StaffOrderForm { Services=[new("Монтаж",25,ServiceProductRoles.Assembly,17)] };
        var cart=new CartSnapshot();var quote=new DeliveryQuote(0,0,DateTimeOffset.UtcNow){ServicesAmount=25};
        string Fingerprint()=>StaffOrderService.Fingerprint(form,cart,quote,"partner",null);
        var original=Fingerprint();
        form.Services[0]=form.Services[0] with {Name="Друга договорка"};Assert.NotEqual(original,Fingerprint());
        form.Services[0]=new("Монтаж",25,ServiceProductRoles.Additional,17);Assert.NotEqual(original,Fingerprint());
        form.Services[0]=new("Монтаж",25,ServiceProductRoles.Assembly,18);Assert.NotEqual(original,Fingerprint());
    }

    [Fact]
    public void ServiceOrderLineHasNoInventoryOrManufactureAndRetainsZeroPrice()
    {
        var product=new Product { N=17,IsService=true,Name="Монтаж",Sku="S17",Price=50 };
        var row=OrderServiceLines.Create(product,ServiceProductRoles.Assembly,"Договорен монтаж",0);
        Assert.Equal(17,row.ProductN);Assert.Equal("Договорен монтаж",row.ProductName);
        Assert.True(row.IsService);Assert.Equal(ServiceProductRoles.Assembly,row.ServiceRole);
        Assert.Equal(1,row.Quantity);Assert.Equal(0,row.UnitPrice);Assert.Equal(50,row.CatalogUnitPrice);
        Assert.Null(row.VariantN);Assert.Equal(0,row.ReservedQuantity);Assert.Equal(0,row.DeductedQuantity);Assert.Equal(0,row.ReadyQuantity);
        Assert.False(row.RequiresManufacturing);Assert.False(row.IndividualManufacture);
        Assert.Throws<ArgumentException>(()=>OrderServiceLines.Create(new Product(),ServiceProductRoles.Assembly,"Invalid",10));
    }
}
