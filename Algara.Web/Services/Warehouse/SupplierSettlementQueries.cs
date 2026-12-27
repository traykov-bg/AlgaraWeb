using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed class SupplierSettlementQueries(ShopDbContext db, TimeProvider clock)
{
    // Use the exact same balance query as the warehouse register, including the signed
    // price notes, physical returns and both sides of non-cash settlements.
    private IQueryable<WarehouseBill> Bills(int companyN) =>
        new WarehouseQueries(db, clock).SupplierBills(new WarehousePage
        {
            CompanyN = companyN, Filter = new WarehouseFilter { Tab = "debts" }
        });

    private async Task<SupplierSettlementPage?> AccountAsync(SupplierSettlementInput input, bool initial, CancellationToken ct)
    {
        if (input.DeliveryN.HasValue == input.InvoiceN.HasValue || input.DeliveryN <= 0 || input.InvoiceN <= 0) return null;
        var company = await db.OwnCompanyRegisters.Where(r => r.N == OwnCompanyRegister.SingletonN &&
                r.Company!.IsActive && r.Company.CompanyPartnerN == r.CompanyN)
            .Select(r => r.CompanyN).SingleOrDefaultAsync(ct);
        if (!company.HasValue || !initial && input.CompanyN != company) return null;
        var n = input.DeliveryN ?? input.InvoiceN!.Value;
        var source = await Bills(company.Value)
            .SingleOrDefaultAsync(b => b.N == n && b.IsExpense == input.InvoiceN.HasValue, ct);
        if (source == null || source.SupplierCompanyN == null || source.SupplierCompanyN == company) return null;
        input.CompanyN = company.Value;
        return new() { Input = input, Source = source, Today = PaymentRules.Today(clock) };
    }

    public async Task<SupplierSettlementPage?> FormAsync(SupplierSettlementInput input, bool initial, CancellationToken ct)
    {
        var page = await AccountAsync(input, initial, ct);
        if (page == null) return null;
        if (input.Offset)
        {
            // Different supplier sites may have a common titular. Restrict both
            // documents to the selected own company and that same titular.
            var source = page.Source;
            page.Targets = await Bills(input.CompanyN)
                .Where(b => b.SupplierCompanyN == source.SupplierCompanyN && b.Paid < b.Total + b.Adjustment &&
                    (b.N != source.N || b.IsExpense != source.IsExpense))
                .OrderBy(b => b.DueOn).ThenBy(b => b.DocumentDate).ThenBy(b => b.IsExpense).ThenBy(b => b.N)
                .ToListAsync(ct);
        }
        else
            page.Methods = await db.PaymentMethods.Where(m => m.IsActive).OrderBy(m => m.Name)
                .Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct);
        if (initial)
        {
            input.SubmissionId = Guid.NewGuid();
            input.Target = page.Targets.FirstOrDefault()?.SettlementKey;
            input.PaidOn = page.Today;
            input.Amount = Math.Max(0m, page.Limit);
        }
        else
        {
            page.Error = Validate(page);
            if (page.Error == null && input.PaidOn is DateOnly date && date < page.Today)
            {
                var limit = await AvailableAsync(page.Source, date, true, ct);
                if (page.Target is { } target)
                    limit = Math.Min(limit, await AvailableAsync(target, date, false, ct));
                page.HistoricalLimit = limit;
                if (input.Amount > limit)
                    page.Error = limit == 0
                        ? $"Няма свободен остатък за {date:dd.MM.yyyy} г. след отчитане на последващите операции. Проверете датата."
                        : $"За {date:dd.MM.yyyy} г. след отчитане на последващите операции може да запишете до {limit:N2} €.";
            }
        }
        return page;
    }

    private async Task<decimal> AvailableAsync(WarehouseBill bill, DateOnly date, bool receivable, CancellationToken ct) =>
        AvailableSince(bill.Balance, receivable, await SupplierBalances.ChangesAfter(db, bill.IsExpense, bill.N, date)
            .ToListAsync(ct));

    // Undo later days from the current balance. A subsequent refund or offset
    // may already have consumed part of an older claim, even if a new return
    // has since restored the same balance. Apply the same rule to the payable.
    public static decimal AvailableSince(decimal balance, bool receivable, IEnumerable<SupplierDailyChange> laterDays)
    {
        var available = receivable ? -balance : balance;
        foreach (var day in laterDays.OrderByDescending(c => c.Date))
        {
            balance -= day.Amount;
            available = Math.Min(available, receivable ? -balance : balance);
        }
        return Math.Max(0m, available);
    }

    public static string? Validate(SupplierSettlementPage page)
    {
        var input = page.Input;
        var source = page.Source;
        if (input.SubmissionId == Guid.Empty || input.CompanyN <= 0 ||
            input.DeliveryN != (source.IsExpense ? (int?)null : source.N) || input.InvoiceN != (source.IsExpense ? source.N : (int?)null))
            return "Проверете избрания документ.";
        if (source.Balance >= 0) return "По документа няма сума за получаване.";
        if (input.Offset)
        {
            if (input.MethodN != null || page.Target is not { } target ||
                target.SettlementKey == source.SettlementKey || source.SupplierCompanyN == null ||
                target.SupplierCompanyN != source.SupplierCompanyN || target.Balance <= 0)
                return "Изберете друго задължение към същия доставчик.";
        }
        else if (input.Target != null || page.Method == null) return "Изберете активен начин на получаване.";
        if (input.PaidOn is not DateOnly date || date > page.Today || date < source.DocumentDate ||
            input.Offset && date < page.Target!.DocumentDate)
            return "Датата трябва да е от датата на документа или по-късния от двата документа до днес.";
        if (!PaymentRules.Money(input.Amount) || input.Amount > page.Limit)
            return $"Въведете сума от 0,01 € до {page.Limit:N2} €.";
        if (input.Note?.Length > 2000) return "Бележката не може да надвишава 2000 знака.";
        return null;
    }

    public static string Fingerprint(SupplierSettlementPage page) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            page.Input, page.Source, page.Target, page.Method, page.HistoricalLimit
        })));

    public async Task<SupplierSettlementPage?> HistoryAsync(int? deliveryN, int? invoiceN, CancellationToken ct)
    {
        var page = await AccountAsync(new() { DeliveryN = deliveryN, InvoiceN = invoiceN }, true, ct);
        if (page == null) return null;
        var cash = db.SupplierPayments.AsNoTracking().Where(p => p.DocumentN == deliveryN && p.InvoiceN == invoiceN);
        page.Entries = await cash.Select(p => new SupplierSettlementEntry(p.PaidOn, p.CreatedAtUtc,
            p.Amount < 0 ? "Получени пари" : "Платено на доставчика", -p.Amount,
            p.ActorName, p.Note, p.MethodName, null, null, null)).ToListAsync(ct);
        var offsets = await db.SupplierOffsets.AsNoTracking().Where(o =>
                o.DocumentN == deliveryN && o.InvoiceN == invoiceN ||
                o.TargetDocumentN == deliveryN && o.TargetInvoiceN == invoiceN)
            .Select(o => new
            {
                o.PaidOn, o.CreatedAtUtc, o.Amount, o.ActorName, o.Note, o.DocumentN, o.InvoiceN, o.TargetDocumentN, o.TargetInvoiceN,
                Source = o.DocumentN.HasValue ? o.Document!.Number : o.Invoice!.Number,
                Target = o.TargetDocumentN.HasValue ? o.TargetDocument!.Number : o.TargetInvoice!.Number
            }).ToListAsync(ct);
        foreach (var o in offsets)
        {
            var from = o.DocumentN == deliveryN && o.InvoiceN == invoiceN;
            page.Entries.Add(new(o.PaidOn, o.CreatedAtUtc, from ? "Прихванато към" : "Прихванато от",
                o.Amount, o.ActorName, o.Note, null, from ? o.TargetDocumentN : o.DocumentN,
                from ? o.TargetInvoiceN : o.InvoiceN, from ? o.Target : o.Source));
        }
        page.Entries = page.Entries.OrderByDescending(e => e.PaidOn).ThenByDescending(e => e.CreatedAtUtc).ToList();
        return page;
    }
}
