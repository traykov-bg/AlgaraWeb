using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private IQueryable<InvoiceDetail> Debits(int companyN) =>
        db.InvoiceDebitNotes.AsNoTracking().Where(d => d.CompanyN == companyN &&
            d.Invoice.InvoiceTypeN == InvoiceType.Debit && d.Invoice.Status == "Issued" &&
            d.Invoice.Direction == DocumentDirection.Outgoing && d.SourceInvoice!.Direction == DocumentDirection.Outgoing &&
            d.SourceInvoice.InvoiceTypeN == InvoiceType.Sale);

    public async Task<List<DebitLink>> DebitLinksAsync(int sourceInvoiceN, int? receiptN, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return [];
        return await Debits(company.N).Where(d => d.SourceInvoiceN == sourceInvoiceN &&
                (!receiptN.HasValue || d.DocumentN == receiptN))
            .OrderByDescending(d => d.InvoiceN)
            .Select(d => new DebitLink(d.InvoiceN, d.Invoice.Number, d.Invoice.InvoiceDate, d.Invoice.TotalAmount,
                d.OrderN, d.DocumentN, d.DocumentNumber)).ToListAsync(ct);
    }

    private async Task<List<DebitPart>> DebitPartsAsync(Invoice source, CancellationToken ct)
    {
        if (source.Standalone is { } own)
        {
            if (source.Receipts.Count != 0) return [];
            var ledger = own.LedgerN ?? source.N;
            var paid = await db.StandalonePayments.Where(p => (p.StandaloneInvoice.LedgerN ?? p.InvoiceN) == ledger)
                .SumAsync(p => p.Amount, ct);
            return [new(null, null, null, source.TotalAmount, 0m, own.DebitedAmount, paid)];
        }
        var records = await (from r in db.ActiveInvoiceReceipts
                             join o in db.Orders on r.OrderN equals o.N
                             where r.InvoiceN == source.N && r.Document.OrderN == o.N &&
                                r.Document.Store.Partner.CompanyPartnerN == source.CompanyN &&
                                r.Document.DocumentTypeN == DocumentType.Receipt &&
                                r.Document.Direction == DocumentDirection.Outgoing &&
                                (o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Shipped)
                             orderby r.DocumentN
                             select new DebitPart(r.DocumentN, r.Number, r.OrderN, o.TotalAmount,
                                 o.CreditedAmount, o.DebitedAmount, o.Payments.Sum(p => p.Amount))).ToListAsync(ct);
        return records.Count == source.Receipts.Count ? records : [];
    }

    public async Task<DebitNoteForm?> IssuedDebitNoteAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var link = await db.InvoiceDetails.AsNoTracking().Where(d => d.InvoiceN == n && d.CompanyN == company.N &&
                d.InvoiceTypeN == InvoiceType.Debit && d.Invoice.InvoiceTypeN == InvoiceType.Debit &&
                (d.Invoice.Status == "Issued" || d.Invoice.Status == "Cancelled") &&
                d.Invoice.Direction == DocumentDirection.Outgoing && d.SourceInvoice!.Direction == DocumentDirection.Outgoing &&
                d.SourceInvoice.InvoiceTypeN == InvoiceType.Sale)
            .Include(d => d.Invoice).ThenInclude(i => i.Items).ThenInclude(l => l.Details)
            .Include(d => d.SourceInvoice!).ThenInclude(i => i.Standalone)
            .Include(d => d.SourceInvoice!).ThenInclude(i => i.Receipts)
            .AsSplitQuery().SingleOrDefaultAsync(ct);
        if (link?.SourceInvoice == null) return null;
        var note = DebitNoteRules.Read(link.Invoice);
        var parts = await DebitPartsAsync(link.SourceInvoice, ct);
        return new DebitNoteForm
        {
            Input = new() { CompanyN = company.N, SourceInvoiceN = note.SourceInvoiceN, ReceiptN = note.ReceiptN },
            Preview = note, Today = PaymentRules.Today(clock), SourceNumber = note.SourceNumber,
            SourceDate = note.SourceDate, SourceTotal = link.SourceInvoice.TotalAmount, Recipient = note.Recipient.Name,
            Parts = parts, Selected = parts.SingleOrDefault(p => p.ReceiptN == note.ReceiptN),
            Debits = await DebitLinksAsync(note.SourceInvoiceN, note.ReceiptN, ct)
        };
    }

    public async Task<DebitNoteForm?> DebitFormAsync(DebitNoteInput input, bool initial, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N ||
            !initial && input.CompanyN != company.N) return null;
        var source = await IssuedBy(company.N, InvoiceType.Sale)
            .Where(i => i.N == input.SourceInvoiceN && i.InvoiceNumberN == InvoiceNumber.Issued)
            .Include(i => i.Items.Where(l => l.LineType == InvoiceLineType.Sale))
            .Include(i => i.Receipts).Include(i => i.Standalone)
            .AsSplitQuery().SingleOrDefaultAsync(ct);
        if (source == null || source.Items.Count == 0) return null;
        var parts = await DebitPartsAsync(source, ct);
        if (parts.Count == 0) return null;

        var today = PaymentRules.Today(clock);
        if (initial)
        {
            input.SubmissionId = Guid.NewGuid();
            input.CompanyN = company.N;
            input.TaxDate = today;
            input.MethodN = source.PayType;
        }
        if (parts.Count == 1) input.ReceiptN ??= parts[0].ReceiptN;
        var recipient = JsonSerializer.Deserialize<InvoiceParty>(source.PartnerSnapshot)!;
        var page = new DebitNoteForm
        {
            Input = input, Parts = parts, SourceDate = source.InvoiceDate, SourceNumber = source.Number,
            SourceTotal = source.TotalAmount, Today = today, Recipient = recipient.Name, MinTaxDate = source.InvoiceDate,
            IsExternal = await db.ExternalSaleFiles.AnyAsync(f => f.InvoiceN == source.N, ct),
            LastNumber = await LastInvoiceNumberAsync(company.N, ct),
            Methods = await db.PaymentMethods.Where(m => m.IsActive).OrderBy(m => m.N)
                .Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct)
        };
        if (initial && parts.Count > 1 && input.ReceiptN == null) return page;
        var part = parts.SingleOrDefault(p => p.ReceiptN == input.ReceiptN);
        if (part == null) return null;
        page.Selected = part;
        page.Debits = await DebitLinksAsync(source.N, part.ReceiptN, ct);
        var prior = await Debits(company.N).Where(d => d.SourceInvoiceN == source.N && d.DocumentN == part.ReceiptN)
            .SelectMany(d => d.Invoice.Items)
            .Where(l => l.LineType == InvoiceLineType.Debit || l.LineType == InvoiceLineType.AdditionalService)
            .OrderBy(l => l.N).ToListAsync(ct);
        page.PreviousServices = prior.Where(l => l.LineType == InvoiceLineType.AdditionalService).Select(l => l.Name).ToArray();
        if (prior.Count > 0)
        {
            var latest = await Debits(company.N).Where(d => d.SourceInvoiceN == source.N && d.DocumentN == part.ReceiptN)
                .MaxAsync(d => d.Invoice.TaxDate, ct);
            if (latest > page.MinTaxDate) page.MinTaxDate = latest;
        }
        if (page.Debits.Sum(d => d.Total) != part.Debited || prior.Sum(l => l.TotalAmount) != part.Debited)
            page.Blocked = "Увеличенията се различават от записаните известия. Проверете свързаните документи.";

        var items = source.Items.Where(i => parts.Count == 1 || i.ReceiptDocumentN == part.ReceiptN).OrderBy(i => i.N).ToList();
        if (items.Count == 0 || items.Any(i => i.VatRate != 20m) ||
            prior.Any(l => l.SourceInvoiceItemN != null && !items.Any(i => i.N == l.SourceInvoiceItemN))) return null;

        // Remaining quantity and value include all actual returns and reductions, even those
        // still waiting for a credit note. Credits already reflected by the invoice count once.
        if (part.ReceiptN is int receiptN)
        {
            var receipt = await Documents(company.N).Include(d => d.Items).SingleAsync(d => d.N == receiptN, ct);
            var remaining = (await OptionsAsync(receipt, ct)).ToDictionary(o => o.N);
            var original = receipt.Items.ToDictionary(l => l.N);
            foreach (var item in items)
            {
                if (item.DocumentItemN is not int id || !original.TryGetValue(id, out var line)) return null;
                var rest = remaining.GetValueOrDefault(id);
                var qty = rest?.Quantity ?? 0;
                if (qty > item.Quantity || line.IsService != item.IsService) return null;
                page.Lines.Add(new(item.N, item.Name, item.Specification, item.Unit, item.IsService,
                    qty, line.Units - qty, rest?.Amount ?? 0m)
                    { ProductN = item.ProductN, VariantN = item.VariantN, Sku = item.Sku });
            }
        }
        else
        {
            var extras = prior.ToLookup(l => l.SourceInvoiceItemN);
            page.Lines = items.Select(l => new DebitSourceLine(l.N, l.Name, l.Specification, l.Unit,
                l.IsService, l.Quantity, 0, l.TotalAmount + extras[l.N].Sum(d => d.TotalAmount))
                { ProductN = l.ProductN, VariantN = l.VariantN, Sku = l.Sku }).ToList();
        }

        if (page.Lines.All(l => l.Quantity == 0))
            page.Blocked = "Всички редове са върнати или изцяло кредитирани. Няма редове за увеличение.";
        if (page.MinTaxDate > today)
            page.Blocked = "Проверете датите на фактурата и свързаните известия.";
        if (page.LastNumber is null or < 0 or >= InvoiceNumber.MaxIssuedNumber)
            page.Blocked = "Проверете фирмената номерация на издадените фактури и известия.";
        if (initial || page.Blocked != null) return page;
        var method = page.Methods.FirstOrDefault(m => m.N == input.MethodN);
        if (input.SubmissionId == Guid.Empty) page.Error = "Започнете ново дебитно известие.";
        else if (input.TaxDate is not DateOnly date || date < page.MinTaxDate || date > today)
            page.Error = $"Посочете дата на основанието между {page.MinTaxDate:dd.MM.yyyy} и {today:dd.MM.yyyy} г.";
        else if (input.Reason?.Trim() is not { Length: > 0 and <= 250 } reason ||
            reason.Any(c => char.IsControl(c) && c is not ('\n' or '\r')))
            page.Error = "Посочете основание за увеличението до 250 знака.";
        else if (method == null) page.Error = "Изберете активен начин на плащане.";
        else
        {
            var (rows, error) = DebitNoteRules.Calculate(page.Lines, input.Lines, part.Total);
            page.Error = error;
            if (error == null)
                page.Preview = new(company.N, source.PartnerN, JsonSerializer.Deserialize<InvoiceParty>(source.IssuerSnapshot)!,
                    recipient, source.N, source.Number, source.InvoiceDate, part.ReceiptN, part.ReceiptNumber,
                    part.OrderN, today, date, reason, method.N, method.Name, rows,
                    rows.Sum(r => r.Net), rows.Sum(r => r.Vat), rows.Sum(r => r.Total), part.Due);
        }
        return page;
    }
}
