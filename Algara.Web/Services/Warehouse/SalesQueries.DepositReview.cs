using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;
using static Algara.Web.Services.Warehouse.SalesReportRules;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private static string PaymentId(long n) => n.ToString(CultureInfo.InvariantCulture);

    // Revalidate the actual order, not the age of the draft. A new day or a change on
    // another order must not silently invalidate a decision on an unchanged advance.
    private static string DepositFingerprint(int companyN, DateOnly month, ReportOrder order,
        ReportPayment[] payments, IEnumerable<ReportHandover> sales, IEnumerable<ReportEntry> history,
        SalesReportDocument[] unreviewed) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            companyN, month, order, payments, sales = sales.OrderBy(s => s.N),
            history = history.OrderBy(h => h.PaymentN).ThenBy(h => h.DocumentN).ThenBy(h => h.Kind, StringComparer.Ordinal),
            unreviewed
        })));

    // A matching fingerprint is insufficient if an independent hold (e.g. split
    // payments) would leave the correction out of the report.
    internal static bool CoversCorrections(ReportPayment[] disputed, SalesReportDocument[] rows,
        DepositResolution resolution)
    {
        if (resolution.Errors.Count + resolution.Refunds.Count != disputed.Length) return false;
        var included = rows.Where(d => d.Reason == null && d.Type is "prior" or "refund")
            .ToDictionary(d => d.PaymentN!);
        return disputed.All(p => included.TryGetValue(PaymentId(p.N), out var row) &&
            row.OriginalPaymentN == PaymentId(p.ReversesN!.Value) &&
            (resolution.Errors.Contains(p.N)
                ? row.Type == "prior" && row.Gross == 0 && row.Day == p.Day
                : resolution.Refunds.Contains(p.N) && row.Type == "refund" && row.Gross == Cents(p.Amount) &&
                    row.Day == resolution.RefundDate));
    }

    private static DepositReviewContext ReviewContext(ReportPayment[] payments, ReportPayment[] disputed,
        IEnumerable<ReportEntry> history, SalesReportDocument[] preview, bool canResolve)
    {
        var original = history.Where(h => h.Kind == "Deposit").ToDictionary(h => h.PaymentN!.Value);
        var choices = disputed.Select(p => p.N).ToHashSet();
        long paid = 0;
        var entries = payments.Select(p =>
        {
            var report = original.GetValueOrDefault(p.N);
            paid += Cents(p.Amount);
            return new DepositPaymentRow(PaymentId(p.N), p.Day, p.Kind.ToString().ToLowerInvariant(), Cents(p.Amount),
                paid, p.ReversesN is long id ? PaymentId(id) : null, report?.Number,
                report == null ? null : Month(report.Period), null, choices.Contains(p.N));
        }).ToArray();
        var included = DefaultRows(preview);
        var receipt = preview.FirstOrDefault(r => r.Type == "sale");
        var deductions = included.Where(d => d.Type == "deduct").ToArray();
        return new(entries, receipt, included.Sum(d => d.Gross),
            -deductions.Where(d => d.FromNumber != null).Sum(d => d.Gross),
            -deductions.Where(d => d.FromNumber == null).Sum(d => d.Gross),
            receipt != null && included.Contains(receipt), canResolve);
    }

    private static SalesReportDocument[] DefaultRows(SalesReportDocument[] rows)
    {
        var allowed = rows.Where(Selectable).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        return rows.Where(d => d.Reason == null && d.Requires.All(allowed.Contains)).ToArray();
    }

    internal static DepositChoice[] ReadChoices(DepositReview entry) =>
        JsonSerializer.Deserialize<DepositChoice[]>(entry.Choices) ?? throw new InvalidOperationException();

    private static DepositResolution Decision(DepositReview review)
    {
        var selected = ReadChoices(review);
        HashSet<long> Chosen(string kind) => selected.Where(c => c.Kind == kind)
            .Select(c => long.Parse(c.PaymentN, CultureInfo.InvariantCulture)).ToHashSet();
        return new(Chosen("error"), Chosen("refund"), review.RefundDate);
    }

    internal async Task<DepositReviewPage?> DepositPageAsync(SalesReportData data, DateOnly period, int orderN,
        bool showNotes, string? ticket, string? error, CancellationToken ct)
    {
        var status = data.DepositReviews.SingleOrDefault(r => r.OrderN == orderN);
        if (status == null) return null;
        var entries = await db.DepositReviews.AsNoTracking().Where(r => r.CompanyN == data.CompanyN &&
                r.OrderN == orderN && r.Period == period && r.N <= status.Revision)
            .OrderByDescending(r => r.N).ToArrayAsync(ct);
        var context = data.ReviewContext;
        if (context == null && status.Resolved && entries.Length > 0)
            context = JsonSerializer.Deserialize<DepositReviewContext>(entries[0].Snapshot);
        if (context == null) return null;
        if (!context.CanResolve && !status.Resolved) ticket = null;
        var history = entries.Select(r => new DepositReviewHistory(r.ActorName, r.Created, r.Reopened, ReadChoices(r),
            r.Settlement, r.Note, r.RefundDate, Cents(r.RefundAmount))).ToArray();
        var payments = context.Payments;
        if (showNotes)
        {
            var notes = await db.OrderPayments.Where(p => p.OrderN == orderN && p.Note != null)
                .Select(p => new { p.N, p.Note }).ToDictionaryAsync(p => PaymentId(p.N), p => p.Note, ct);
            payments = payments.Select(p => p with { Note = notes.GetValueOrDefault(p.PaymentN) }).ToArray();
        }
        var rows = data.Number == null ? DefaultRows(data.Documents) :
            data.Documents.Where(d => data.Included.Contains(d.Key)).ToArray();
        return new(data.Month, orderN, data.Company, payments, context.Receipt, rows.Sum(r => r.Gross),
            rows.Where(r => r.Order == orderN).Sum(r => r.Gross), context.ErrorOrderTotal, context.OldBalance,
            context.NewBalance, data.Through, ticket, history, status.Resolved, data.Number != null, error,
            context.ReceiptIncluded);
    }
}
