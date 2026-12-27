using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    public async Task<List<SaleProduct>> StandaloneProductsAsync(string? q, CancellationToken ct) =>
        await CompanyAsync(ct) is { } company
            ? await CatalogProductsAsync(q, null, null, company.N, ct) : [];

    public async Task<InvoiceParty?> StandaloneRecipientAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await RecipientAsync(company.N, n, ct) is not { } partner) return null;
        return InvoiceParty.From(partner.Company ?? partner);
    }

    public async Task<StandaloneForm?> StandaloneFormAsync(StandaloneInput input, bool initial, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var today = PaymentRules.Today(clock);
        if (initial)
        {
            input.CompanyN = company.N;
            input.SubmissionId = Guid.NewGuid();
            input.TaxDate = today;
        }
        if (input.CompanyN != company.N || input.Lines.Count > 100) return null;
        var page = new StandaloneForm(input, today)
        {
            IssuerName = company.SiteName,
            Methods = await db.PaymentMethods.Where(m => m.IsActive).OrderBy(m => m.N)
                .Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct)
        };
        if (initial) return page;
        var ids = input.Lines.Where(l => l.ProductN.HasValue).Select(l => l.ProductN!.Value).Distinct().ToArray();
        if (ids.Length > 0) page.Products = await CatalogProductsAsync(null, ids, null, company.N, ct);
        var partner = await RecipientAsync(company.N, input.RecipientN, ct);
        var billing = partner?.Company ?? partner;
        if (partner != null && billing != null)
        {
            page.Selected = partner.Code + " · " + partner.SiteName;
            page.Recipient = InvoiceParty.From(billing);
        }
        var (totals, error) = StandaloneInvoiceRules.Calculate(input.Lines, page.Products);
        if (input.SubmissionId == Guid.Empty) page.Error = "Отворете нова фактура и прегледайте данните.";
        else if (partner == null || billing == null) page.Error = "Изберете активен получател от „Контрагенти“.";
        else if (input.TaxDate is not DateOnly day || day > today || day == default)
            page.Error = "Въведете дата на данъчното събитие до датата на издаване.";
        else if (input.DueOn < today) page.Error = "Падежът не може да предхожда издаването.";
        else if (totals == null) page.Error = error;
        else
        {
            var method = page.Methods.FirstOrDefault(m => m.N == input.MethodN);
            var draft = new StandalonePreview
            {
                CompanyN = company.N, Issuer = InvoiceParty.From(company), InvoiceDate = today,
                Recipient = page.Recipient, RecipientN = partner.N, BillingPartnerN = billing.N,
                RecipientSnapshot = WarehousePostingService.Snapshot(billing, partner),
                EventDate = day, DueOn = input.DueOn, MethodN = method?.N, PaymentMethod = method?.Name,
                LastNumber = await LastInvoiceNumberAsync(company.N, ct), Totals = totals
            };
            page.Error = InvoiceIssuance.BlockReason(draft);
            if (page.Error == null) page.Preview = draft;
        }
        return page;
    }

    private IQueryable<Invoice> StandaloneSales(int companyN, bool includeCancelled = false) =>
        db.Invoices.AsNoTracking().Where(i => i.CompanyN == companyN && i.Standalone != null &&
            i.InvoiceTypeN == InvoiceType.Sale && i.InvoiceNumberN == InvoiceNumber.Issued &&
            i.Direction == DocumentDirection.Outgoing && (i.Status == "Issued" || includeCancelled && i.Status == "Cancelled"));

    internal async Task<StandalonePreview?> StandaloneAsync(int companyN, int n, CancellationToken ct,
        bool includeCancelled = false)
    {
        var invoice = await StandaloneSales(companyN, includeCancelled).Where(i => i.N == n)
            .Include(i => i.Items).Include(i => i.Standalone!).ThenInclude(s => s.Receipt)
            .AsSplitQuery().SingleOrDefaultAsync(ct);
        if (invoice?.Standalone is not { } sale) return null;
        // Only populate the untracked preview. Payment identifiers and authors stay on the original entries.
        var ledger = sale.LedgerN ?? sale.InvoiceN;
        sale.Payments = await db.StandalonePayments.AsNoTracking()
            .Where(p => (p.StandaloneInvoice.LedgerN ?? p.InvoiceN) == ledger).ToListAsync(ct);
        return StandaloneInvoiceRules.Read(invoice);
    }

    public async Task<HandoverForm?> HandoverAsync(int n, int? storeN, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N ||
            await StandaloneAsync(company.N, n, ct) is not { } invoice) return null;
        var stores = await Stores(company.N).Where(s => s.N != company.N)
            .OrderByDescending(s => s.StoreType == StoreType.Shop).ThenBy(s => s.Partner.SiteName)
            .Select(s => new WarehouseOption(s.N, s.Partner.SiteName)).ToListAsync(ct);
        storeN ??= stores.FirstOrDefault()?.N;
        var form = new HandoverForm(invoice, stores, storeN);
        if (invoice.Handover != null) form.Error = "Всички стоки по фактурата вече са предадени.";
        else if (invoice.Goods == 0) form.Error = "Фактурата съдържа само услуги.";
        else if (!stores.Any(s => s.N == storeN)) form.Error = "Изберете активен склад на собствената фирма.";
        return form;
    }
}
