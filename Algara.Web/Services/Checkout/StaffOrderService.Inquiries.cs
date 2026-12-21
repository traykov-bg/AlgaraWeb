using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Services.Cart;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;
namespace Algara.Web.Services.Checkout;

public sealed partial class StaffOrderService
{
    public async Task<CartSnapshot> ReadCartAsync(StaffOrderForm form)
    {
        if (!form.InquiryN.HasValue)
        {
            if (form.Storefront || form.Specifications.Count == 0) return await ReadCartAsync(form.Lines);
            if (form.Specifications.Count != form.Lines.Count || form.Lines.Count > CartService.MaxLines) return new();
            var repository = new ProductRepository(db);
            var reservations = new StockReservationReader(db, clock);
            var staffLines = new List<CartLine>();
            var now = clock.GetLocalNow().DateTime;
            for (var i = 0; i < form.Lines.Count; i++)
            {
                var entry = form.Lines[i];
                var product = await repository.GetByNAsync(entry.ProductN);
                var custom = form.Specifications[i].IndividualManufacture;
                var stock = custom ? default : await reservations.ReadAsync(entry.ProductN, entry.VariantN);
                staffLines.Add(EvaluateStaffLine(entry, product, now, stock.Reserved, custom, stock.WarehouseFree));
            }
            return new() { Lines = staffLines };
        }
        var offer = await db.Set<InquiryOffer>().AsNoTracking().SingleOrDefaultAsync(o => o.N == form.InquiryOfferN && o.InquiryN == form.InquiryN);
        if (offer?.LinesJson == null) return new();
        form.AgreedLines = AgreedOffer.Lines(offer.LinesJson);
        form.AgreedServices = AgreedOffer.Services(offer.ServicesJson);
        form.Lines = form.AgreedLines.Select(l => new CartEntry(l.ProductN,l.VariantN,l.Quantity)).ToList();
        var lines = new List<CartLine>();
        foreach (var agreed in form.AgreedLines)
        {
            var p = await new ProductRepository(db).GetByNAsync(agreed.ProductN);
            var v = p?.GetSelectableVariants().SingleOrDefault(v => v.N == agreed.VariantN);
            var valid = p is { IsActive:true, IsService:false } && (p.OptionKind == ProductOptionKind.None ? agreed.VariantN == null : v != null);
            // Catalog package dimensions do not describe an individual build.

            lines.Add(new() { Entry=new(agreed.ProductN,agreed.VariantN,agreed.Quantity),Product=p,Variant=v,UnitPrice=agreed.UnitPrice,
                IndividualManufacture=agreed.IndividualManufacture,Issue=valid ? CartLineIssue.None : CartLineIssue.InvalidVariant });
        }
        return new() { Lines=lines };
    }

    public static CartLine EvaluateStaffLine(CartEntry entry, Product? product, DateTime now, int reserved, bool custom, int? warehouseFree = null)
    {
        var standard = CartService.Evaluate(entry, product, now, reserved, warehouseFree);
        // A separately specified build consumes no warehouse stock. The exact product,
        // variant, catalogue price and quantity must still be valid for the staff sale.
        if (!custom || standard.Issue is not (CartLineIssue.None or CartLineIssue.UnknownStock or
                CartLineIssue.InquiryRequired or CartLineIssue.InsufficientStock)) return standard;
        return new()
        {
            Entry = entry, Product = standard.Product, Variant = standard.Variant, UnitPrice = standard.UnitPrice,
            OriginalUnitPrice = standard.OriginalUnitPrice, IndividualManufacture = true, Availability = ProductAvailability.MadeToOrder
        };
    }
}
