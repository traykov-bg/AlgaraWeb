using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    // Only actual erroneous handovers can be undone. Goods returned by a customer
    // require a credit receipt, and invoice corrections have their own operation.
    public async Task<HandoverCancellation?> HandoverCancellationAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var receipt = await Documents(company.N).Include(d => d.Items.OrderBy(i => i.N))
            .Include(d => d.Store).ThenInclude(s => s.Partner)
            .SingleOrDefaultAsync(d => d.N == n && d.DocumentTypeN == DocumentType.Receipt && d.OrderN != null, ct);
        if (receipt?.OrderN is not int orderN) return null;
        var order = await db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleAsync(o => o.N == orderN, ct);
        var paid = await db.OrderPayments.Where(p => p.OrderN == orderN).SumAsync(p => p.Amount, ct);
        var today = PaymentRules.Today(clock);
        var form = new HandoverCancellation(receipt, order, company.N, receipt.Store.Partner.SiteName, paid, today);
        var itemIds = receipt.Items.Select(i => i.N).ToArray();
        if (await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N || !receipt.Store.Partner.IsActive)
            form.Blocked = "Проверете дали складът и складовите наличности са активни.";
        else if (HandoverBlockReason(receipt, order, today) is string blocked)
            form.Blocked = blocked;
        else if (await db.SalesReportSources.AnyAsync(r => r.DocumentN == n, ct) ||
            await db.SalesReports.AnyAsync(r => r.CompanyN == company.N && !r.IsSingle &&
                r.Period == new DateOnly(today.Year, today.Month, 1), ct))
            form.Blocked = "Разписката участва в отчет за продажбите или месецът е приключен.";
        else if (await db.InvoiceReceipts.AnyAsync(r => r.DocumentN == n, ct) ||
            await db.InvoiceDetails.AnyAsync(r => r.DocumentN == n, ct) ||
            await db.InvoiceItems.AnyAsync(i => i.ReceiptDocumentN == n ||
                i.DocumentItemN.HasValue && itemIds.Contains(i.DocumentItemN.Value), ct))
            form.Blocked = "Редовете са свързани с фактурен документ. Проверете свързаните документи преди корекция.";
        else if (await db.Documents.AnyAsync(d => d.SourceDocumentN == n, ct) ||
            await db.DocumentItems.AnyAsync(i =>
                i.SourceDocumentItemN.HasValue && itemIds.Contains(i.SourceDocumentItemN.Value) ||
                i.OriginalItemN.HasValue && itemIds.Contains(i.OriginalItemN.Value), ct))
            form.Blocked = "Има последващи документи, които се отнасят за тази разписка.";
        else if (await db.StoreReservations.AnyAsync(r => r.OrderItem.OrderN == orderN, ct))
            form.Blocked = "За предадената поръчка има активни резервации. Проверете наличностите.";
        else if (await db.DocumentItems.AnyAsync(i => i.Document.StoreN == receipt.StoreN &&
            i.Document.DocumentTypeN == DocumentType.Inventory && i.StockValue != null &&
            db.DocumentItems.Any(sold => sold.DocumentN == n && sold.StockValue != null && sold.N < i.N &&
                sold.ProductN == i.ProductN && sold.VariantN == i.VariantN), ct))
            form.Blocked = "След изписването има инвентаризация на същата стока. Първо сверете физическата наличност.";
        return form;
    }

    public static string? HandoverBlockReason(Document receipt, Order order, DateOnly today)
    {
        if (receipt.IsCancelled || receipt.Direction != DocumentDirection.Outgoing ||
            receipt.DocumentTypeN != DocumentType.Receipt || receipt.OrderN != order.N ||
            receipt.StandaloneInvoiceN.HasValue || order.Status is not (OrderStatus.Delivered or OrderStatus.Shipped))
            return "Изберете действаща стокова разписка по предадена поръчка.";
        if (receipt.HandoverOn.HasValue)
            return "Последващата разписка не може да отмени вече извършеното предаване.";
        if (receipt.PostedOn > today || receipt.PostedOn.Year != today.Year || receipt.PostedOn.Month != today.Month)
            return "Предаването е извън текущия месец. Проверете периода преди корекция.";
        if (order.CreditedAmount != 0m || order.DebitedAmount != 0m)
            return "По поръчката има кредитна или дебитна корекция.";
        if (receipt.TotalAmount != order.TotalAmount || receipt.Items.Count == 0 ||
            receipt.Items.Count != order.OrderItems.Count || receipt.Items.Select(i => i.OrderItemN).Distinct().Count() != receipt.Items.Count)
            return "Сумата или редовете на разписката не съвпадат с поръчката.";
        var rows = order.OrderItems.ToDictionary(i => i.N);
        foreach (var line in receipt.Items)
        {
            if (line.OrderItemN is not int itemN || !rows.TryGetValue(itemN, out var item) ||
                line.ProductN != item.ProductN || line.VariantN != item.VariantN || line.IsService != item.IsService ||
                item.Quantity <= 0 || item.ReservedQuantity != 0 || line.OriginalItemN.HasValue || line.ValueOnly ||
                (line.IsService ? line.Quantity != item.Quantity || line.StockValue.HasValue :
                    line.Quantity != -item.Quantity || line.StockValue is null or > 0m || line.CostPrice is null or < 0m))
                return "Проверете изписаните количества, себестойността и редовете на поръчката.";
        }
        return null;
    }

    internal static string HandoverCancellationFingerprint(HandoverCancellation form) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            form.CompanyN, form.Today, form.Receipt.N, form.Receipt.RowVersion, form.Order.Status,
            OrderVersion = form.Order.RowVersion, form.Paid,
            Lines = form.Receipt.Items.OrderBy(i => i.N).Select(i => new
            {
                i.N, i.ProductN, i.VariantN, i.OrderItemN, i.Quantity, i.CostPrice, i.StockValue
            })
        })));
}
