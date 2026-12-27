using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    internal static string SupplierPermission(int typeN) => typeN == InvoiceType.Sale
        ? PermissionCatalog.Payments.Record : PermissionCatalog.Payments.Correct;

    private static void ReceivedHistory(Posting posting, Invoice invoice, string action, object data) =>
        invoice.History.Add(new InvoiceHistory
        {
            ActorId = posting.ActorId, ActorName = posting.ActorName, CreatedAtUtc = posting.Now,
            Action = action, Details = JsonSerializer.Serialize(data)
        });

    public Task<(int N, string? Error)> ReceiveInvoiceAsync(SupplierInvoiceInput input, string fingerprint,
        PreparedPrivateDocument? original, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(input.CompanyN, actor, ct, async p =>
        {
            if (original != null && (original.Contents.Length is <= 0 or > PrivateDocumentUploads.MaxBytes ||
                PrivateDocumentUploads.ContentType(original.Extension) == null)) throw new Rejected(Stale);
            var prior = await db.Invoices.AsNoTracking().Include(i => i.Supplier)
                .Include(i => i.History.Where(h => h.Action == "SupplierRegistered")).AsSplitQuery()
                .SingleOrDefaultAsync(i => i.SubmissionId == input.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.CompanyN != p.Company.N || prior.ActorId != p.ActorId || prior.Direction != DocumentDirection.Incoming ||
                    prior.Supplier == null || prior.History.SingleOrDefault()?.Details is not string details ||
                    JsonSerializer.Deserialize<Registration>(details)?.Fingerprint != fingerprint ||
                    (prior.Supplier.Contents == null) != (original == null) || original != null &&
                    (Path.GetExtension(prior.Supplier.FileName) != original.Extension ||
                        !prior.Supplier.Contents.AsSpan().SequenceEqual(original.Contents))) throw new Rejected(Reused);
                return prior;
            }
            var page = await new SupplierInvoiceQueries(db, clock).FormAsync(input, null, [], false, ct)
                ?? throw new Rejected(Stale);
            if (page.Error != null) throw new Rejected(page.Error);
            if (SupplierInvoiceRules.Fingerprint(page) != fingerprint) throw new Rejected(Stale);

            var invoice = page.Invoice;
            string number;
            try
            {
                number = await numbers.AllocateInvoiceAsync(p.Company.N, input.TypeN, DocumentDirection.Incoming,
                    invoice.IsSupplierNumber ? invoice.Number : null, ct);
            }
            catch (InvalidOperationException) { throw new Rejected("Проверете серията за входящи фактури и известия."); }
            if (number != invoice.Number) throw new Rejected(Stale);
            invoice.CreatedAtUtc = p.Now;
            invoice.ActorId = p.ActorId;
            invoice.ActorName = p.ActorName;
            if (original != null)
            {
                invoice.Supplier!.FileName = "supplier-" + invoice.SubmissionId.ToString("N") + original.Extension;
                invoice.Supplier.Contents = original.Contents;
            }
            ReceivedHistory(p, invoice, "SupplierRegistered", new Registration(number, invoice.IsSupplierNumber, fingerprint));
            db.Invoices.Add(invoice);
            return invoice;
        }, invoice => invoice.N, orders: false, payment: false, salePermission: SupplierPermission(input.TypeN));

    private sealed record Registration(string Number, bool IsSupplierNumber, string Fingerprint);

    public Task<(int N, string? Error)> SupplierInvoiceReferenceAsync(int companyN, int n, int typeN,
        string? previous, string? value, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(companyN, actor, ct, async p =>
        {
            var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.N == n && i.CompanyN == p.Company.N &&
                i.Direction == DocumentDirection.Incoming && i.InvoiceTypeN == typeN &&
                i.Status == "Received" && i.Supplier != null, ct) ?? throw new Rejected(Stale);
            if (invoice.IsSupplierNumber || invoice.Number != previous) throw new Rejected(Stale);
            var number = SupplierNumber(value) ?? throw new Rejected("Въведете оригиналния номер от доставчика.");
            if (await db.Invoices.AnyAsync(i => i.CompanyN == p.Company.N && i.PartnerN == invoice.PartnerN &&
                i.IsSupplierNumber && i.InvoiceTypeN == typeN && i.Number == number, ct))
                throw new Rejected(SupplierInvoiceRules.Duplicate);
            ReceivedHistory(p, invoice, "SupplierNumber", new { Previous = previous, Number = number });
            invoice.Number = number;
            invoice.IsSupplierNumber = true;
            invoice.UpdateById = p.ActorId;
            return invoice;
        }, i => i.N, orders: false, payment: false, salePermission: SupplierPermission(typeN));

    public Task<(int N, string? Error)> PayExpenseAsync(int companyN, int n, Guid submissionId,
        decimal amount, DateOnly paidOn, int methodN, string? note, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(companyN, actor, ct, async p =>
        {
            var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.N == n && i.CompanyN == p.Company.N &&
                i.Status == "Received" && i.Direction == DocumentDirection.Incoming &&
                i.InvoiceTypeN == InvoiceType.Sale && i.Supplier!.IsExpense, ct) ?? throw new Rejected(Stale);
            if (submissionId == Guid.Empty || !PaymentRules.Money(amount) || note?.Length > 2000 ||
                paidOn < invoice.InvoiceDate || paidOn > p.Today)
                throw new Rejected("Проверете сумата, датата и бележката към плащането.");
            var prior = await db.SupplierPayments.SingleOrDefaultAsync(x => x.SubmissionId == submissionId, ct);
            if (prior != null)
            {
                if (prior.ActorId != p.ActorId || prior.InvoiceN != n || prior.Amount != amount ||
                    prior.PaidOn != paidOn || prior.MethodN != methodN || prior.Note != note?.Trim()) throw new Rejected(Reused);
                return invoice;
            }
            var adjustments = await SupplierBalances.ExpenseAdjustments(db).Where(r => r.InvoiceN == n)
                .Select(r => r.Amount).SingleOrDefaultAsync(ct);
            var paid = await db.SupplierPayments.Where(x => x.InvoiceN == n).SumAsync(x => x.Amount, ct);
            if (amount > invoice.TotalAmount + adjustments - paid)
                throw new Rejected("Сумата надвишава остатъка по фактурата за разходи.");
            var method = await db.PaymentMethods.SingleOrDefaultAsync(x => x.N == methodN && x.IsActive, ct)
                ?? throw new Rejected("Изберете активен начин на плащане.");
            db.SupplierPayments.Add(new SupplierPayment
            {
                InvoiceN = invoice.N, SubmissionId = submissionId, Amount = amount, PaidOn = paidOn,
                MethodN = methodN, MethodName = method.Name, Note = note?.Trim(),
                CreatedAtUtc = p.Now, ActorId = p.ActorId, ActorName = p.ActorName
            });
            ReceivedHistory(p, invoice, "SupplierPayment", new { SubmissionId = submissionId, Amount = amount, PaidOn = paidOn, MethodN = methodN });
            return invoice;
        }, i => i.N, orders: false, payment: true, salePermission: null);
}
