using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    private async Task<Draft> DirectAsync(SaleInput input, Document doc, DateTime now, CancellationToken ct)
    {
        if (input.Lines.Count == 0 || input.Payment is not ("full" or "partial" or "none"))
            throw new Rejected("Добавете артикули и изберете как ще бъде платено.");
        var queries = new SalesQueries(db, clock);
        if (input.Payment != "full" && input.PartnerN == null)
            throw new Rejected("При неплатен остатък посочете конкретен клиент.");
        var partner = await SetSaleBuyerAsync(doc, input.CompanyN, input.PartnerN, ct);
        var order = new Order
        {
            CreationChannel = "DirectSale", Status = OrderStatus.Delivered, SubmissionId = input.SubmissionId,
            PartnerN = partner.N, PartnerSnapshot = OrderPartnerSnapshot.Create(partner),
            ContactName = partner.SiteName.Length <= 121 ? partner.SiteName : partner.SiteName[..121],
            DeliveredOn = doc.DocumentDate, DepositExempt = true, DepositRequired = false, DepositPercent = 0,
            DeliverySnapshot = DeliverySnapshotJson.Serialize(new { Method = DeliveryMethod.Pickup, Currency = "EUR", Payment = "OnReceipt" })
        };
        var ids = input.Lines.Select(i => i.ProductN).Distinct().ToArray();
        var products = await queries.Catalog().Where(p => ids.Contains(p.N)).ToDictionaryAsync(p => p.N, ct);
        var roles = await OrderServiceLines.LoadRegistryAsync(db, ct);
        foreach (var line in input.Lines)
        {
            if (!products.TryGetValue(line.ProductN, out var product) || line.Quantity is < 1 or > 9999 ||
                line.UnitPrice < 0 || !product.IsService && line.UnitPrice == 0 || line.UnitPrice > 1199999.99m ||
                line.Discount is < 0 or > 100 || decimal.Round(line.Discount, 2) != line.Discount ||
                decimal.Round(line.UnitPrice, 2) != line.UnitPrice)
                throw new Rejected("Проверете артикулите, бройките, цените и отстъпките. Въведете суми с до два знака след запетаята.");
            var variant = product.Variants.SingleOrDefault(v => v.N == line.VariantN);
            if (product.OptionKind == ProductOptionKind.None ? line.VariantN.HasValue : !product.IsSelectableVariant(variant))
                throw new Rejected("Изберете активен вариант на артикула.");
            string? role = null;
            if (product.IsService)
            {
                if (line.Quantity != 1) throw new Rejected("Услугата се записва като един ред с обща цена.");
                role = roles.FirstOrDefault(pair => pair.Value.N == product.N).Key ?? ServiceProductRoles.Additional;
                if (role == ServiceProductRoles.Delivery && order.OrderItems.Any(OrderServiceLines.IsDelivery))
                    throw new Rejected("Доставка може да се добави само веднъж.");
            }
            var row = new OrderItem
            {
                ProductN = product.N, VariantN = variant?.N, ProductName = product.Name, Sku = variant?.Sku ?? product.Sku,
                VariantName = variant == null ? null : SalesQueries.VariantName(variant), Quantity = line.Quantity,
                IsService = product.IsService, ServiceRole = role, UnitPrice = line.UnitPrice,
                CatalogUnitPrice = variant == null ? product.GetDiscountedPrice(now) : product.GetVariantPrice(variant, now)
            };
            var item = ReceiptItem(row);
            item.Discount = line.Discount;
            row.UnitPrice = item.SaleUnitPrice;
            order.OrderItems.Add(row);
            doc.Items.Add(item);
        }
        order.TotalAmount = doc.Items.Sum(i => i.SaleLineTotal);
        if (!PaymentRules.Money(order.TotalAmount))
            throw new Rejected("Общата стойност на продажбата трябва да е положителна и в допустимия диапазон.");
        doc.PaidAtIssue = input.Payment switch
        {
            "full" => order.TotalAmount,
            "none" => 0,
            _ when input.Amount is decimal amount && PaymentRules.Money(amount) && amount < order.TotalAmount => amount,
            _ => throw new Rejected("Частичното плащане трябва да е положително и по-малко от сумата на продажбата.")
        };
        if (input.Payment != "full")
        {
            if (input.DueOn is not DateOnly due || due < doc.DocumentDate || due.DayNumber - doc.DocumentDate.DayNumber > 3650)
                throw new Rejected("Посочете падеж за неплатения остатък от днес до 3650 дни напред.");
            doc.DueOn = due;
        }
        order.PaymentDueOn = doc.DueOn ?? doc.DocumentDate;
        order.DeferredPaymentDays = order.PaymentDueOn.Value.DayNumber - doc.DocumentDate.DayNumber;
        PaymentMethod? method = null;
        if (doc.PaidAtIssue > 0)
        {
            method = await db.PaymentMethods.SingleOrDefaultAsync(m => m.N == input.MethodN && m.IsActive, ct)
                ?? throw new Rejected("Изберете активен начин на плащане.");
            if (CashReceiptRules.Error(method.N, doc.PaidAtIssue, order.TotalAmount) is { } limit)
                throw new Rejected(limit);
        }
        return new(doc, order, method);
    }

    private async Task<Draft> CreditAsync(SaleInput input, Document doc, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(doc.Note)) throw new Rejected("Посочете основание за кредитната разписка.");
        var sale = await db.ActiveDocuments.Include(d => d.Items).SingleOrDefaultAsync(d => d.N == input.SourceDocumentN &&
            d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing &&
            d.StoreN == input.StoreN && d.OrderN != null, ct)
            ?? throw new Rejected("Изберете оригиналната стокова разписка и нейния склад.");
        var period = SalesReportRules.First(doc.DocumentDate);
        if (await db.SalesReportSources.AnyAsync(s => s.DocumentN == sale.N && s.Report.CompanyN == input.CompanyN, ct) &&
            await db.SalesReports.AnyAsync(r => !r.IsSingle && r.CompanyN == input.CompanyN && r.Period == period, ct))
            throw new Rejected("Месечният отчет за датата на кредитната разписка вече е приключен.");
        var options = await new SalesQueries(db, clock).OptionsAsync(sale, ct);
        var option = options.SingleOrDefault(i => i.N == input.SourceDocumentItemN)
            ?? throw new Rejected("Изберете ред с оставаща стойност или бройки за връщане.");
        var line = SaleRules.CreditLine(sale.Items.Single(i => i.N == option.N), option, input)
            ?? throw new Rejected("Проверете оставащата сума или бройки. Услугите позволяват само стойностна корекция.");
        var order = await db.Orders.SingleAsync(o => o.N == sale.OrderN, ct);
        if (order.Status is not (OrderStatus.Delivered or OrderStatus.Shipped) || line.SaleLineTotal > order.AmountDue)
            throw new Rejected(Stale);
        doc.OrderN = order.N;
        doc.PartnerN = sale.PartnerN;
        doc.PartnerSnapshot = sale.PartnerSnapshot;
        doc.Items.Add(line);
        return new(doc, order, Source: sale);
    }

    private async Task ApplyCreditAsync(Draft draft, Posting p, CancellationToken ct)
    {
        var (doc, order, _, source) = draft;
        var line = doc.Items.Single();
        if (!line.ValueOnly)
        {
            // A reissued receipt never posts stock twice. Its return still consumes the original cost.
            var sold = source!.Items.Single(i => i.N == line.SourceDocumentItemN);
            var movementItemN = sold.OriginalItemN ?? sold.N;
            var original = await db.DocumentItems.Where(i => i.N == movementItemN && i.Quantity < 0 && i.StockValue != null &&
                    i.Document.StoreN == doc.StoreN && i.ProductN == line.ProductN && i.VariantN == line.VariantN)
                .Select(i => new { i.Quantity, Value = i.StockValue!.Value }).SingleOrDefaultAsync(ct)
                ?? throw new Rejected(Stale);
            var stock = await db.StoreStocks.SingleOrDefaultAsync(s => s.StoreN == doc.StoreN &&
                s.ProductN == line.ProductN && s.VariantN == line.VariantN, ct)
                ?? throw new Rejected(Stale);
            var prior = await db.DocumentItems.Where(i => i.SourceDocumentItemN == line.SourceDocumentItemN &&
                i.StockValue != null && i.Document.DocumentTypeN == DocumentType.Credit &&
                i.Document.Direction == DocumentDirection.Outgoing)
                .Select(i => new { i.Quantity, Value = i.StockValue!.Value }).ToListAsync(ct);
            var remaining = -original.Quantity - prior.Sum(m => m.Quantity);
            var basis = -original.Value - prior.Sum(m => m.Value);
            if (remaining < line.Quantity || basis < 0) throw new Rejected(Stale);
            Move(doc.StoreN, stock, line, SaleRules.Share(basis, remaining, line.Quantity, 6));
        }
        order.CreditedAmount = draft.Credited;
        order.RecordUpdate(p.ActorId, p.Now);
        Record(p, source!, "Credited", new { doc.SubmissionId, line.SourceDocumentItemN, line.ValueOnly, doc.TotalAmount, doc.Note });
    }
}
