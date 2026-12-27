using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Payments;

public static class PaymentRegisterQuery
{
    internal static IQueryable<PaymentRegisterRow> CustomerRows(IQueryable<OrderPayment> payments,
        IQueryable<Document> activeDocuments, IQueryable<OrderPaymentDocument> files, int? companyN, bool salesAccess)
    {
        var outgoing = activeDocuments.Where(d => d.Direction == DocumentDirection.Outgoing);
        var sales = outgoing.Where(d => d.DocumentTypeN == DocumentType.Receipt);
        var credits = outgoing.Where(d => d.DocumentTypeN == DocumentType.Credit);
        // A refund made before the first credit still adjusts the original payment.
        // A legacy refund recorded later needs an explicit link, including on its corrections.
        var laterRefunds = payments.Where(p => p.Kind == PaymentEntryKind.Refund &&
            credits.Any(c => c.OrderN == p.OrderN && (c.OriginalCreatedAtUtc ?? c.CreatedAtUtc) <= p.RecordedAtUtc));
        return
            from p in payments
            // UX_Sale_Order gives one current sale, also for advances and replaced receipts.
            // All other joins use primary keys, never all credits for the same order.
            join d in sales on p.OrderN equals d.OrderN into receipts
            from d in receipts.DefaultIfEmpty()
            where d == null || companyN.HasValue && d.Store.Partner.CompanyPartnerN == companyN
            join parent in payments on p.ReversesN equals (long?)parent.N into originals
            from parent in originals.DefaultIfEmpty()
            let refundN = p.Kind == PaymentEntryKind.Refund ? p.N :
                p.Kind == PaymentEntryKind.Correction && parent != null && parent.OrderN == p.OrderN
                    ? (parent.Kind == PaymentEntryKind.Correction ? parent.ReversesN : parent.N) : null
            join refund in laterRefunds on refundN equals (long?)refund.N into refunds
            from refund in refunds.DefaultIfEmpty()
            join c in credits on p.SettlementDocumentN equals (int?)c.N into selected
            from c in selected.DefaultIfEmpty()
            let credit = c != null && d != null && c.SourceDocumentN == d.N && c.OrderN == p.OrderN && c.StoreN == d.StoreN
            let visible = salesAccess && d != null && (credit || refund == null && c == null)
            select new PaymentRegisterRow
            {
                N = p.N, InvoiceN = null, InvoiceNumber = null, OrderN = p.OrderN,
                DocumentN = !visible ? null : credit ? c!.N : d!.N,
                CreditReceipt = visible && credit, UnlinkedRefund = salesAccess && d != null && !visible,
                Number = !visible ? null : credit ? c!.Number : d!.Number,
                Store = visible ? d!.Store.Partner.SiteName : null,
                Party = p.Order.ContactName, PartnerN = p.Order.PartnerN, PaidOn = p.PaidOn,
                Kind = (PaymentRegisterKind)p.Kind, Amount = p.Amount, MethodN = p.MethodN,
                Method = p.MethodName, Location = p.Location, Actor = p.ActorName, Note = p.Note,
                ReversesN = p.ReversesN, RelatedOrderN = p.RelatedOrderN,
                HasAttachment = files.Any(file => file.OrderPaymentN == p.N)
            };
    }

