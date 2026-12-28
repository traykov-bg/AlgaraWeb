using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    private static readonly string[] HistoricalPermissions =
        [PermissionCatalog.Sales.View, PermissionCatalog.Sales.Issue, PermissionCatalog.Orders.View, PermissionCatalog.Payments.View];

    private async Task<HistoricalEvidence> RecheckHistoricalAsync(HistoricalTicket ticket, Posting p, CancellationToken ct)
    {
        var evidence = await new SalesQueries(db, clock).HistoricalAsync(ticket.ReceiptN, ticket.RecipientN, null, false, ct);
        if (evidence == null || !evidence.Matches(ticket) || p.ActorId != ticket.Actor ||
            evidence.Page.Existing != null || p.Today != evidence.Page.Today)
            throw new Rejected(HistoricalInvoiceRules.Changed);
        return evidence;
    }

    internal Task<(int InvoiceN, string? Error)> ConfirmHistoricalAsync(HistoricalRequest request,
        PreparedPrivateDocument? original, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(request.Ticket.CompanyN, actor, ct, async p =>
        {
            var ticket = request.Ticket;
            var input = request.Input;
            if (ticket.Id == Guid.Empty || ticket.Actor != p.ActorId || (input.Mode == "External") != (original != null) ||
                original != null && (original.Contents.Length is <= 0 or > PrivateDocumentUploads.MaxBytes ||
                    PrivateDocumentUploads.ContentType(original.Extension) == null))
                throw new Rejected(Stale);

            var fingerprint = HistoricalInvoiceRules.Hash(request);
            var prior = await db.Invoices.AsNoTracking().Where(i => i.SubmissionId == ticket.Id)
                .Include(i => i.Receipts).ThenInclude(r => r.ExternalFile)
                .Include(i => i.History).AsSplitQuery().SingleOrDefaultAsync(ct);
            if (prior != null)
            {
                var history = prior.History.SingleOrDefault(h => h.Action == HistoricalInvoiceRules.Reviewed);
                if (prior.ActorId != p.ActorId || prior.CompanyN != p.Company.N || prior.InvoiceTypeN != InvoiceType.Sale ||
                    prior.Direction != DocumentDirection.Outgoing || prior.Receipts.Count != 1 ||
                    prior.Receipts[0].DocumentN != ticket.ReceiptN || history?.Details == null ||
                    JsonSerializer.Deserialize<HistoricalInvoiceRules.Review>(history.Details)?.Fingerprint != fingerprint)
                    throw new Rejected(Reused);
                var saved = prior.Receipts[0].ExternalFile;
                if (original == null ? saved != null : saved == null || Path.GetExtension(saved.FileName) != original.Extension ||
                    !saved.Contents.AsSpan().SequenceEqual(original.Contents)) throw new Rejected(Reused);
                return prior;
            }

            var evidence = await RecheckHistoricalAsync(ticket, p, ct);
            var (decision, error) = HistoricalInvoiceRules.Check(evidence, input);
            if (decision == null) throw new Rejected(error ?? Stale);
            var sale = decision.Sale;
            Invoice invoice;
            if (decision.External is { } external)
            {
                await RegisterExternalNumberAsync(new SalesQueries(db, clock), p.Company.N,
                    external.Number, sale.LastNumber!.Value, ct);
                invoice = ExternalSaleRules.Create(sale, external, ticket.Id, original!, p.ActorId, p.ActorName, p.Now);
                db.Invoices.Add(invoice);
            }
            else invoice = await AddInvoiceAsync(sale, ticket.Id, p, ct);

            // The reviewed accounting period is evidence only. Neither registration
            // nor issue edits a closed report or creates another payment or handover.
            invoice.History.Add(new InvoiceHistory
            {
                Action = HistoricalInvoiceRules.Reviewed, CreatedAtUtc = p.Now, ActorId = p.ActorId, ActorName = p.ActorName,
                Details = JsonSerializer.Serialize(new HistoricalInvoiceRules.Review(ticket.ReceiptN, evidence.Page.HandoverOn,
                    sale.Receipt.DocumentDate, sale.TaxDate, decision.Period, input.Mode!, input.Note!.Trim(),
                    input.Proof, input.Terms, fingerprint))
            });
            return invoice;
        }, i => i.N, HistoricalPermissions);

    internal Task<(int OrderN, string? Error)> DeferHistoricalAsync(HistoricalTicket ticket,
        string reason, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<OrderEvent>(ticket.CompanyN, actor, ct, async p =>
        {
            if (!HistoricalInvoiceRules.ValidNote(reason)) throw new Rejected("Посочете основание до 400 знака.");
            if (ticket.Id == Guid.Empty || p.ActorId != ticket.Actor) throw new Rejected(Stale);
            var order = await (from receipt in db.ActiveDocuments
                               join o in db.Orders on receipt.OrderN equals o.N
                               where receipt.N == ticket.ReceiptN && receipt.Store.Partner.CompanyPartnerN == p.Company.N
                               select new { o.N, o.Status }).SingleOrDefaultAsync(ct) ?? throw new Rejected(Stale);
            var prior = await db.Set<OrderEvent>().AsNoTracking().Where(e => e.OrderN == order.N &&
                e.Action == HistoricalInvoiceRules.Deferred).ToArrayAsync(ct);
            foreach (var e in prior)
            {
                if (e.Details == null || JsonSerializer.Deserialize<HistoricalInvoiceRules.Deferral>(e.Details) is not { } note ||
                    note.SubmissionId != ticket.Id) continue;
                if (e.ActorId != p.ActorId || note.CompanyN != p.Company.N || note.ReceiptN != ticket.ReceiptN ||
                    note.Reason != reason.Trim()) throw new Rejected(Reused);
                return e;
            }

            await RecheckHistoricalAsync(ticket, p, ct);
            var details = JsonSerializer.Serialize(new HistoricalInvoiceRules.Deferral(ticket.CompanyN, ticket.ReceiptN,
                ticket.Id, reason.Trim(), p.ActorName), DateEventJson);
            if (details.Length > 4000) throw new Rejected("Съкратете основанието за сверка.");
            var entry = new OrderEvent
            {
                OrderN = order.N, Status = order.Status, Action = HistoricalInvoiceRules.Deferred,
                ActorId = p.ActorId, OccurredAtUtc = p.Now, Details = details
            };
            db.Set<OrderEvent>().Add(entry);
            return entry;
        }, e => e.OrderN, HistoricalPermissions);
}
