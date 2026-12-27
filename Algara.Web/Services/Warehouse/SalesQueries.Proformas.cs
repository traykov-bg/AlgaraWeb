using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private Task<long?> ProformaNumberAsync(int companyN, CancellationToken ct) =>
        db.InvoiceNumbers.Where(c => c.CompanyN == companyN && c.N == InvoiceNumber.Proforma)
            .Select(c => (long?)c.LastNumber).SingleOrDefaultAsync(ct);

    private IQueryable<Invoice> IssuedProformas(int companyN) =>
        db.Invoices.AsNoTracking().Where(i => i.CompanyN == companyN && i.Proforma != null &&
            i.InvoiceTypeN == InvoiceType.Proforma && i.InvoiceNumberN == InvoiceNumber.Proforma &&
            i.Direction == DocumentDirection.Outgoing && i.Status == "Issued");

    private IQueryable<Order> ProformaOrders(int companyN)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var reopened = ReopenedHandoverOrders(db.Documents, companyN);
        return db.Orders.AsNoTracking().Where(o => o.CreditedAmount == 0 &&
            (o.CreationChannel != "DirectSale" || o.Status == OrderStatus.Confirmed && reopened.Contains(o.N)) &&
            (o.Status == OrderStatus.Confirmed ||
             o.Status == OrderStatus.Pending && (o.ExpiresAtUtc == null || o.ExpiresAtUtc > now)) &&
            !db.ActiveDocuments.Any(d => d.OrderN == o.N && d.DocumentTypeN == DocumentType.Receipt &&
                d.Direction == DocumentDirection.Outgoing) &&
            !db.InvoiceAdvances.Any(a => a.OrderN == o.N && a.Invoice.CompanyN != companyN) &&
            !db.Proformas.Any(p => (p.OrderN == o.N || p.ConvertedOrderN == o.N) && p.Invoice.CompanyN != companyN));
    }

    private static string? ProformaSearch(string? q)
    {
        var term = q?.Trim().TrimStart('№', '#', ' ');
        return term?.Length > 120 ? term[..120] : term;
    }

    public async Task<ProformaForm?> ProformaSourcesAsync(string? q, int page, int pageSize, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var orders = ProformaOrders(company.N);
        var term = ProformaSearch(q);
        if (!string.IsNullOrEmpty(term))
        {
            _ = int.TryParse(term, out var reference);
            var customers = PartnerSelection.Matching(db.CustomerPartners(), term);
            orders = orders.Where(o => o.N == reference || o.ContactName != null && o.ContactName.Contains(term) ||
                customers.Any(c => c.N == o.PartnerN) ||
                o.OrderItems.Any(r => r.ProductName != null && r.ProductName.Contains(term) ||
                    r.Sku != null && r.Sku.Contains(term) || r.VariantName != null && r.VariantName.Contains(term)));
        }
        pageSize = ReportPager.Normalize(pageSize);
        var count = await orders.CountAsync(ct);
        page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
        // Match PaymentRules.PartnerAsync for customers whose order has no explicit site.
        var singleLinks = db.ActivePartnerLinks().GroupBy(l => l.UserN).Where(g => g.Count() == 1)
            .Select(g => new { UserN = g.Key, PartnerN = g.Min(l => l.PartnerN) });
        var records = await orders.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.N)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new
            {
                Order = o, Paid = o.Payments.Sum(p => p.Amount),
                Customer = db.Partners.Where(p => p.N == o.PartnerN).Select(p => p.SiteName).FirstOrDefault(),
                Exempt = db.CustomerPartners().Any(p => p.IsActive && p.DepositExempt &&
                    p.N == (o.PartnerN ?? singleLinks.Where(l => l.UserN == o.UserN)
                        .Select(l => (int?)l.PartnerN).FirstOrDefault()))
            }).ToListAsync(ct);

        // Only older orders lack a saved percentage. Resolve their policy in bulk on detached rows.
        var legacy = records.Where(r => r.Order.DepositPercent == null).Select(r => r.Order).ToList();
        if (legacy.Count > 0)
        {
            var ids = legacy.Select(o => o.N).ToArray();
            var percent = await db.PaymentPolicies.Where(p => p.N == 1).Select(p => p.DepositPercent).SingleAsync(ct);
            var items = (await db.OrderItems.AsNoTracking().Where(i => ids.Contains(i.OrderN))
                .ToListAsync(ct)).ToLookup(i => i.OrderN);
            foreach (var order in legacy)
            {
                order.OrderItems = items[order.N].ToList();
                order.DepositPercent = percent;
                order.DepositRequired = PaymentRules.RequiresDeposit(order);
            }
        }
        var rows = records.Select(r => new ProformaSource(r.Order.N, r.Customer ?? r.Order.ContactName ?? "Клиент на дребно",
            r.Order.CreatedAt, r.Order.TotalAmount, r.Paid,
            PaymentRules.Deposit(r.Order, r.Order.DepositExempt ?? r.Exempt))).ToList();
        return new(new(), PaymentRules.Today(clock))
        {
            Orders = new(term, page, pageSize, count, rows), IssuerName = company.SiteName,
            LastNumber = await ProformaNumberAsync(company.N, ct)
        };
    }

    public async Task<ProformaForm?> NewProformaAsync(int? orderN, int? copyN, CancellationToken ct)
    {
        var today = PaymentRules.Today(clock);
        var input = new ProformaInput { SubmissionId = Guid.NewGuid(), OrderN = orderN, DueOn = today.AddDays(14) };
        if (copyN is int n)
        {
            if (orderN.HasValue || await IssuedProformaAsync(n, ct) is not { LinkedOrderN: null } source) return null;
            input.RecipientN = source.RecipientN;
            input.MethodN = source.MethodN;
            input.Remarks = source.Remarks;
            input.Lines = source.Totals.Lines.Select(l => new StandaloneLine
            {
                ProductN = l.Item.ProductN == 0 ? null : l.Item.ProductN, VariantN = l.Item.VariantN,
                Name = l.Item.ProductN == 0 ? l.Item.Name : null, UnitPrice = l.Item.UnitPrice,
                Discount = l.Discount, Quantity = l.Quantity
            }).ToList();
        }
        return await ProformaFormAsync(input, true, ct);
    }

    public async Task<ProformaForm?> ProformaFormAsync(ProformaInput input, bool initial, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        if (initial) input.CompanyN = company.N;
        if (input.CompanyN != company.N || input.Lines.Count > 100 || input.OrderN.HasValue && input.Lines.Count > 0) return null;
        var today = PaymentRules.Today(clock);
        var page = new ProformaForm(input, today)
        {
            IssuerName = company.SiteName, LastNumber = await ProformaNumberAsync(company.N, ct),
            Methods = await db.PaymentMethods.Where(m => m.IsActive).OrderBy(m => m.N)
                .Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct)
        };
        Order? order = null;
        if (input.OrderN is int orderN)
        {
            order = await ProformaOrders(company.N).Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == orderN, ct);
            if (order == null) return null;
            if (order.DepositPercent == null) await PaymentRules.InitializeAsync(db, order, ct);
            var exempt = order.DepositExempt ?? (await PaymentRules.PartnerAsync(db, order, ct))?.DepositExempt ?? false;
            var paid = await db.OrderPayments.Where(p => p.OrderN == orderN).SumAsync(p => p.Amount, ct);
            page.Order = new(order.N, order.ContactName ?? "Клиент на дребно", order.CreatedAt, order.TotalAmount,
                paid, PaymentRules.Deposit(order, exempt));
            page.OrderLines = InvoiceDraftTotals.Calculate(order.OrderItems.OrderBy(i => i.N)
                .Select(WarehousePostingService.AgreedItem), []);
            page.FixedRecipient = !await CanChooseBuyerAsync(order, ct);
            if (page.FixedRecipient)
            {
                if (input.RecipientN.HasValue && input.RecipientN != order.PartnerN)
                    page.Error = "Получателят трябва да съвпада с фирмата или обекта по поръчката.";
                input.RecipientN = order.PartnerN;
            }
            if (initial) input.Kind = ProformaRules.DefaultKind(page.Order);
            page.Previous = await IssuedProformas(company.N).Where(i => i.DueOn >= today &&
                    (i.Proforma!.OrderN == orderN || i.Proforma.ConvertedOrderN == orderN))
                .OrderByDescending(i => i.N).Select(i => new WarehouseOption(i.N, i.Number)).FirstOrDefaultAsync(ct);
        }
        else
        {
            var ids = input.Lines.Where(l => l.ProductN.HasValue).Select(l => l.ProductN!.Value).Distinct().ToArray();
            if (ids.Length > 0) page.Products = await CatalogProductsAsync(null, ids, null, company.N, ct);
        }

        var partner = await RecipientAsync(company.N, input.RecipientN, ct);
        var billing = partner?.Company ?? partner;
        if (partner != null && billing != null)
        {
            page.Selected = partner.Code + " · " + partner.SiteName;
            page.Recipient = InvoiceParty.From(billing);
        }
        else if (page.FixedRecipient)
            page.Error = "Проверете дали фирмата и обектът по поръчката са активни.";
        if (initial || page.Error != null) return page;
        var (totals, error) = page.Order == null
            ? StandaloneInvoiceRules.Calculate(input.Lines, page.Products)
            : ProformaRules.Calculate(page.Order, page.OrderLines!, input.Kind);
        if (input.SubmissionId == Guid.Empty) page.Error = "Започнете нова проформа.";
        else if (partner == null || billing == null) page.Error = "Изберете активен получател от „Контрагенти“.";
        else if (totals == null) page.Error = error;
        else
        {
            var method = page.Methods.FirstOrDefault(m => m.N == input.MethodN);
            var draft = new ProformaPreview
            {
                Today = today, CompanyN = company.N, Issuer = InvoiceParty.From(company), InvoiceDate = today,
                Recipient = page.Recipient, RecipientN = partner.N, BillingPartnerN = billing.N,
                SiteName = partner.N != billing.N ? partner.SiteName : null,
                RecipientSnapshot = WarehousePostingService.Snapshot(billing, partner),
                DueOn = input.DueOn, MethodN = method?.N, PaymentMethod = method?.Name, Kind = input.Kind,
                LastNumber = page.LastNumber, Totals = totals, SourceOrderN = input.OrderN,
                OrderVersion = order == null ? null : Convert.ToBase64String(order.RowVersion),
                Remarks = input.Remarks?.Trim(), OrderTotal = page.Order?.Total ?? totals.Total,
                PaidAtIssue = page.Order?.Paid ?? 0m
            };
            page.Error = ProformaRules.Check(draft);
            if (page.Error == null) page.Preview = draft;
        }
        return page;
    }

    public async Task<ProformaPreview?> IssuedProformaAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var invoice = await IssuedProformas(company.N).Include(i => i.Proforma).Include(i => i.Items)
            .SingleOrDefaultAsync(i => i.N == n, ct);
        if (invoice?.Proforma is not { } p) return null;
        var orderN = p.OrderN ?? p.ConvertedOrderN;
        var current = orderN == null ? null : await db.Orders.Where(o => o.N == orderN)
            .Select(o => new { Paid = o.Payments.Sum(r => r.Amount), Total = o.TotalAmount + o.DebitedAmount - o.CreditedAmount })
            .SingleOrDefaultAsync(ct);
        return ProformaRules.Read(invoice, PaymentRules.Today(clock), current?.Paid, current?.Total - current?.Paid);
    }

    public async Task<ProformaRegister?> ProformaRegisterAsync(string? q, string? status, int? orderN,
        int page, int pageSize, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var invoices = IssuedProformas(company.N);
        var today = PaymentRules.Today(clock);
        if (orderN.HasValue)
            invoices = invoices.Where(i => i.Proforma!.OrderN == orderN || i.Proforma.ConvertedOrderN == orderN);
        invoices = status switch
        {
            "Converted" => invoices.Where(i => i.Proforma!.ConvertedOrderN != null),
            "Expired" => invoices.Where(i => i.Proforma!.ConvertedOrderN == null && i.DueOn < today),
            "Valid" => invoices.Where(i => i.Proforma!.ConvertedOrderN == null && i.DueOn >= today),
            _ => invoices
        };
        var term = ProformaSearch(q);
        if (!string.IsNullOrEmpty(term))
        {
            // Search the printed recipient and site, even when the catalog has changed.
            var recipients = db.Database.SqlQuery<int>($"""
                SELECT p.InvoiceN AS [Value] FROM [Proformas] AS p
                WHERE CHARINDEX({term}, JSON_VALUE(p.RecipientSnapshot, '$.SiteName') COLLATE Cyrillic_General_CI_AS) > 0
                   OR CHARINDEX({term}, JSON_VALUE(p.RecipientSnapshot, '$.Site.SiteName') COLLATE Cyrillic_General_CI_AS) > 0
                   OR CHARINDEX({term}, JSON_VALUE(p.RecipientSnapshot, '$.RegistrationNumber')) > 0
                """);
            var reference = !term.StartsWith('0') && int.TryParse(term, out var parsed) ? parsed : 0;
            invoices = invoices.Where(i => i.Number.Contains(term) || recipients.Contains(i.N) ||
                i.Proforma!.OrderN == reference || i.Proforma.ConvertedOrderN == reference ||
                i.Items.Any(l => l.Name.Contains(term) || l.Sku != null && l.Sku.Contains(term)));
        }
        pageSize = ReportPager.Normalize(pageSize);
        var count = await invoices.CountAsync(ct);
        page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
        var records = await invoices.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.N)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new
            {
                i.N, i.Number, i.InvoiceDate, i.DueOn, i.PartnerSnapshot, i.TotalAmount,
                i.Proforma!.Kind, i.Proforma.OrderN, i.Proforma.ConvertedOrderN, i.Proforma.PaidAtIssue
            }).ToListAsync(ct);
        var rows = records.Select(i => new ProformaRow(i.N, i.Number, i.InvoiceDate, i.DueOn!.Value,
            JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)!.Name, i.OrderN, i.ConvertedOrderN,
            i.Kind, i.TotalAmount, i.TotalAmount - (i.Kind == "Full" ? i.PaidAtIssue : 0),
            i.ConvertedOrderN.HasValue ? "Converted" : i.DueOn < today ? "Expired" : "Valid")).ToList();
        return new(company.SiteName, await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N,
            term, status, orderN, page, pageSize, count, rows, await ProformaNumberAsync(company.N, ct));
    }
}
