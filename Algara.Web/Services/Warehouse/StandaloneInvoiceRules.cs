using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public static class StandaloneInvoiceRules
{
    // A catalog line is always resolved on the server. Only a service may have a free name.
    public static (InvoiceDraftTotals? Totals, string? Error) Calculate(
        IReadOnlyList<StandaloneLine> lines, IReadOnlyList<SaleProduct> catalog)
    {
        if (lines.Count is < 1 or > 100) return (null, "Добавете от 1 до 100 реда.");
        var products = catalog.ToDictionary(p => (p.ProductN, p.VariantN));
        var items = new List<DocumentItem>();
        foreach (var line in lines)
        {
            var n = items.Count + 1;
            var name = line.Name?.Trim();
            SaleProduct? product = null;
            if (line.ProductN is int id)
            {
                if (!products.TryGetValue((id, line.VariantN), out product) || !string.IsNullOrEmpty(name))
                    return (null, $"Ред {n} · Изберете активен артикул и вариант от каталога.");
                name = product.Name;
            }
            else if (line.VariantN != null || string.IsNullOrWhiteSpace(name) || name.Length > 150 || name.Any(char.IsControl))
                return (null, $"Ред {n} · Въведете описание на услугата до 150 знака.");

            if (line.Quantity is < 1 or > 9999 || line.UnitPrice is not decimal price ||
                price is < 0 or > 999999.99m || decimal.Round(price, 2) != price ||
                line.Discount is < 0 or > 100 || decimal.Round(line.Discount, 2) != line.Discount)
                return (null, $"Ред {n} · Проверете броя, цената и отстъпката. Допустими са до два знака след запетаята.");
            var item = new DocumentItem
            {
                ProductN = product?.ProductN ?? 0, VariantN = product?.VariantN, IsService = product?.IsService ?? true,
                Name = name, Sku = product?.Sku, Unit = "бр.", Quantity = line.Quantity, UnitPrice = price,
                UnitPriceIncludesVat = true, Discount = line.Discount, VatRate = 20m
            };
            if (item.Name.Length > 800 || !item.IsService && item.SaleUnitPrice <= 0m)
                return (null, $"Ред {n} · Проверете наименованието и крайната цена на стоката.");
            items.Add(item);
        }

        var totals = InvoiceDraftTotals.Calculate(items, []);
        return PaymentRules.Money(totals.Total) ? (totals, null) :
            (null, "Общата стойност трябва да е положителна и в допустимия диапазон.");
    }

    internal static InvoiceDraftTotals ReadLines(Invoice invoice)
    {
        var lines = invoice.Items.OrderBy(i => i.N).Select(i => new InvoiceDraftLine(new DocumentItem
        {
            ProductN = i.ProductN ?? 0, VariantN = i.VariantN, IsService = i.IsService,
            SourceInvoiceItemN = i.N, Name = i.Name, Sku = i.Sku, Unit = i.Unit, Specification = i.Specification,
            UnitPrice = i.GrossUnitPrice!.Value, Quantity = i.Quantity, Discount = i.Discount,
            UnitPriceIncludesVat = true, VatRate = i.VatRate
        }, i.Quantity, i.UnitPrice, i.Discount, i.Adjusted, i.NetAmount, i.VatAmount, i.TotalAmount)).ToList();
        return new(lines, invoice.NetAmount, invoice.VatAmount, invoice.TotalAmount);
    }

    public static StandalonePreview Read(Invoice invoice)
    {
        var sale = invoice.Standalone ?? throw new InvalidOperationException("Липсва самостоятелна фактура.");
        return new StandalonePreview
        {
            N = invoice.N, CompanyN = invoice.CompanyN, Number = invoice.Number, InvoiceDate = invoice.InvoiceDate,
            EventDate = invoice.TaxDate, DueOn = invoice.DueOn, IssuedBy = invoice.ActorName, MethodN = invoice.PayType,
            PaymentMethod = invoice.PaymentMethod, BillingPartnerN = invoice.PartnerN, RecipientN = sale.RecipientN,
            RecipientSnapshot = sale.RecipientSnapshot,
            Issuer = JsonSerializer.Deserialize<InvoiceParty>(invoice.IssuerSnapshot)!,
            Recipient = JsonSerializer.Deserialize<InvoiceParty>(invoice.PartnerSnapshot)!,
            Totals = ReadLines(invoice), DebitedAmount = sale.DebitedAmount,
            Handover = sale.Receipt == null ? null : new(sale.Receipt.N, sale.Receipt.Number),
            Payments = sale.Payments.OrderBy(p => p.PaidOn).ThenBy(p => p.N).ToList()
        };
    }

    // Rebuild every goods row from the frozen invoice, including duplicate SKUs with different prices.
    // The operator selects only a store. Neither quantities nor prices come from the handover request.
    public static Document Handover(StandalonePreview invoice, int storeN, string issuerSnapshot, DateOnly day,
        IReadOnlyDictionary<int, decimal>? increases = null)
    {
        var receipt = new Document
        {
            StandaloneInvoiceN = invoice.N, StoreN = storeN, DocumentTypeN = DocumentType.Receipt,
            PartnerN = invoice.RecipientN, PartnerSnapshot = invoice.RecipientSnapshot, IssuerSnapshot = issuerSnapshot,
            DocumentDate = day, PostedOn = day, Direction = DocumentDirection.Outgoing,
            PricesIncludeVat = true, PayType = invoice.MethodN, PaymentMethod = invoice.PaymentMethod
        };
        foreach (var line in invoice.Totals.Lines.Where(l => !l.Item.IsService))
        {
            var source = line.Item;
            var increase = source.SourceInvoiceItemN is int n ? increases?.GetValueOrDefault(n) ?? 0 : 0;
            // A debit sets the final price after discount. Do not apply the original discount a second time.
            receipt.Items.Add(new DocumentItem
            {
                Document = receipt, SourceInvoiceItemN = source.SourceInvoiceItemN,
                ProductN = source.ProductN, VariantN = source.VariantN, Sku = source.Sku, Name = source.Name,
                Specification = source.Specification, Unit = source.Unit,
                UnitPrice = increase == 0 ? source.UnitPrice : (line.Total + increase) / line.Quantity,
                Discount = increase == 0 ? line.Discount : 0m,
                Quantity = -line.Quantity, UnitPriceIncludesVat = true, VatRate = source.VatRate
            });
        }
        var totals = WarehouseValuation.Calculate(receipt.Items);
        receipt.NetAmount = totals.Net;
        receipt.VatAmount = totals.Vat;
        receipt.TotalAmount = totals.Total;
        return receipt;
    }
}
