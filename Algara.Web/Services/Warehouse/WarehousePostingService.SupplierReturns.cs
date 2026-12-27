using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int DocumentN, string? Error)> ReturnToSupplierAsync(SupplierReturnInput input, string fingerprint,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(input.CompanyN, actor, ct, async p =>
        {
            var prior = await db.Documents.AsNoTracking().Include(d => d.History)
                .SingleOrDefaultAsync(d => d.SubmissionId == input.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.CreatedById != p.ActorId || prior.SourceDocumentN != input.DeliveryN ||
                    !prior.History.Any(h => h.Action == "SupplierReturn" &&
                        JsonSerializer.Deserialize<PostedDetails>(h.Details!)?.Request == fingerprint))
                    throw new Rejected(Reused);
                return prior;
            }
            var page = await new SupplierReturnQueries(db, clock).FormAsync(input, false, ct) ?? throw new Rejected(Stale);
            if (page.Error != null) throw new Rejected(page.Error);
            if (page.Today != p.Today || SupplierReturnRules.Fingerprint(page) != fingerprint) throw new Rejected(Stale);

            var receipt = page.Receipt;
            var expected = receipt.Number;
            await AssignNumbersAsync(receipt, null, receipt.IsSupplierNumber ? expected : null, ct);
            if (receipt.Number != expected) throw new Rejected(Stale);
            receipt.CreatedAtUtc = p.Now;
            receipt.CreatedById = p.ActorId;
            receipt.CreatedByName = p.ActorName;
            var products = receipt.Items.Select(i => i.ProductN).Distinct().ToArray();
            var positions = await db.StoreStocks.Where(s => s.StoreN == receipt.StoreN && products.Contains(s.ProductN))
                .ToDictionaryAsync(s => (s.ProductN, s.VariantN), ct);
            foreach (var item in receipt.Items)
            {
                if (!positions.TryGetValue((item.ProductN, item.VariantN), out var stock) ||
                    stock.Quantity - stock.ReservedQuantity < item.Units) throw new Rejected(Stale);
                var value = WarehouseValuation.Withdraw(stock, item.Units, null);
                if (item.StockValue != -value.CarryingValue) throw new Rejected(Stale);
                Move(receipt.StoreN, stock, item, -value.CarryingValue);
            }
            Record(p, receipt, "SupplierReturn", new PostedDetails(fingerprint, receipt.Number, receipt.IsSupplierNumber));
            db.Documents.Add(receipt);
            return receipt;
        }, PermissionCatalog.Suppliers.Return);

    public Task<(int DocumentN, string? Error)> ReturnReferenceAsync(int companyN, int n, string? previous,
        string? number, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(companyN, actor, ct, async p =>
        {
            var receipt = await db.ActiveDocuments.Include(d => d.Partner).SingleOrDefaultAsync(d =>
                d.N == n && d.Direction == DocumentDirection.Incoming && d.DocumentTypeN == DocumentType.Credit &&
                d.Store.Partner.CompanyPartnerN == p.Company.N, ct) ?? throw new Rejected(Stale);
            if (receipt.IsSupplierNumber || receipt.Number != previous ||
                receipt.Partner?.CompanyPartnerN is not int supplier) throw new Rejected(Stale);
            var original = SupplierNumber(number) ?? throw new Rejected("Въведете номера от доставчика.");
            if (await SupplierReturnQueries.DuplicateAsync(db, companyN, supplier, original, ct))
                throw new Rejected(SupplierReturnRules.Duplicate);
            Record(p, receipt, "SupplierNumber", new { Previous = previous, Number = original });
            receipt.Number = original;
            receipt.IsSupplierNumber = true;
            receipt.UpdateById = p.ActorId;
            return receipt;
        }, PermissionCatalog.Suppliers.Return);
}
