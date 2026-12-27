using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    internal Task<bool> InvoiceNumberTakenAsync(int companyN, string number, CancellationToken ct) =>
        db.Invoices.AnyAsync(i => i.CompanyN == companyN &&
            i.Direction == DocumentDirection.Outgoing && i.InvoiceNumberN == InvoiceNumber.Issued && i.Number == number, ct);

    public async Task<bool> IsExternalAdvanceSourceAsync(long paymentN, CancellationToken ct) =>
        await CompanyAsync(ct) is { } company && await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N &&
        await ExternalAdvanceCandidates(company.N).AnyAsync(p => p.N == paymentN, ct);

    public async Task<ExternalAdvancePage?> ExternalAdvanceAsync(long paymentN, int? recipientN,
        string? recipientSearch, int? methodN, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var payment = await ExternalAdvanceCandidates(company.N).AsNoTracking().Include(p => p.Order)
            .SingleOrDefaultAsync(p => p.N == paymentN, ct);
        if (payment == null) return null;

        var receipt = await Documents(company.N).Where(d => d.OrderN == payment.OrderN &&
                d.DocumentTypeN == DocumentType.Receipt)
            .Select(d => new { d.N, d.Number, d.DocumentDate, d.PayType }).SingleOrDefaultAsync(ct);
        var prior = await InvoicedAdvancesAsync(company.N, [payment.OrderN], ct);
        var draft = await BuildAdvanceAsync(company, payment, prior, recipientN, recipientSearch, ct);
        if (draft == null) return null;
        var latest = receipt != null && receipt.DocumentDate < draft.InvoiceDate ? receipt.DocumentDate : draft.InvoiceDate;
        if (methodN is > 0 && !await db.PaymentMethods.AnyAsync(m => m.N == methodN && m.IsActive, ct))
            methodN = null;
        return new(draft, receipt?.N, receipt?.Number, latest, payment.Order.AmountDue,
            prior.Sum(a => a.Deduction.RemainingTotal), methodN is > 0 ? methodN : receipt?.PayType);
    }

    // Load the bytes only on the dedicated, authorized original document route.
    public async Task<(string FileName, byte[] Contents)?> ExternalOriginalAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var issued = IssuedAdvances(company.N);
        var originals = db.ExternalAdvanceFiles.Where(f => f.InvoiceN == n &&
                issued.Any(a => a.InvoiceN == f.InvoiceN))
            .Select(f => new { f.FileName, f.Contents });
        var sales = IssuedBy(company.N, InvoiceType.Sale);
        var notes = IssuedBy(company.N, InvoiceType.Credit);
        var file = await originals.Concat(db.ExternalSaleFiles.Where(f => f.InvoiceN == n &&
                f.Receipt.Document.Store.Partner.CompanyPartnerN == company.N &&
                sales.Any(i => i.N == f.InvoiceN))
            .Select(f => new { f.FileName, f.Contents }))
            .Concat(db.ExternalCreditNoteFiles.Where(f => f.InvoiceN == n &&
                notes.Any(i => i.N == f.InvoiceN) && f.Details.SourceInvoice!.CompanyN == company.N &&
                (f.Details.Document == null || f.Details.Document.Store.Partner.CompanyPartnerN == company.N))
            .Select(f => new { f.FileName, f.Contents })).SingleOrDefaultAsync(ct);
        return file == null ? null : (file.FileName, file.Contents);
    }
}
