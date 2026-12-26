using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> IssueProformaAsync(ProformaInput input, string fingerprint,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(input.CompanyN, actor, ct, async p =>
        {
            if (input.SubmissionId == Guid.Empty) throw new Rejected(Stale);
            var prior = await db.Invoices.AsNoTracking().Include(i => i.History)
                .SingleOrDefaultAsync(i => i.SubmissionId == input.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.CompanyN != p.Company.N || prior.ActorId != p.ActorId ||
                    prior.InvoiceTypeN != InvoiceType.Proforma || prior.InvoiceNumberN != InvoiceNumber.Proforma ||
                    !prior.History.Any(h => h.Action == "ProformaIssued" && h.Details != null &&
                        JsonSerializer.Deserialize<IssueAudit>(h.Details)?.Fingerprint == fingerprint))
                    throw new Rejected(Reused);
                return prior;
            }

            var form = await new SalesQueries(db, clock).ProformaFormAsync(input, false, ct);
            var draft = form?.Preview ?? throw new Rejected(form?.Error ?? Stale);
            if (draft.InvoiceDate != p.Today || InvoiceIssuance.Fingerprint(draft) != fingerprint)
                throw new Rejected(Stale);
            return await AddInvoiceAsync(draft, input.SubmissionId, p, ct);
        }, i => i.N, orders: true, payment: false, salePermission: PermissionCatalog.Orders.ChangeStatus);
}
