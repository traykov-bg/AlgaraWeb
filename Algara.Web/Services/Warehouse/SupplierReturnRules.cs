using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public static class SupplierReturnRules
{
    internal const string Duplicate = "Вече има кредитна разписка с този номер от доставчика.";
    public static string Fingerprint(SupplierReturnPage page) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            page.Input, page.Options, page.Due, page.Paid, page.Unbilled, page.Today, page.Delivery.RowVersion,
            page.Receipt.Number, page.Receipt.IssuerSnapshot, page.Receipt.PartnerSnapshot,
            Rows = page.Receipt.Items.Select(r => new { r.SourceDocumentItemN, r.SupplierReturn!.InvoiceItemN,
                r.Quantity, r.StockValue, r.SupplierReturn.NetAmount, r.SupplierReturn.VatAmount })
        })));

    public static string? Fill(SupplierReturnPage page)
    {
        var input = page.Input;
        var receipt = page.Receipt;
        var originals = page.Delivery.Items.ToDictionary(i => i.N);
        if (input.DeliveryN != page.Delivery.N || input.CompanyN <= 0 || input.SubmissionId == Guid.Empty ||
            input.Rows.Count != page.Options.Count || input.Rows.Count > 1024) return SupplierInvoiceRules.Stale;
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000)
            return "Въведете основание за връщането до 2000 знака.";
        if (input.Number?.Trim().Length > 64 || input.Number?.Trim().Any(char.IsControl) == true)
            return "Въведете номер от доставчика до 64 знака на един ред.";

        var positions = new Dictionary<int, StoreStock>();
        var used = new Dictionary<int, int>();
        var lines = new List<DocumentItem>();
        for (var index = 0; index < page.Options.Count; index++)
        {
            var option = page.Options[index];
            var row = input.Rows[index];
            if (row == null || row.DeliveryItemN != option.DeliveryItemN || row.InvoiceItemN != option.InvoiceItemN ||
                !originals.TryGetValue(row.DeliveryItemN, out var item)) return SupplierInvoiceRules.Stale;
            var count = row.Quantity;
            if (count < 0 || count > option.Source.Remaining)
                return $"За „{item.Name}“ въведете от 0 до {option.Source.Remaining} бр. по този ред.";
            if (count == 0) continue;

            var combined = used.GetValueOrDefault(option.StockN) + count;
            if (option.StockN <= 0 || combined > option.Limit)
                return $"За „{item.Name}“ може да върнете общо до {option.Limit} бр. от този склад. " +
                    "Проверете резервациите и върнете преместените бройки в склада на доставката.";
            used[option.StockN] = combined;
            if (!positions.TryGetValue(option.StockN, out var stock))
                positions[option.StockN] = stock = new StoreStock { Quantity = option.Available, StockValue = option.StockValue };
            var withdrawal = WarehouseValuation.Withdraw(stock, count, null);
            stock.Quantity -= count;
            stock.StockValue -= withdrawal.CarryingValue;
            var (net, vat) = SupplierInvoiceRules.Portion(option.Source, count);
            var price = decimal.Round((net + vat) / count, 6, MidpointRounding.AwayFromZero);
            if (price > 999999999999.999999m) return "Стойността на реда надвишава допустимата единична цена.";
            lines.Add(new DocumentItem
            {
                SourceDocumentItemN = item.N, ProductN = item.ProductN, VariantN = item.VariantN, Quantity = -count,
                StockValue = -withdrawal.CarryingValue, CostPrice = withdrawal.UnitPrice, Unit = item.Unit,
                Name = item.Name, Sku = item.Sku, Specification = item.Specification, VatRate = item.VatRate,
                UnitPriceIncludesVat = true, UnitPrice = price,
                SupplierReturn = new SupplierReturnLine { InvoiceItemN = row.InvoiceItemN, NetAmount = net, VatAmount = vat }
            });
        }
        if (lines.Count == 0) return "Посочете поне една бройка за връщане.";
        receipt.Items = lines;
        receipt.Note = input.Reason.Trim();
        receipt.NetAmount = lines.Sum(i => i.SupplierReturn!.NetAmount);
        receipt.VatAmount = lines.Sum(i => i.SupplierReturn!.VatAmount);
        receipt.TotalAmount = receipt.NetAmount + receipt.VatAmount;
        receipt.PaidAtIssue = page.Paid;
        receipt.DueAtIssue = page.Due - receipt.TotalAmount;
        return null;
    }
}
