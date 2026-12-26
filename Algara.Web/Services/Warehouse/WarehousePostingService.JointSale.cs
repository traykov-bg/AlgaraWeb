using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    // Keep an existing order's customer, account and payment terms intact. Only the
    // new documents share the chosen buyer. A null selection means the retail register.
    private async Task<Partner> SetSaleBuyerAsync(Document receipt, int companyN, int? selected, CancellationToken ct)
    {
        var buyer = selected == null
            ? await RetailPartnerRegistry.ResolveAsync(db, ct) ?? throw new Rejected(InquiryOrderCustomer.ConfigureRetail)
            : await new SalesQueries(db, clock).Customers(companyN).AsNoTracking()
                .Include(p => p.Company).SingleOrDefaultAsync(p => p.N == selected, ct)
                ?? throw new Rejected("Изберете активен клиент от „Контрагенти“.");
        receipt.PartnerN = buyer.N;
        receipt.PartnerSnapshot = Snapshot(buyer.Company ?? buyer, buyer);
        return buyer;
    }

    private async Task<Draft> PrepareCompanionAsync(Draft draft, Partner company, int? methodN, CancellationToken ct)
    {
        var queries = new SalesQueries(db, clock);
        var d = draft.Document;
        if (await RetailPartnerRegistry.Assigned(db).AnyAsync(r => r.N == d.PartnerN, ct))
        {
            var (report, error) = await queries.SingleReportAsync(d, draft.Order, ct);
            return draft with { SingleReport = report ?? throw new Rejected(error ?? Stale) };
        }

        var invoice = await queries.JointInvoiceAsync(company, d, draft.Order, methodN, ct)
            ?? throw new Rejected("Проверете получателя и очаквания начин на плащане за фактурата.");
        // The operator confirms any missing advance on the two-document preview.
        if (InvoiceIssuance.BlockReason(invoice, reviewingAdvance: true) is { } reason) throw new Rejected(reason);
        if (invoice.InvoiceDate != d.DocumentDate || invoice.Totals.Lines.Count != d.Items.Count)
            throw new Rejected(Stale);
        return draft with { PairedInvoice = invoice };
    }

    private async Task AddSaleCompanionAsync(Draft draft, Posting p, CancellationToken ct)
    {
        // Obtain the generated keys under the same warehouse lock and transaction.
        // Each draft line references its actual receipt item, even for identical goods.
        await SaveAndVerifyDocumentsAsync(ct);
        var d = draft.Document;
        if (draft.PairedInvoice is { } invoice)
        {
            var bound = invoice with { Receipt = invoice.Receipt with { N = d.N, Number = d.Number, OrderN = d.OrderN!.Value } };
            await AddInvoiceAsync(bound, d.SubmissionId, p, ct);
        }
        else if (draft.SingleReport is { } data)
        {
            var number = await AllocateReportNumberAsync(p.Company.N, ct);
            SalesReport report;
            try
            {
                report = SalesReportRules.CreateSingle(data, d, p.Company, d.SubmissionId, number,
                    p.ActorId, p.ActorName, p.Now);
            }
            catch (InvalidOperationException) { throw new Rejected(Stale); }
            db.SalesReports.Add(report);
        }
        else throw new Rejected(Stale);
    }
}
