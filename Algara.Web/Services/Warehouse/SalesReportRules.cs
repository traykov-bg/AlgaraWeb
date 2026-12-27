using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record SalesReportRequest(Guid SubmissionId, int CompanyN, DateOnly Period, DateOnly ReviewedOn,
    string Version, string[] Omitted, string[] Included);

public static class SalesReportRules
{
    public static DateOnly First(DateOnly date) => new(date.Year, date.Month, 1);
    public static DateOnly Last(DateOnly date) => new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));
    public static string Month(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    public static long Cents(decimal value) => decimal.ToInt64(decimal.Round(value * 100, 0, MidpointRounding.AwayFromZero));
    public static long AdvanceNet(long gross) => decimal.ToInt64(decimal.Round(gross * 5m / 6m, 0, MidpointRounding.AwayFromZero));

    // A credit keeps its own date and stored tax split. Value-only corrections carry
    // technical quantity 1 in the warehouse but have no effect on units sold.
    public static SalesReportLine[] Lines(Document document)
    {
        var items = document.Items.OrderBy(i => i.N).ToArray();
        var amounts = WarehouseValuation.Calculate(items);
        var sign = document.DocumentTypeN == DocumentType.Credit ? -1 : 1;
        return items.Select((i, index) =>
        {
            var net = sign * Cents(amounts.NetByLine[index]);
            var gross = sign * Cents(i.SaleLineTotal);
            return new SalesReportLine(i.N, i.ProductN, i.VariantN, i.Sku ?? "", i.Name, i.Specification ?? "",
                i.Unit, i.ValueOnly ? 0 : sign * i.Units, i.IsService, (int)i.VatRate, net, gross - net, gross,
                i.UnitPrice, i.Discount, i.SourceDocumentItemN);
        }).ToArray();
    }

    public static string Fingerprint(SalesReportData data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    public static bool Selectable(SalesReportDocument row) =>
        row.Reason == null && row.Type is "sale" or "credit" or "return" or "deposit";

    // Dependencies always point directly to a sale or a payment in the same period.
    // Previously closed periods supply the frozen amount, never an editable key.
    public static SalesReportDocument[]? Select(SalesReportData data, string[] omitted, string[] included)
    {
        if (data.DepositReviews.Any(r => !r.Resolved)) return null;
        var allowed = data.Documents.Where(Selectable).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        var dropped = omitted.ToHashSet(StringComparer.Ordinal);
        if (dropped.Count != omitted.Length || !dropped.IsSubsetOf(allowed)) return null;
        allowed.ExceptWith(dropped);
        var selected = data.Documents.Where(d => d.Reason == null && !dropped.Contains(d.Key) &&
            d.Requires.All(allowed.Contains)).ToArray();
        if (selected.Length == 0 || selected.Length != included.Length ||
            !selected.Select(d => d.Key).ToHashSet(StringComparer.Ordinal).SetEquals(included)) return null;
        return selected;
    }

    public static string? ReviewError(DepositReviewRequest request, DepositPaymentRow[] payments, DateOnly last)
    {
        const string invalid = "Изберете основание точно веднъж за всяка от посочените корекции.";
        if (request.Reopen)
            return request.Choices.Length == 0 && request.Settlement == null && request.Note == null &&
                request.RefundDate == null && request.RefundAmount == 0m ? null : invalid;
        var pending = payments.Where(p => p.NeedsChoice).ToDictionary(p => p.PaymentN);
        if (pending.Count == 0 || request.Choices.Length != pending.Count) return invalid;
        long returned = 0;
        var old = false;
        foreach (var choice in request.Choices)
        {
            if (choice == null || choice.Kind is not ("refund" or "error") || string.IsNullOrEmpty(choice.PaymentN) ||
                !pending.Remove(choice.PaymentN, out var payment) || payment.Amount >= 0) return invalid;
            if (choice.Kind == "error") old = true;
            else returned -= payment.Amount;
        }
        if (string.IsNullOrWhiteSpace(request.Note) || request.Note.Length > 600)
            return "Попълнете обосновка до 600 знака.";
        if (old && (string.IsNullOrWhiteSpace(request.Settlement) || request.Settlement.Length > 500))
            return "Опишете как е уредена разликата със счетоводството (до 500 знака).";
        if (!old && request.Settlement != null) return invalid;
        if (request.RefundAmount != returned / 100m)
            return "Върнатата сума не съвпада с избраните записи.";
        if (returned == 0) return request.RefundDate == null ? null : invalid;
        if (request.RefundDate is not { } day || day < request.Period || day > last)
            return "Потвърдете дата на връщане в отчетния месец до предаването на стоката.";
        return null;
    }

    public static SalesReport Create(SalesReportData data, SalesReportRequest request, SalesReportDocument[] selected,
        InvoiceParty issuer, string number, string actorId, string author, DateTime utc)
    {
        var frozen = data with
        {
            Created = request.ReviewedOn, Number = number, Author = author,
            Omitted = request.Omitted.Order(StringComparer.Ordinal).ToArray(),
            Included = selected.Select(d => d.Key).ToArray()
        };
        var invoice = new Invoice
        {
            CompanyN = data.CompanyN, PartnerN = data.CompanyN, InvoiceTypeN = InvoiceType.SalesReport,
            InvoiceNumberN = InvoiceNumber.SalesReport, Number = number, Direction = DocumentDirection.Outgoing,
            Status = "Closed", InvoiceDate = request.ReviewedOn, TaxDate = data.Through,
            SubmissionId = request.SubmissionId, CreatedAtUtc = utc, ActorId = actorId, ActorName = author,
            IssuerSnapshot = JsonSerializer.Serialize(issuer), PartnerSnapshot = JsonSerializer.Serialize(new { Name = "Продажби без фактура" }),
            NetAmount = selected.Sum(d => d.Net) / 100m, VatAmount = selected.Sum(d => d.Vat) / 100m,
            TotalAmount = selected.Sum(d => d.Gross) / 100m
        };
        invoice.History.Add(new InvoiceHistory
        {
            CreatedAtUtc = utc, ActorId = actorId, ActorName = author, Action = "SalesReportClosed",
            Details = JsonSerializer.Serialize(new { data.Month, data.Version, ReviewedExceptions = true,
                Included = selected.Length, Excluded = data.Documents.Length - selected.Length, frozen.Omitted })
        });
        return new SalesReport
        {
            CompanyN = data.CompanyN, Invoice = invoice, Period = request.Period, Fingerprint = data.Version,
            Snapshot = JsonSerializer.Serialize(frozen),
            Sources = selected.Select(d => new SalesReportSource
            {
                OrderN = d.Order, DocumentN = d.DocumentN,
                PaymentN = d.PaymentN == null ? null : long.Parse(d.PaymentN, CultureInfo.InvariantCulture),
                Kind = d.Type switch
                {
                    "sale" => "Sale", "return" or "credit" => "Credit", "deposit" => "Deposit",
                    "refund" => d.Gross > 0 ? "RefundUndo" : "Refund",
                    "prior" => "PriorCorrection", "deduct" => "Deduction", _ => throw new InvalidOperationException()
                },
                NetAmount = d.Net / 100m, VatAmount = d.Vat / 100m, TotalAmount = d.Gross / 100m
            }).ToList()
        };
    }

    // A direct sale has no order, document or item keys during preview. Bind them only
    // after the receipt is saved, in the caller's still-uncommitted posting transaction.
    public static SalesReport CreateSingle(SalesReportData data, Document document, Partner company,
        Guid submissionId, string number, string actorId, string actorName, DateTime utc)
    {
        if (document.N <= 0 || document.OrderN is not > 0 || document.PartnerN is not > 0 ||
            document.DocumentTypeN != DocumentType.Receipt || document.Direction != DocumentDirection.Outgoing ||
            string.IsNullOrWhiteSpace(document.Number) ||
            document.DocumentDate != data.Through || data.CompanyN != company.N || data.Number != null ||
            data.Documents is not [{ Type: "sale", Kind: "retail", Reason: null } preview, ..] ||
            data.Documents.Skip(1).Any(d => d.Type != "deduct" || d.Reason != null ||
                d.FromNumber == null || d.PaymentN == null || d.Order != document.OrderN))
            throw new InvalidOperationException("Проверете стоковата разписка за отчета.");

        var receipt = ReportAccount.Receipt(document, new("retail", preview.Buyer), null);
        if (receipt.Reason != null || receipt.Gross != preview.Gross || receipt.Net != preview.Net ||
            receipt.PartnerN != preview.PartnerN || receipt.StoreN != preview.StoreN ||
            receipt.Paid != preview.Paid || receipt.Lines.Length != preview.Lines.Length ||
            receipt.Lines.Any(l => l.ItemN <= 0) || preview.Order != 0 && preview.Order != receipt.Order ||
            preview.DocumentN.HasValue && preview.DocumentN != receipt.DocumentN)
            throw new InvalidOperationException("Разписката не съвпада с прегледания отчет.");

        SalesReportDocument[] rows = [receipt, .. data.Documents.Skip(1).Select(d => d with
        {
            OriginN = receipt.DocumentN, Origin = receipt.No, Requires = [receipt.Key]
        })];
        var request = new SalesReportRequest(submissionId, company.N, First(data.Through),
            data.Through, data.Version, [], rows.Select(r => r.Key).ToArray());
        var report = Create(data with { Documents = rows }, request, rows, InvoiceParty.From(company),
            number, actorId, actorName, utc);
        report.IsSingle = true;
        report.Invoice.PartnerN = document.PartnerN.Value;
        report.Invoice.PartnerSnapshot = JsonSerializer.Serialize(new { Name = receipt.Buyer });
        var audit = report.Invoice.History.Single();
        audit.Action = "SingleSalesReportIssued";
        audit.Details = JsonSerializer.Serialize(new { data.Version, receipt.DocumentN, receipt.No, receipt.Order });
        return report;
    }

    public static SalesReportData Read(string snapshot) =>
        JsonSerializer.Deserialize<SalesReportData>(snapshot) ?? throw new InvalidOperationException("Липсват данни за отчета.");
}
