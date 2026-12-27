using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Payments;

public static class PaymentRegisterQuery
{
    public static IQueryable<PaymentRegisterRow> Rows(ShopDbContext db, int? companyN, bool suppliers, bool salesAccess)
    {
        // Only the original sale can join an order. Its credits affect the balance,
        // never the number or value of the payments already recorded.
        var sales = db.ActiveDocuments.Where(d => d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing);
        var customer =
            from p in db.OrderPayments.AsNoTracking()
            join d in sales on p.OrderN equals d.OrderN into receipts
            from d in receipts.DefaultIfEmpty()
            where d == null || companyN.HasValue && d.Store.Partner.CompanyPartnerN == companyN
            select new PaymentRegisterRow
            {
                N = p.N, InvoiceN = null, InvoiceNumber = null, OrderN = p.OrderN, DocumentN = !salesAccess || d == null ? null : d.N,
                Number = !salesAccess || d == null ? null : d.Number, Store = !salesAccess || d == null ? null : d.Store.Partner.SiteName,
                Party = p.Order.ContactName, PartnerN = p.Order.PartnerN, PaidOn = p.PaidOn,
                Kind = (PaymentRegisterKind)p.Kind, Amount = p.Amount, MethodN = p.MethodN,
                Method = p.MethodName, Location = p.Location, Actor = p.ActorName, Note = p.Note,
                ReversesN = p.ReversesN, RelatedOrderN = p.RelatedOrderN,
                HasAttachment = db.OrderPaymentDocuments.Any(file => file.OrderPaymentN == p.N)
            };
        if (companyN == null) return customer;

        // Supplier payments reduce cash. Refunds have negative amounts on the payable ledger.
        // Sign it once here. Keep each source's original key, including collisions.
        var supplier = db.SupplierPayments.AsNoTracking()
            .Where(p => p.DocumentN != null && p.Document.DocumentTypeN == DocumentType.Receipt && p.Document.Direction == DocumentDirection.Incoming &&
                p.Document.Store.Partner.CompanyPartnerN == companyN)
            .Select(p => new PaymentRegisterRow
            {
                N = p.N, InvoiceN = null, InvoiceNumber = null, OrderN = null, DocumentN = p.DocumentN, Number = p.Document.Number,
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
                N = p.N, InvoiceN = i.N, InvoiceNumber = i.Number, OrderN = null, DocumentN = null, Number = null,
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
