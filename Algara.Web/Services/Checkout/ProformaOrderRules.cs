using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Warehouse;

namespace Algara.Web.Services.Checkout;

public static class ProformaOrderRules
{
    public static string? BlockReason(Proforma source, DateOnly today)
    {
        if (source.OrderN != null || source.Kind != "Full" || source.PaidAtIssue != 0m)
            return "Проформата вече е по поръчка.";
        if (source.ConvertedOrderN != null) return "По тази проформа вече има създадена поръчка.";
        var bill = source.Invoice;
        if (bill.InvoiceDate > today || bill.DueOn is not DateOnly expires || today > expires)
            return "Срокът на проформата не позволява създаване на поръчка. Проверете датите.";
        if (!PaymentRules.Money(bill.TotalAmount) || bill.Items.Count is < 1 or > 100 ||
            bill.TotalAmount != source.OrderTotal || bill.Items.Sum(i => i.TotalAmount) != bill.TotalAmount)
            return "Проверете редовете и общата стойност на проформата.";
        return null;
    }

    private static string ServiceName(InvoiceItem line) =>
        line.Quantity == 1 ? line.Name : $"{line.Name} ({line.Quantity} бр.)";

    // Large proformas and orders containing only services can be accepted in
    // full. The ordinary order editor has narrower limits for later changes.
    public static string? EditingNotice(IReadOnlyCollection<InvoiceItem> lines)
    {
        var goods = lines.Count(i => !i.IsService);
        if (goods == 0) return "Поръчката е само за услуги. За последваща редакция стандартната форма изисква поне една стока.";
        if (goods > 30 || lines.Count - goods > 20)
            return "Всички редове ще се прехвърлят. Стандартната редакция на поръчка допуска до 30 стокови реда и до 20 услуги.";
        if (lines.Any(i => !i.IsService && i.Quantity > Cart.CartService.MaxQuantity))
            return "Запазват се всички бройки. Стандартната редакция на поръчка допуска до 99 броя на стоков ред.";
        if (lines.Any(i => i.IsService && ServiceName(i).Length > 100))
            return "Запазва се пълното име на услугата. При последваща редакция името може да е до 100 знака.";
        return null;
    }

    public static string Fingerprint(Proforma source, Partner partner)
    {
        var bill = source.Invoice;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            source.InvoiceN, source.RecipientN, source.RecipientSnapshot, source.Remarks, source.OrderTotal,
            bill.CompanyN, bill.PartnerN, bill.Number, bill.InvoiceDate, bill.DueOn, bill.PaymentMethod,
            bill.TotalAmount, Partner = OrderPartnerSnapshot.Create(partner),
            Lines = bill.Items.OrderBy(i => i.N).Select(i => new
            {
                i.N, i.ProductN, i.VariantN, i.IsService, i.Sku, i.Name, i.Quantity,
                i.GrossUnitPrice, i.Discount, i.TotalAmount
            })
        })));
    }

    // Only the proforma carries the agreed prices. The catalogue supplies the
    // current identities/variants, and availability limits the pending holds.
    public static (List<OrderItem>? Items, string? Error) PrepareItems(IEnumerable<InvoiceItem> lines,
        IReadOnlyDictionary<int, Product> catalog, IReadOnlyDictionary<string, Product> services,
        IReadOnlyDictionary<(int Product, int? Variant), int> availability)
    {
        var free = new Dictionary<(int, int?), int>(availability);
        var items = new List<OrderItem>();
        foreach (var line in lines.OrderBy(i => i.N))
        {
            var n = items.Count + 1;
            if (line.Quantity is < 1 or > 9999 || line.GrossUnitPrice is not decimal price ||
                !AgreedOffer.Money(price, true) || line.Discount is < 0 or > 100 ||
                string.IsNullOrWhiteSpace(line.Name) || line.Name.Any(char.IsControl))
                return (null, $"Проверете количеството и цената на ред {n}.");
            var sale = new DocumentItem { UnitPrice = price, Discount = line.Discount, Quantity = line.Quantity };
            if (line.TotalAmount != sale.SaleLineTotal || !AgreedOffer.Money(line.TotalAmount, line.IsService))
                return (null, $"Стойността на ред {n} се различава от договорената.");

            Product? product;
            if (line.ProductN is int productN)
            {
                if (!catalog.TryGetValue(productN, out product) || !product.IsActive || product.IsService != line.IsService)
                    return (null, $"Ред {n} · Артикулът липсва или е променен. Проверете каталога.");
            }
            else if (!line.IsService || !services.TryGetValue(ServiceProductRoles.Additional, out product) ||
                     !product.IsActive || !product.IsService)
                return (null, "Настройте активен служебен артикул за „Друга услуга“.");

            if (line.IsService)
            {
                // An order service is one agreed lump sum. Retain the requested
                // quantity in its description. Pickup never adds a shipping fee.
                var name = ServiceName(line);
                if (line.VariantN != null || name.Length > 300)
                    return (null, $"Ред {n} · Проверете наименованието на услугата.");
                var role = services.GetValueOrDefault(ServiceProductRoles.Assembly)?.N == product.N
                    ? ServiceProductRoles.Assembly : ServiceProductRoles.Additional;
                var service = OrderServiceLines.Create(product, role, name, line.TotalAmount);
                service.CatalogUnitPrice = decimal.Round(price * line.Quantity, 2);
                service.Sku = line.Sku ?? product.Sku;
                items.Add(service);
                continue;
            }

            var variant = product.Variants.SingleOrDefault(v => v.N == line.VariantN);
            if (product.OptionKind == ProductOptionKind.None ? line.VariantN.HasValue : !product.IsSelectableVariant(variant))
                return (null, $"Ред {n} · Вариантът липсва или вече не е активен.");
            var productName = line.Name;
            string? variantName = null;
            if (variant != null)
            {
                var suffix = SalesQueries.VariantName(variant);
                if (line.Name.EndsWith(" · " + suffix, StringComparison.Ordinal))
                {
                    variantName = suffix;
                    productName = line.Name[..^(suffix.Length + 3)];
                }
            }
            if (productName.Length > 300 || variantName?.Length > 500)
                return (null, $"Ред {n} · Името на артикула или варианта е твърде дълго за поръчка.");
            var key = (product.N, line.VariantN);
            var available = Math.Max(0, free.GetValueOrDefault(key));
            var held = Math.Min(line.Quantity, available);
            free[key] = available - held;
            items.Add(new OrderItem
            {
                ProductN = product.N, VariantN = line.VariantN, Sku = line.Sku, ProductName = productName,
                VariantName = variantName, Quantity = line.Quantity, UnitPrice = sale.SaleUnitPrice,
                CatalogUnitPrice = price, ReservedQuantity = held, RequiresManufacturing = held < line.Quantity
            });
        }
        return (items, null);
    }
}
