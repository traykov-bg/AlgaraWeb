using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> CancelInvoiceAsync(CancellationInput input, string fingerprint,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<InvoiceCancellation>(input.CompanyN, actor, ct, async p =>
        {
            if (input.SubmissionId == Guid.Empty || string.IsNullOrEmpty(fingerprint)) throw new Rejected(Stale);
            var prior = await db.InvoiceCancellations.AsNoTracking()
                .SingleOrDefaultAsync(c => c.SubmissionId == input.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.ActorId != p.ActorId || prior.InvoiceN != input.InvoiceN || prior.Fingerprint != fingerprint)
                    throw new Rejected(Reused);
                return prior;
            }

            var form = await new SalesQueries(db, clock).CancellationFormAsync(input, false, ct);
            if (form == null || form.Today != p.Today || form.Error != null || form.Blocked != null ||
                form.Fingerprint != fingerprint)
                throw new Rejected(form?.Blocked ?? form?.Error ?? Stale);
            var old = form.Source;
            var cancellation = new InvoiceCancellation
            {
                InvoiceN = old.N, ActedOn = p.Today, SubmissionId = input.SubmissionId, Fingerprint = fingerprint,
                Reason = input.Reason!.Trim(), Kind = input.Kind, InJournal = input.Journal == "yes",
                RetainedN = input.Kind == "duplicate" ? input.RetainedN : null,
                ActorId = p.ActorId, ActorName = p.ActorName, CreatedAtUtc = p.Now
            };
            var planned = form.Receipts.Where(r => r.NextNumber != null).ToList();
            var replacements = new Dictionary<int, Document>();
            Invoice? next = null;
            if (input.IssuesReplacement)
            {
                try
                {
                    var number = await numbers.AllocateInvoiceAsync(p.Company.N, old.InvoiceTypeN, DocumentDirection.Outgoing, ct: ct);
                    if (number != form.NextNumber) throw new Rejected(Stale);
                    next = ReplacementInvoice(form, p, number);
                    foreach (var row in planned)
                    {
                        var doc = form.Sources.Single(d => d.N == row.N);
                        var newNumber = await numbers.AllocateDocumentAsync(doc.StoreN, DocumentType.Receipt, DocumentDirection.Outgoing, ct: ct);
                        if (newNumber != row.NextNumber) throw new Rejected(Stale);
                        replacements.Add(doc.N, ReplacementReceipt(form, p, doc, newNumber));
                    }
                }
                catch (InvalidOperationException) { throw new Rejected("Проверете номерацията на фактурите и разписките."); }
            }

            var audit = JsonSerializer.Serialize(new
            {
                Original = old.Number, Replacement = next?.Number, cancellation.RetainedN, cancellation.Kind,
                cancellation.Reason, cancellation.InJournal, cancellation.SubmissionId,
                Receipts = planned.Select(r => new { r.Number, r.NextNumber })
            });
            // Retire the existing links before assigning an order to a new receipt.
            // WriteCoreAsync keeps the number, invoice, handover and history in one transaction.
            await RetireOriginalAsync(old, p, ct);
            db.InvoiceHistory.Add(CancellationAudit(p, "InvoiceCancelled", audit, old.N));
            var handovers = new List<(Document Original, Document Replacement)>();
            foreach (var pair in replacements)
            {
                var oldDoc = await db.Documents.Include(d => d.Items).SingleAsync(d => d.N == pair.Key && !d.IsCancelled &&
                    d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing, ct);
                handovers.Add((oldDoc, pair.Value));
                oldDoc.IsCancelled = true;
                oldDoc.UpdateById = p.ActorId;
                Record(p, oldDoc, "ReceiptCancelled", new { oldDoc.Number, Replacement = pair.Value.Number, cancellation.Reason, old.N });
                Record(p, pair.Value, "ReceiptReplaced", new { Original = oldDoc.Number, oldDoc.N, cancellation.Reason });
            }

            // For an order, create the receipt before the invoice. A standalone handover
            // points to the invoice and its lines, so its replacement follows the invoice.
            if (replacements.Count != 0 && !form.Standalone)
            {
                await db.SaveChangesAsync(ct);
                await MoveReceiptItemsAsync(handovers, null, ct);
            }
            if (next != null)
            {
                next.History.Add(CancellationAudit(p, "InvoiceReplaced", audit));
                CopyIssuedLines(form, next, replacements);
                cancellation.Replacement = next;
            }
            db.InvoiceCancellations.Add(cancellation);
            if (next?.Standalone != null && replacements.Count != 0)
            {
                await db.SaveChangesAsync(ct);
                var newItems = old.Items.OrderBy(l => l.N).Zip(next.Items).ToDictionary(x => x.First.N, x => x.Second.N);
                foreach (var receipt in replacements.Values)
                    receipt.StandaloneInvoiceN = next.N;
                await MoveReceiptItemsAsync(handovers, newItems, ct);
            }
            foreach (var pair in replacements)
                cancellation.Receipts.Add(new ReceiptReplacement { DocumentN = pair.Key, Replacement = pair.Value });

            foreach (var order in form.Sources.Select(d => d.OrderN).Append(old.Details?.OrderN).OfType<int>().Distinct())
            {
                var status = await db.Orders.Where(o => o.N == order).Select(o => o.Status).SingleAsync(ct);
                db.Set<OrderEvent>().Add(new OrderEvent
                {
                    OrderN = order, Status = status, OccurredAtUtc = p.Now, ActorId = p.ActorId,
                    Action = next == null ? "InvoiceCancelled" : "InvoiceReplaced", Details = audit
                });
            }
            return cancellation;
        }, c => c.InvoiceN, input.IssuesReplacement
            ? [PermissionCatalog.Sales.Cancel, PermissionCatalog.Sales.Issue]
            : [PermissionCatalog.Sales.Cancel]);

    private static InvoiceHistory CancellationAudit(Posting p, string action, string audit, int invoiceN = 0) => new()
    {
        InvoiceN = invoiceN, ActorId = p.ActorId, ActorName = p.ActorName, CreatedAtUtc = p.Now,
        Action = action, Details = audit
    };

    private async Task RetireOriginalAsync(Invoice old, Posting p, CancellationToken ct)
    {
        // Set-based updates deliberately do not open the normal change tracker to edits of issued lines.
        if (db.Database.CurrentTransaction == null ||
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE [Invoices] SET [Status]=N'Cancelled', [UpdatedAt]=SYSDATETIMEOFFSET(), [UpdateById]={p.ActorId}
                WHERE [N]={old.N} AND [CompanyN]={p.Company.N} AND [Status]=N'Issued' AND [InvoiceNumberN]=1
                """, ct) != 1)
            throw new Rejected(Stale);
        var lines = await db.InvoiceItems.Where(l => l.InvoiceN == old.N && !l.IsCancelled)
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.IsCancelled, true), ct);
        var receipts = await db.ActiveInvoiceReceipts.Where(r => r.InvoiceN == old.N)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsCancelled, true), ct);
        var details = await db.InvoiceDetails.Where(d => d.InvoiceN == old.N && !d.IsCancelled)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.IsCancelled, true), ct);
        if (lines != old.Items.Count || receipts != old.Receipts.Count || details != (old.Details == null ? 0 : 1))
            throw new Rejected(Stale);
    }

    private static Invoice ReplacementInvoice(CancellationForm form, Posting p, string number)
    {
        var old = form.Source;
        var next = new Invoice
        {
            Number = number, SubmissionId = form.Input.SubmissionId, CompanyN = old.CompanyN, PartnerN = form.BillingN,
            InvoiceTypeN = old.InvoiceTypeN, InvoiceNumberN = old.InvoiceNumberN, Direction = old.Direction,
            InvoiceDate = p.Today, TaxDate = old.TaxDate, DueOn = old.DueOn,
            IssuerSnapshot = old.IssuerSnapshot, PartnerSnapshot = JsonSerializer.Serialize(form.Recipient),
            PayType = old.PayType, PaymentMethod = old.PaymentMethod, TotalAmount = old.TotalAmount,
            NetAmount = old.NetAmount, VatAmount = old.VatAmount, ActorId = p.ActorId, ActorName = p.ActorName,
            CreatedAtUtc = p.Now
        };
        if (old.Standalone is { } own)
            next.Standalone = new StandaloneInvoice
            {
                LedgerN = own.LedgerN ?? old.N, RecipientN = form.RecipientN, RecipientSnapshot = form.RecipientSnapshot!
            };
        if (old.Details is { } d)
            next.Details = new InvoiceDetail
            {
                CompanyN = d.CompanyN, InvoiceTypeN = d.InvoiceTypeN, SourceInvoiceN = d.SourceInvoiceN,
                SourceNumber = d.SourceNumber, SourceDate = d.SourceDate, OrderN = d.OrderN, DocumentN = d.DocumentN,
                DocumentNumber = d.DocumentNumber, PaymentN = d.PaymentN, DueBefore = d.DueBefore,
                Reason = form.Input.Kind == "text" ? form.Input.Grounds!.Trim() : d.Reason
            };
        return next;
    }

    private static Document ReplacementReceipt(CancellationForm form, Posting p, Document old, string number) => new()
    {
        Number = number, StoreN = old.StoreN, DocumentTypeN = DocumentType.Receipt, Direction = old.Direction,
        OrderN = old.OrderN, PartnerN = form.RecipientN, PartnerSnapshot = form.RecipientSnapshot,
        IssuerSnapshot = old.IssuerSnapshot, Note = old.Note, PricesIncludeVat = old.PricesIncludeVat,
        DocumentDate = p.Today, HandoverOn = old.HandoverOn, PostedOn = old.PostedOn, DueOn = old.DueOn, PayType = old.PayType,
        PaymentMethod = old.PaymentMethod, CreatedById = p.ActorId, CreatedByName = p.ActorName, CreatedAtUtc = p.Now,
        OriginalCreatedAtUtc = old.OriginalCreatedAtUtc ?? old.CreatedAtUtc,
        OriginalSubmissionId = old.OriginalSubmissionId ?? old.SubmissionId, SubmissionId = Guid.NewGuid(),
        NetAmount = old.NetAmount, VatAmount = old.VatAmount, TotalAmount = old.TotalAmount,
        PaidAtIssue = old.PaidAtIssue, DueAtIssue = old.DueAtIssue, DepositAtIssue = old.DepositAtIssue
    };

    private async Task MoveReceiptItemsAsync(List<(Document Original, Document Replacement)> handovers,
        Dictionary<int, int>? standaloneItems, CancellationToken ct)
    {
        foreach (var (original, replacement) in handovers)
        {
            if (original.Items.Count == 0) throw new Rejected(Stale);
            db.Documents.Add(replacement);
            // Change only the owner and, for standalone sales, the invoice reference.
            // The same item key preserves stock chronology and any legacy OriginalItemN.
            foreach (var line in original.Items)
            {
                if (standaloneItems != null)
                {
                    if (line.SourceInvoiceItemN is not int id || !standaloneItems.TryGetValue(id, out var updated))
                        throw new Rejected(Stale);
                    line.SourceInvoiceItemN = updated;
                }
                line.Document = replacement;
            }
        }

        await SaveAndVerifyDocumentsAsync(ct);
        foreach (var (original, replacement) in handovers)
        {
            var amounts = (original.NetAmount, original.VatAmount, original.TotalAmount);
            await db.Entry(original).ReloadAsync(ct);
            if (!original.IsCancelled || original.Items.Count != 0 || replacement.Items.Count == 0 ||
                amounts != (original.NetAmount, original.VatAmount, original.TotalAmount) ||
                amounts != (replacement.NetAmount, replacement.VatAmount, replacement.TotalAmount))
                throw new Rejected(Stale);
        }
    }

    private static void CopyIssuedLines(CancellationForm form, Invoice next, Dictionary<int, Document> changed)
    {
        foreach (var r in form.Source.Receipts)
        {
            var replacement = changed.GetValueOrDefault(r.DocumentN);
            next.Receipts.Add(new InvoiceReceipt
            {
                DocumentN = replacement?.N ?? r.DocumentN, OrderN = r.OrderN, Number = replacement?.Number ?? r.Number,
                // The combined invoice prints each handover's tax date, even when the receipt is reissued today.
                Store = r.Store, DocumentDate = r.DocumentDate,
                CreditNumbers = r.CreditNumbers, DepositAtIssue = r.DepositAtIssue
            });
        }
        foreach (var l in form.Source.Items.OrderBy(l => l.N))
        {
            next.Items.Add(new InvoiceItem
            {
                LineType = l.LineType, SourceInvoiceItemN = l.SourceInvoiceItemN,
                ReceiptDocumentN = l.ReceiptDocumentN is int id && changed.TryGetValue(id, out var doc) ? doc.N : l.ReceiptDocumentN,
                DocumentItemN = l.DocumentItemN,
                ProductN = l.ProductN, VariantN = l.VariantN, StandaloneInvoice = next.Standalone, GrossUnitPrice = l.GrossUnitPrice,
                Name = l.Name, Sku = l.Sku, Specification = l.Specification, Unit = l.Unit, Quantity = l.Quantity,
                UnitPrice = l.UnitPrice, Discount = l.Discount, VatRate = l.VatRate, NetAmount = l.NetAmount,
                VatAmount = l.VatAmount, TotalAmount = l.TotalAmount, Adjusted = l.Adjusted, IsService = l.IsService,
                Details = l.Details is { } d ? new InvoiceItemDetail
                {
                    PreviousPrice = d.PreviousPrice, NewPrice = d.NewPrice, PreviousTotal = d.PreviousTotal, CreditNotes = d.CreditNotes
                } : null
            });
        }
    }
}
