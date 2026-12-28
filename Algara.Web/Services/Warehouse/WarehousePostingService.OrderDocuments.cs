using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int N, string? Error)> SetOrderDocumentsAsync(OrderDocumentSettings input,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<WarehouseActivation>(input.CompanyN, actor, ct, async p =>
        {
            var activation = await db.WarehouseActivations.SingleOrDefaultAsync(a => a.CompanyN == p.Company.N, ct);
            if (!input.Valid || activation == null ||
                activation.StockDocumentsEnabled != (input.OriginalMode != OrderDocumentMode.OrdersOnly) ||
                activation.AccountingDocumentsEnabled != (input.OriginalMode == OrderDocumentMode.Accounting))
                throw new Rejected(Stale);
            if (activation.StockDocumentsEnabled == input.StockDocumentsEnabled &&
                activation.AccountingDocumentsEnabled == input.AccountingDocumentsEnabled)
                return activation;

            string Snapshot() => JsonSerializer.Serialize(new
            {
                activation.StockDocumentsEnabled, activation.AccountingDocumentsEnabled
            });
            var before = Snapshot();
            activation.StockDocumentsEnabled = input.StockDocumentsEnabled;
            activation.AccountingDocumentsEnabled = input.AccountingDocumentsEnabled;
            db.PartnerCatalogChanges.Add(new PartnerCatalogChange
            {
                EntityType = "OrderDocuments", EntityN = p.Company.N, ActorId = p.ActorId, ActorName = p.ActorName,
                CreatedAtUtc = p.Now, BeforeJson = before, AfterJson = Snapshot()
            });
            return activation;
        }, a => a.CompanyN, PermissionCatalog.Settings.Manage);
}