    public static IQueryable<PaymentRegisterRow> Rows(ShopDbContext db, int? companyN, bool suppliers, bool salesAccess)
    {
        var customer = CustomerRows(db.OrderPayments.AsNoTracking(), db.ActiveDocuments, db.OrderPaymentDocuments,
            companyN, salesAccess);
        if (companyN == null) return customer;

        // Supplier payments reduce cash. Refunds have negative amounts on the payable ledger.
        // Sign it once here. Keep each source's original key, including collisions.
        var supplier = db.SupplierPayments.AsNoTracking()
            .Where(p => p.DocumentN != null && p.Document.DocumentTypeN == DocumentType.Receipt && p.Document.Direction == DocumentDirection.Incoming &&
                p.Document.Store.Partner.CompanyPartnerN == companyN)
            .Select(p => new PaymentRegisterRow
            {
                N = p.N, InvoiceN = null, InvoiceNumber = null, OrderN = null, DocumentN = p.DocumentN,
                CreditReceipt = false, UnlinkedRefund = false, Number = p.Document.Number,
                Store = p.Document.Store.Partner.SiteName, Party = p.Document.Partner!.SiteName,
                PartnerN = p.Document.PartnerN, PaidOn = p.PaidOn, Kind = p.Amount < 0 ? PaymentRegisterKind.SupplierRefund : PaymentRegisterKind.Supplier,
                Amount = -p.Amount, MethodN = p.MethodN, Method = p.MethodName, Location = null,
                Actor = p.ActorName, Note = p.Note, ReversesN = null, RelatedOrderN = null, HasAttachment = false
            });
        var expenses =
            from p in db.SupplierPayments.AsNoTracking()
            join i in db.Invoices on p.InvoiceN equals i.N
            join partner in db.Partners on i.PartnerN equals partner.N
            where i.CompanyN == companyN && i.Direction == DocumentDirection.Incoming && i.Status == "Received" &&
                i.InvoiceTypeN == InvoiceType.Sale && i.Supplier != null && i.Supplier.IsExpense
            select new PaymentRegisterRow
            {
                N = p.N, InvoiceN = i.N, InvoiceNumber = i.Number, OrderN = null, DocumentN = null,
                CreditReceipt = false, UnlinkedRefund = false, Number = null,
                Store = null, Party = partner.SiteName, PartnerN = i.PartnerN,
                PaidOn = p.PaidOn, Kind = p.Amount < 0 ? PaymentRegisterKind.SupplierRefund : PaymentRegisterKind.Supplier,
                Amount = -p.Amount, MethodN = p.MethodN, Method = p.MethodName, Location = null,
                Actor = p.ActorName, Note = p.Note, ReversesN = null, RelatedOrderN = null, HasAttachment = false
            };
        // One invoice payment is one customer movement. The optional handover is
        // just a link, even when the receipt covers only the goods on a mixed bill.
        var standalone =
            from p in db.StandalonePayments.AsNoTracking()
            join current in db.StandaloneInvoices.Where(s => s.Invoice.Status == "Issued")
                on (p.StandaloneInvoice.LedgerN ?? p.InvoiceN) equals (current.LedgerN ?? current.InvoiceN)
            let i = p.StandaloneInvoice.Invoice
            let receipt = current.Receipt
            join partner in db.Partners on i.PartnerN equals partner.N
            where i.CompanyN == companyN
            select new PaymentRegisterRow
            {
                N = p.N, InvoiceN = i.N, InvoiceNumber = i.Number, OrderN = null,
                DocumentN = receipt == null || receipt.IsCancelled ? null : receipt.N,
                CreditReceipt = false, UnlinkedRefund = false,
                Number = receipt == null || receipt.IsCancelled ? null : receipt.Number,
                Store = receipt == null || receipt.IsCancelled ? null : receipt.Store.Partner.SiteName,
                Party = partner.SiteName, PartnerN = i.PartnerN, PaidOn = p.PaidOn, Kind = PaymentRegisterKind.Receipt,
                Amount = p.Amount, MethodN = p.MethodN, Method = p.MethodName, Location = p.Location,
                Actor = p.ActorName, Note = p.Note, ReversesN = null, RelatedOrderN = null, HasAttachment = false
            };
        // Scope the source before applying search, pagination and subtotals.
        var rows = suppliers ? customer.Concat(supplier).Concat(expenses) : customer;
        return salesAccess ? rows.Concat(standalone) : rows;
    }

    public static IQueryable<PaymentRegisterRow> Filter(IQueryable<PaymentRegisterRow> rows, PaymentRegisterFilter filter)
    {
        if (filter.Kind is { } kind) rows = rows.Where(p => p.Kind == kind);
        if (filter.From is { } from) rows = rows.Where(p => p.PaidOn >= from);
        if (filter.To is { } to) rows = rows.Where(p => p.PaidOn <= to);
        if (filter.MethodN is { } method) rows = rows.Where(p => p.MethodN == method);
        if (filter.PartnerN is { } partner) rows = rows.Where(p => p.PartnerN == partner);
        if (filter.OrderN is { } order) rows = rows.Where(p => p.OrderN == order);
        if (filter.DocumentN is { } document) rows = rows.Where(p => p.DocumentN == document);
        if (filter.Search?.Trim() is { Length: > 0 } search)
        {
            var reference = search.TrimStart('#', '№', ' ');
            int.TryParse(reference, out var n);
            if (reference.StartsWith('0')) n = 0;
            // In the general register a prefixed number disambiguates an invoice
            // from a same-number delivery. The supplier refund filter covers both sources.
            var documentSearch = filter.Kind == PaymentRegisterKind.SupplierRefund ? reference : search;
            rows = rows.Where(p => p.OrderN == n || documentSearch != "" && p.Number != null && p.Number.Contains(documentSearch)
                || reference != "" && p.InvoiceNumber != null && p.InvoiceNumber.Contains(reference)
                || p.Party != null && p.Party.Contains(search) || p.Location != null && p.Location.Contains(search)
                || p.Store != null && p.Store.Contains(search) || p.Note != null && p.Note.Contains(search));
        }
        return rows;
    }

    public static IQueryable<PaymentRegisterSubtotal> Subtotals(IQueryable<PaymentRegisterRow> rows) =>
        rows.GroupBy(r => r.Kind).Select(g => new PaymentRegisterSubtotal(g.Key, g.Count(), g.Sum(r => r.Amount)));

    public static IQueryable<PaymentRegisterRow> Page(IQueryable<PaymentRegisterRow> rows, int page, int pageSize) =>
        rows.OrderByDescending(r => r.PaidOn).ThenByDescending(r => r.N).ThenBy(r => r.Kind).ThenBy(r => r.InvoiceN)
            .Skip((page - 1) * pageSize).Take(pageSize);
}
