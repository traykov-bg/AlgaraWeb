using System.Globalization;
using Algara.Data.Models;
using Algara.Web.Localization;
using Algara.Web.Services.CatalogTransfer;
using Algara.Web.ViewModels.Admin;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Services.Payments;

public static class PaymentMovements
{
    public const int ExportLimit = CatalogXlsx.MaxRowsPerSheet;

    public static IQueryable<PaymentMovementRow> Filter(IQueryable<OrderPayment> orders, PaymentMovementFilter filter,
        IQueryable<StandalonePayment>? invoices = null)
    {
        var query = orders.Select(p => new PaymentMovementRow
        {
            N = p.N, OrderN = p.OrderN, InvoiceNumber = null, PaidOn = p.PaidOn, Kind = p.Kind, Amount = p.Amount,
            MethodN = p.MethodN, MethodName = p.MethodName, Location = p.Location, ActorName = p.ActorName,
            Note = p.Note, ReversesN = p.ReversesN, RelatedOrderN = p.RelatedOrderN
        });
        if (invoices != null && !filter.OrderN.HasValue && filter.Kind is null or PaymentEntryKind.Receipt)
            query = query.Concat(invoices.Select(p => new PaymentMovementRow
            {
                N = p.N, OrderN = null, InvoiceNumber = p.StandaloneInvoice.Invoice.Number, PaidOn = p.PaidOn,
                Kind = PaymentEntryKind.Receipt, Amount = p.Amount, MethodN = p.MethodN, MethodName = p.MethodName,
                Location = p.Location, ActorName = p.ActorName, Note = p.Note, ReversesN = null, RelatedOrderN = null
            }));
        if (filter.From is { } from) query = query.Where(p => p.PaidOn >= from);
        if (filter.To is { } to) query = query.Where(p => p.PaidOn <= to);
        if (filter.MethodN is { } method) query = query.Where(p => p.MethodN == method);
        if (filter.Location is { Length: > 0 } location) query = query.Where(p => p.Location.Contains(location));
        if (filter.Kind is { } kind) query = query.Where(p => p.Kind == kind);
        if (filter.OrderN is { } order) query = query.Where(p => p.OrderN == order);
        return query;
    }

    public static IQueryable<PaymentMovementRow> Rows(IQueryable<PaymentMovementRow> query) =>
        query.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.N).ThenBy(p => p.InvoiceNumber);

    public static byte[] Export(IReadOnlyList<PaymentMovementRow> rows, PaymentMovementFilter filter,
        string? methodName, IStringLocalizer<PaymentMovementText> labels)
    {
        var totals = PaymentMovementTotals.FromRows(rows);
        List<IReadOnlyList<string>> summary =
        [
            [labels["TotalNet"], Money(totals.Net), Number(totals.Count - totals.For(PaymentEntryKind.Allocation).Count), ""],
        ];
        foreach (var kind in Enum.GetValues<PaymentEntryKind>())
        {
            var subtotal = totals.For(kind);
            summary.Add([labels[PaymentMovementText.TotalKey(kind)], Money(subtotal.Amount), Number(subtotal.Count), ""]);
        }
        summary.Add([labels["Count"], "", Number(totals.Count), ""]);
        summary.Add([labels["From"], "", "", filter.From is { } from ? Date(from) : labels["Unbounded"].Value]);
        summary.Add([labels["To"], "", "", filter.To is { } to ? Date(to) : labels["Unbounded"].Value]);
        summary.Add([labels["Method"], "", "", methodName ?? labels["All"].Value]);
        summary.Add([labels["Location"], "", "", filter.Location ?? labels["All"].Value]);
        summary.Add([labels["Kind"], "", "", filter.Kind is { } selectedKind ? labels[PaymentMovementText.KindKey(selectedKind)].Value : labels["All"].Value]);
        summary.Add([labels["Order"], "", "", filter.OrderN is { } order ? Number(order) : labels["All"].Value]);

        var en = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
        var source = rows.Any(r => r.InvoiceNumber != null)
            ? en ? "Order or invoice" : "Поръчка или фактура" : labels["Order"].Value;
        return CatalogXlsx.Write([
            new(labels["Summary"], [labels["Metric"], labels["Amount"], labels["CountColumn"], labels["FilterValue"]], summary)
            {
                ColumnFormats = new Dictionary<int, XlsxColumnFormat> { [1] = XlsxColumnFormat.Money, [2] = XlsxColumnFormat.Number },
                ColumnWidths = new Dictionary<int, int> { [0] = 27, [3] = 36 }
            },
            new(labels["DetailSheet"], [labels["Entry"], labels["PaidOn"], source, labels["Kind"], labels["Method"], labels["Location"],
                labels["Amount"], labels["OriginalEntry"], labels["RelatedOrder"], labels["Staff"], labels["Note"]], rows.Select(r => (IReadOnlyList<string>)[
                Number(r.N), Date(r.PaidOn), r.OrderN is int orderN ? Number(orderN) : (en ? "Invoice " : "Фактура №") + r.InvoiceNumber,
                labels[PaymentMovementText.KindKey(r.Kind)], r.MethodName,
                r.Location, Money(r.Amount), r.ReversesN is { } original ? Number(original) : "", r.RelatedOrderN is { } related ? Number(related) : "", r.ActorName, r.Note ?? ""
            ]).ToList())
            {
                ColumnFormats = new Dictionary<int, XlsxColumnFormat> { [1] = XlsxColumnFormat.Date, [6] = XlsxColumnFormat.Money },
                ColumnWidths = new Dictionary<int, int> { [4] = 25, [5] = 25, [9] = 25, [10] = 50 }
            }
        ]);
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Date(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
