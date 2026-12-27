using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private IQueryable<Invoice> IssuedBy(int companyN, int type, bool includeCancelled = false) =>
        db.Invoices.AsNoTracking().Where(i => i.CompanyN == companyN && i.InvoiceTypeN == type &&
            i.Direction == DocumentDirection.Outgoing && (i.Status == "Issued" || includeCancelled && i.Status == "Cancelled"));

    public async Task<(CreditNotePreview? Internal, ExternalCreditNotePage? External)> IssuedCreditNoteAsync(
        int n, CancellationToken ct, bool forPrint = false)
    {
        if (await CompanyAsync(ct) is not { } company) return default;
        var saved = await IssuedBy(company.N, InvoiceType.Credit, includeCancelled: true)
            .Include(i => i.Details).Include(i => i.Items)
            .Where(i => i.N == n && i.Details != null && i.Details.SourceInvoice!.CompanyN == company.N &&
                i.Details.SourceInvoice.Direction == DocumentDirection.Outgoing)
            .Select(i => new { Invoice = i, FileName = i.Details!.CreditFile!.FileName })
            .SingleOrDefaultAsync(ct);
        if (saved == null) return default;
        var note = CreditNoteRules.Read(saved.Invoice);
        if (saved.FileName == null) return (note, null);
        // Never reconstruct an original in the internal template, including a paired receipt print.
        if (forPrint) return default;
        return (null, await ExternalNotePageAsync(note, await LastInvoiceNumberAsync(company.N, ct) ?? 0,
            ct, n, saved.FileName, saved.Invoice.CreatedAtUtc));
    }

    private const string InvalidOrigin = "Проверете източника на корекцията и първоначалната фактура.";

    public async Task<(CreditNotePreview? Page, string? Error)> CreditNoteAsync(
        int? documentN, long? refundN, CancellationToken ct, Document? paired = null, bool external = false)
    {
        if ((documentN.HasValue ? 1 : 0) + (refundN.HasValue ? 1 : 0) + (paired != null ? 1 : 0) != 1 ||
            await CompanyAsync(ct) is not { } company || await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N)
            return (null, InvalidOrigin);
        if (!external && await LastInvoiceNumberAsync(company.N, ct) is null or < 0 or >= InvoiceNumber.MaxIssuedNumber)
            return (null, "Проверете фирмената номерация на фактурите в „Служебни регистри“.");
        if (refundN is long id) return await RefundedAdvanceAsync(company.N, id, ct);

        var credit = paired ?? await Documents(company.N).Include(d => d.Items)
            .SingleOrDefaultAsync(d => d.N == documentN, ct);
        if (credit == null || credit.DocumentTypeN != DocumentType.Credit || credit.Direction != DocumentDirection.Outgoing ||
            credit.SourceDocumentN == null || credit.OrderN is not int orderN || credit.Items.Count != 1 ||
            string.IsNullOrWhiteSpace(credit.Note)) return (null, InvalidOrigin);
        if (credit.TotalAmount <= 0) return (null, "По разписката няма намаление на стойността за фактуриране.");
        if (documentN.HasValue && await db.InvoiceCreditNotes.AnyAsync(c => c.DocumentN == documentN, ct))
            return (null, "По тази кредитна разписка вече е издадено известие.");

        var source = await IssuedBy(company.N, InvoiceType.Sale).Include(i => i.Receipts).Include(i => i.Items)
            .AsSplitQuery().SingleOrDefaultAsync(i => i.Receipts.Any(r => r.DocumentN == credit.SourceDocumentN &&
                r.OrderN == orderN && r.Document.StoreN == credit.StoreN && r.Document.Direction == DocumentDirection.Outgoing &&
                r.Document.DocumentTypeN == DocumentType.Receipt), ct);
        if (source == null) return (null, "По стоковата разписка няма издадена фактура.");
        var receipt = source.Receipts.Single(r => r.DocumentN == credit.SourceDocumentN);
        if (documentN.HasValue && JsonSerializer.Deserialize<string[]>(receipt.CreditNumbers)!.Contains(credit.Number))
            return (null, "Намалението по тази разписка вече е включено във фактурата.");
        var row = credit.Items.Single();
        var item = source.Items.SingleOrDefault(i => i.LineType == InvoiceLineType.Sale &&
            i.DocumentItemN == row.SourceDocumentItemN);
        if (source.Receipts.Count > 1 && (receipt.DocumentDate == null || item?.ReceiptDocumentN != receipt.DocumentN) ||
            item == null || item.VatRate != 20 || row.VatRate != item.VatRate || row.SaleLineTotal != credit.TotalAmount ||
            row.Quantity <= 0 || !row.ValueOnly && item.IsService) return (null, InvalidOrigin);
        return await ReviewCreditAsync(source, orderN, credit.DocumentDate, credit.TotalAmount, credit.Note,
            item, row.ValueOnly ? 0 : row.Quantity, documentN, paired == null ? credit.Number : null, null, ct, receipt);
    }

    private async Task<(CreditNotePreview?, string?)> RefundedAdvanceAsync(int companyN, long id, CancellationToken ct)
    {
        var refund = await db.OrderPayments.AsNoTracking().SingleOrDefaultAsync(p => p.N == id &&
            p.Kind == PaymentEntryKind.Refund && p.Amount < 0, ct);
        if (refund?.ReversesN is not long paymentN) return (null, InvalidOrigin);
        if (await db.InvoiceCreditNotes.AnyAsync(c => c.PaymentN == id, ct))
            return (null, "По това връщане вече е издадено известие.");
        var source = await IssuedBy(companyN, InvoiceType.Advance).Include(i => i.Items)
            .Include(i => i.Details).ThenInclude(a => a!.Payment)
            .SingleOrDefaultAsync(i => i.Details != null && i.Details.PaymentN == paymentN &&
                i.Details.OrderN == refund.OrderN, ct);
        if (source?.Details?.Payment is not { } payment ||
            source.Items is not [{ LineType: InvoiceLineType.Advance, VatRate: 20 }] ||
            payment.Kind != PaymentEntryKind.Receipt || payment.OrderN != refund.OrderN ||
            payment.Amount != source.TotalAmount || refund.RecordedAtUtc < source.CreatedAtUtc)
            return (null, InvalidOrigin);
        var advanceItemN = source.Items.Single().N;
        if (await db.InvoiceAdvanceDeductions.AnyAsync(d => d.SourceInvoiceItemN == advanceItemN, ct))
            return (null, "Авансът вече е приспаднат. Проверете фактурата по разписката.");
        var movements = EffectiveOrderPayments().Where(p => p.OrderN == refund.OrderN);
        var reversals = movements.Where(p => p.ReversesN == paymentN);
        if (await AllocationConflictAsync(refund.OrderN, true, ct) ||
            await reversals.AnyAsync(p => p.Kind != PaymentEntryKind.Refund || p.Amount >= 0, ct) ||
            await movements.AnyAsync(p => reversals.Any(r => r.N == p.ReversesN), ct) ||
            -await reversals.SumAsync(p => p.Amount, ct) > source.TotalAmount)
            return (null, "Има корекция, прехвърляне или сума над аванса. Проверете записите в „Плащания“.");
        // The ledger memo is for staff and can contain internal payment details.
        var reason = (-refund.Amount == source.TotalAmount ? "Връщане" : "Частично връщане") +
            $" на аванс по поръчка №{refund.OrderN}";
        return await ReviewCreditAsync(source, refund.OrderN, refund.PaidOn, -refund.Amount, reason,
            null, 0, null, null, id, ct);
    }

    private async Task<(CreditNotePreview?, string?)> ReviewCreditAsync(Invoice source, int orderN, DateOnly date,
        decimal amount, string reason, InvoiceItem? item, int quantity, int? documentN, string? documentNumber,
        long? refundN, CancellationToken ct, InvoiceReceipt? receipt = null)
    {
        var today = PaymentRules.Today(clock);
        if (date < (receipt?.DocumentDate ?? source.TaxDate) || date > today || source.InvoiceDate > today || reason.Length > 1000 ||
            source.PayType is null or <= 0 || string.IsNullOrWhiteSpace(source.PaymentMethod)) return (null, InvalidOrigin);

        var prior = await db.InvoiceCreditNotes.Where(c => c.SourceInvoiceN == source.N)
            .SelectMany(c => c.Invoice.Items, (c, l) => new
            {
                l.SourceInvoiceItemN, l.Quantity, l.LineType, l.NetAmount, l.VatAmount, l.TotalAmount,
                c.Invoice.Status, c.Invoice.CompanyN, c.Invoice.InvoiceTypeN, c.Invoice.Direction
            }).ToListAsync(ct);
        if (prior.Any(c => c.InvoiceTypeN != InvoiceType.Credit || c.LineType != InvoiceLineType.Credit ||
            c.CompanyN != source.CompanyN || c.Direction != DocumentDirection.Outgoing || c.Status != "Issued"))
            return (null, InvalidOrigin);
        if (item != null && quantity > item.Quantity - prior.Where(c => c.SourceInvoiceItemN == item.N).Sum(c => c.Quantity))
            return (null, InvalidOrigin);
        CreditNoteRules.Increase[] increases = receipt == null ? [] : await Debits(source.CompanyN)
            .Where(d => d.SourceInvoiceN == source.N)
            .SelectMany(d => d.Invoice.Items.Where(l => l.LineType == InvoiceLineType.Debit ||
                l.LineType == InvoiceLineType.AdditionalService), (d, l) => new CreditNoteRules.Increase(d.DocumentN, l.SourceInvoiceItemN,
                new CreditNoteRules.Balance(l.NetAmount, l.VatAmount, l.TotalAmount))).ToArrayAsync(ct);
        var totals = CreditNoteRules.CalculateForSource(amount, source, receipt, item,
            prior.Select(c => (c.SourceInvoiceItemN, new CreditNoteRules.Balance(c.NetAmount, c.VatAmount, c.TotalAmount)))
                .ToArray(), increases);
        if (totals == null) return (null, receipt?.DocumentDate == null
            ? "Намалението надвишава остатъка по реда или фактурата. Проверете авансите и ДДС."
            : "Намалението надвишава остатъка по реда или разписката от общата фактура. Проверете авансите и ДДС.");
        var line = item ?? source.Items.Single();
        return (new CreditNotePreview(source.CompanyN, source.PartnerN,
            JsonSerializer.Deserialize<InvoiceParty>(source.IssuerSnapshot)!,
            JsonSerializer.Deserialize<InvoiceParty>(source.PartnerSnapshot)!,
            orderN, source.N, source.Number, source.InvoiceDate, documentN, documentNumber, item?.N, refundN,
            today, date, reason, line.Name, line.Specification, line.Unit,
            quantity, 20, totals.Net, totals.Vat, totals.Total, source.PayType, source.PaymentMethod)
        {
            AdvanceItemN = refundN.HasValue ? line.N : null,
            ProductN = line.ProductN, VariantN = line.VariantN, Sku = line.Sku, IsService = refundN.HasValue || line.IsService
        }, null);
    }
}
