using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private IQueryable<Invoice> IssuedBy(int companyN, int type) =>
        db.Invoices.AsNoTracking().Where(i => i.CompanyN == companyN && i.InvoiceTypeN == type &&
            i.Direction == DocumentDirection.Outgoing && i.Status == "Issued");

    public async Task<(CreditNotePreview? Internal, ExternalCreditNotePage? External)> IssuedCreditNoteAsync(
        int n, CancellationToken ct, bool forPrint = false)
    {
        if (await CompanyAsync(ct) is not { } company) return default;
        var saved = await IssuedBy(company.N, InvoiceType.Credit).Include(i => i.CreditNote)
            .Where(i => i.N == n && i.CreditNote != null && i.CreditNote.SourceInvoice.CompanyN == company.N)
            .Select(i => new { Invoice = i, FileName = i.CreditNote!.ExternalFile!.FileName })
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
            .Include(i => i.Deductions)
            .AsSplitQuery().SingleOrDefaultAsync(i => i.Receipts.Any(r => r.DocumentN == credit.SourceDocumentN &&
                r.OrderN == orderN && r.Document.StoreN == credit.StoreN), ct);
        if (source == null) return (null, "По стоковата разписка няма издадена фактура.");
        var receipt = source.Receipts.Single(r => r.DocumentN == credit.SourceDocumentN);
        if (documentN.HasValue && JsonSerializer.Deserialize<string[]>(receipt.CreditNumbers)!.Contains(credit.Number))
            return (null, "Намалението по тази разписка вече е включено във фактурата.");
        var row = credit.Items.Single();
        var item = source.Items.SingleOrDefault(i => i.DocumentItemN == row.SourceDocumentItemN);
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
        if (await db.InvoiceCreditNotes.AnyAsync(c => c.RefundN == id, ct))
            return (null, "По това връщане вече е издадено известие.");
        var source = await IssuedBy(companyN, InvoiceType.Advance).Include(i => i.Advance).ThenInclude(a => a!.Payment)
            .SingleOrDefaultAsync(i => i.Advance != null && i.Advance.PaymentN == paymentN &&
                i.Advance.OrderN == refund.OrderN, ct);
        if (source?.Advance is not { } advance || advance.VatRate != 20 ||
            advance.Payment.Kind != PaymentEntryKind.Receipt || advance.Payment.OrderN != refund.OrderN ||
            advance.Payment.Amount != source.TotalAmount || refund.RecordedAtUtc < source.CreatedAtUtc)
            return (null, InvalidOrigin);
        if (await db.InvoiceAdvanceDeductions.AnyAsync(d => d.AdvanceInvoiceN == source.N, ct))
            return (null, "Авансът вече е приспаднат. Проверете фактурата по разписката.");
        var movements = db.OrderPayments.Where(p => p.OrderN == refund.OrderN);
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
            .Select(c => new { c.SourceInvoiceItemN, c.Quantity, c.Invoice.NetAmount, c.Invoice.VatAmount,
                c.Invoice.TotalAmount, c.Invoice.Status, c.Invoice.CompanyN, c.Invoice.InvoiceTypeN }).ToListAsync(ct);
        if (prior.Any(c => c.InvoiceTypeN != InvoiceType.Credit || c.CompanyN != source.CompanyN || c.Status != "Issued"))
            return (null, InvalidOrigin);
        var remaining = new CreditNoteRules.Balance(source.NetAmount + prior.Sum(c => c.NetAmount),
            source.VatAmount + prior.Sum(c => c.VatAmount), source.TotalAmount + prior.Sum(c => c.TotalAmount));
        var line = remaining;
        if (item != null)
        {
            var used = prior.Where(c => c.SourceInvoiceItemN == item.N).ToList();
            if (quantity > item.Quantity - used.Sum(c => c.Quantity)) return (null, InvalidOrigin);
            line = new(item.NetAmount + used.Sum(c => c.NetAmount), item.VatAmount + used.Sum(c => c.VatAmount),
                item.TotalAmount + used.Sum(c => c.TotalAmount));
        }
        var part = receipt?.DocumentDate == null ? null : CreditNoteRules.ReceiptBalance(source, receipt.DocumentN,
            prior.Select(c => (c.SourceInvoiceItemN, new CreditNoteRules.Balance(c.NetAmount, c.VatAmount, c.TotalAmount))));
        var totals = CreditNoteRules.Calculate(amount, line, remaining, part);
        if (totals == null) return (null, part == null
            ? "Намалението надвишава остатъка по реда или фактурата. Проверете авансите и ДДС."
            : "Намалението надвишава остатъка по реда или разписката от общата фактура. Проверете авансите и ДДС.");
        return (new CreditNotePreview(source.CompanyN, source.PartnerN,
            JsonSerializer.Deserialize<InvoiceParty>(source.IssuerSnapshot)!,
            JsonSerializer.Deserialize<InvoiceParty>(source.PartnerSnapshot)!,
            orderN, source.N, source.Number, source.InvoiceDate, documentN, documentNumber, item?.N, refundN,
            today, date, reason, item?.Name ?? source.Advance!.Name, item?.Specification, item?.Unit ?? "бр.",
            quantity, 20, totals.Net, totals.Vat, totals.Total, source.PayType, source.PaymentMethod), null);
    }
}
