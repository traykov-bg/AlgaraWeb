using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> CloseSalesReportAsync(SalesReportRequest request,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<SalesReport>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty || request.Period.Day != 1)
                throw new Rejected(Stale);
            var prior = await db.SalesReports.AsNoTracking().Include(r => r.Invoice)
                .SingleOrDefaultAsync(r => !r.IsSingle && r.CompanyN == p.Company.N && r.Period == request.Period, ct);
            if (prior != null)
            {
                if (prior.Invoice.SubmissionId != request.SubmissionId)
                    throw new Rejected("Месецът вече е приключен. Показан е запазеният отчет.");
                var copy = SalesReportRules.Read(prior.Snapshot);
                if (prior.Invoice.ActorId != p.ActorId || prior.Fingerprint != request.Version ||
                    !copy.Omitted.SequenceEqual(request.Omitted.Order(StringComparer.Ordinal)) ||
                    !copy.Included.Order(StringComparer.Ordinal).SequenceEqual(request.Included.Order(StringComparer.Ordinal)))
                    throw new Rejected(Reused);
                return prior;
            }
            if (request.ReviewedOn != p.Today || SalesReportRules.Last(request.Period) > p.Today ||
                await WarehouseCutover.ActiveCompanyAsync(db, ct) != p.Company.N)
                throw new Rejected(Stale);

            var data = await new SalesQueries(db, clock).ReportDraftAsync(p.Company, request.Period, p.Today, ct);
            if (data.Version != request.Version)
                throw new Rejected("Документите са променени. Прегледайте обновения проект и потвърдете отново.");
            var selected = SalesReportRules.Select(data, request.Omitted, request.Included)
                ?? throw new Rejected("Проверете избраните документи. За приключване е нужен поне един допустим запис.");

            var number = await AllocateReportNumberAsync(p.Company.N, ct);

            var report = SalesReportRules.Create(data, request, selected, InvoiceParty.From(p.Company),
                number, p.ActorId, p.ActorName, p.Now);
            db.SalesReports.Add(report);
            return report;
        }, report => report.InvoiceN, orders: true, payment: false, salePermission: PermissionCatalog.Orders.ChangeStatus);

    private async Task<string> AllocateReportNumberAsync(int companyN, CancellationToken ct)
    {
        if (!await db.InvoiceTypes.AnyAsync(t => t.N == InvoiceType.SalesReport &&
                t.Direction == DocumentDirection.Outgoing && t.InvoiceNumberN == InvoiceNumber.SalesReport, ct))
            throw new Rejected("Проверете поредицата за отчети за продажбите.");
        try { return await numbers.AllocateInvoiceAsync(companyN, InvoiceType.SalesReport, ct: ct); }
        catch (InvalidOperationException) { throw new Rejected("Проверете фирмената номерация на отчетите за продажбите."); }
    }
}
