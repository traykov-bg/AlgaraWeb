using System.Globalization;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using static Algara.Web.Services.Warehouse.SalesReportRules;

namespace Algara.Web.Services.Warehouse;

internal sealed record ReportOrder(int N, int? PartnerN, string? ContactName, bool HasPhone, OrderStatus Status,
    bool Direct, decimal Total, bool InvoiceRequested, bool Split);
internal sealed record ReportHandover(int N, int OrderN, string Number, DateOnly Day, DateTime Created, Guid SubmissionId, int? PartnerN);
internal sealed record ReportPayment(long N, int OrderN, PaymentEntryKind Kind, DateOnly Day, DateTime Recorded,
    Guid SubmissionId, decimal Amount, long? ReversesN, string Location);
internal sealed record ReportEntry(int OrderN, int? DocumentN, long? PaymentN, string Kind, DateOnly Period,
    string Number, decimal Net, decimal Gross, bool IsSingle);
internal sealed record ReportNote(int OrderN, int? DocumentN, long? RefundN, string Number);
internal sealed record ReportBill(int OrderN, long SourceN, string Number, DateOnly Day, string Label, string? CreditNumbers);

internal sealed record ReportBuyer(string Kind, string Name)
{
    internal static ReportBuyer For(int? id, int? company, int? retail, string? name, string? contact, bool hasPhone)
    {
        if (id.HasValue && !string.IsNullOrWhiteSpace(name))
            return new(company.HasValue ? "firm" : id == retail ? "retail" : "person", name);
        if (!id.HasValue && !string.IsNullOrWhiteSpace(contact) && hasPhone)
            return new("contact", contact.Trim());
        return new("unknown", string.IsNullOrWhiteSpace(contact) ? "Без данни за получател" : contact);
    }
}

// One order has at most one handover. All sources for it are inspected together before
// the operator's omissions are applied. A prior report is always read at its frozen amounts.
internal sealed class ReportAccount(DateOnly month, ReportOrder order, ReportBuyer buyer, ReportHandover[] sales,
    ReportBill[] bills, ReportBill[] advances, ReportNote[] notes, ReportEntry[] history,
    HashSet<DateOnly> closed, HashSet<int> legacy)
{
    private readonly ReportHandover? sale = sales.Length == 1 ? sales[0] : null;
    private readonly ReportEntry? single = history.SingleOrDefault(h => h.IsSingle && h.Kind == "Sale");
    private static string DocumentKey(int n) => "d" + n.ToString(CultureInfo.InvariantCulture);
    private static string PaymentKey(long n) => "p" + n.ToString(CultureInfo.InvariantCulture);
    private bool Current(DateOnly day) => First(day) == month;
    private static SalesReportDocument Hold(SalesReportDocument row, string reason) =>
        row with { Review = true, Reason = reason };

    private SalesReportDocument LinkedToSingle(SalesReportDocument row, bool exclude) => row with
    {
        SingleNumber = single!.Number, SingleDocumentN = single.DocumentN,
        Reason = exclude ? "Отчет продажба №" + single.Number : row.Reason
    };

    private SalesReportDocument Billed(SalesReportDocument row, ReportBill bill, string? note)
    {
        var other = !Current(bill.Day);
        var correction = row.Type is "credit" or "return";
        var included = correction && bill.CreditNumbers != null &&
            JsonSerializer.Deserialize<string[]>(bill.CreditNumbers)?.Contains(row.No) == true;
        var pending = (correction || row.Type == "refund" && bill.CreditNumbers == null) &&
            row.Gross < 0 && note == null && !included;
        var detail = note != null ? "Кредитно известие №" + note :
            (pending ? "За кредитно известие · " : included ? "Включена в сумата · " : "") + bill.Label + " №" + bill.Number;
        return row with
        {
            Invoice = bill.Number, InvoiceDay = bill.Day, Category = bill.Label, Note = note, Review = other || pending,
            Reason = (other ? "Фактура в друг месец · " : "") + detail
        };
    }

    private SalesReportDocument Classify(SalesReportDocument row) => row.Kind switch
    {
        "firm" => Hold(row, row.Type == "deposit" ? "Капаро от фирма без авансова фактура" : "Документ към фирма без фактура"),
        "unknown" => Hold(row, "Проверете получателя на документа"),
        _ when order.InvoiceRequested && row.Type is "sale" or "deposit" =>
            Hold(row, "По поръчката е поискана фактура. Проверете фактурирането."),
        _ => row
    };

    internal static SalesReportDocument Receipt(Document d, ReportBuyer party, ReportHandover? original)
    {
        var sign = d.DocumentTypeN == DocumentType.Receipt ? 1 : -1;
        var name = SalesQueries.Party(d.PartnerSnapshot, true);
        var lines = Lines(d);
        var row = new SalesReportDocument
        {
            Key = DocumentKey(d.N), DocumentN = d.N > 0 ? d.N : null,
            Order = d.OrderN ?? 0, No = d.Number, Day = d.OriginalCreatedAtUtc.HasValue ? d.PostedOn : d.DocumentDate,
            Type = sign > 0 ? "sale" : d.Items.All(i => i.ValueOnly) ? "credit" : "return",
            OriginN = original?.N, Origin = original?.Number, OriginalDay = original?.Day,
            Kind = party.Kind, Buyer = string.IsNullOrWhiteSpace(name) ? party.Name : name,
            StoreN = d.StoreN, Store = SalesQueries.Party(d.IssuerSnapshot, true), PartnerN = d.PartnerN,
            Gross = sign * Cents(d.TotalAmount), Net = sign * Cents(d.NetAmount), Vat = sign * Cents(d.VatAmount),
            Paid = Cents(d.PaidAtIssue), Lines = lines
        };
        if (lines.Length == 0 || lines.Sum(l => l.Gross) != row.Gross || lines.Sum(l => l.Net) != row.Net ||
            row.Net + row.Vat != row.Gross || d.Items.Any(i => !i.UnitPriceIncludesVat))
            return Hold(row, "Проверете редовете и сумите на разписката");
        return row;
    }

    public IEnumerable<SalesReportDocument> Build(Document[] documents, ReportPayment[] payments)
    {
        var ledger = new List<SalesReportDocument>();
        var problem = order.Split ? "Проверете разпределените плащания по поръчката" : null;
        if (sales.Length > 1) problem = "Повече от една продажба по поръчката";
        if (sale == null && order.Status is OrderStatus.Shipped or OrderStatus.Delivered)
            problem = "Поръчката е предадена без свързана стокова разписка";
        if (!order.Direct)
        {
            var commonIssue = problem;
            var reversals = payments.Where(p => p.ReversesN.HasValue && BeforeHandover(p))
                .ToLookup(p => p.ReversesN!.Value);
            foreach (var payment in payments.Where(p => p.Kind == PaymentEntryKind.Receipt && p.Amount > 0 && BeforeHandover(p)))
            {
                var issue = AddPayment(ledger, payment, reversals, commonIssue);
                problem ??= issue;
            }
            foreach (var allocation in payments.Where(p => p.Kind == PaymentEntryKind.Allocation &&
                         p.Amount > 0 && Current(p.Day) && BeforeHandover(p)))
                ledger.Add(Hold(Deposit(allocation), "Разпределено плащане по разделена поръчка"));
        }

        var saleRow = documents.FirstOrDefault(d => d.DocumentTypeN == DocumentType.Receipt);
        SalesReportDocument? handover = null;
        if (saleRow != null)
        {
            handover = Describe(saleRow);
            if (handover.Reason == null)
            {
                if (advances.Length != 0) problem = "Има авансова фактура. Проверете окончателното фактуриране";
                if (saleRow.TotalAmount != order.Total || -ledger.Where(d => d.Type == "deduct").Sum(d => d.Gross) > handover.Gross)
                    problem = "Проверете сумата на продажбата и капарата";
                if (problem != null) handover = Hold(handover, problem);
            }
            yield return handover;
        }
        foreach (var row in ledger)
            if (row.Type != "deduct" || handover is { Reason: null })
                yield return row.Type == "deduct" ? row with { Store = handover!.Store, StoreN = handover.StoreN } : row;

        foreach (var credit in documents.Where(d => d.DocumentTypeN == DocumentType.Credit))
        {
            var row = Describe(credit);
            if (row.Reason == null && sale != null)
            {
                // A separately reported sale is already final, even in this same month.
                if (single?.DocumentN == sale.N)
                    row = LinkedToSingle(row, false);
                else if (Current(sale.Day))
                    row = handover is { Reason: null }
                        ? row with { Requires = [handover.Key] }
                        : Hold(row, "Проверете изходната стокова разписка");
                else if (!legacy.Contains(sale.N) && !history.Any(h => h.DocumentN == sale.N && h.Kind == "Sale"))
                    row = Hold(row, "Изходната разписка липсва в приключен отчет за " + Month(sale.Day));
            }
            yield return row;
        }
    }

    private SalesReportDocument Describe(Document d)
    {
        var original = d.DocumentTypeN == DocumentType.Credit ? sale : null;
        var row = Receipt(d, buyer, original);
        var bill = bills.FirstOrDefault(b => b.SourceN == (d.SourceDocumentN ?? d.N));
        if (bill != null) return Billed(row, bill, notes.FirstOrDefault(n => n.DocumentN == d.N)?.Number);
        if (single?.DocumentN == d.N) return LinkedToSingle(row, true);
        if (history.Any(h => h.DocumentN == d.N) || legacy.Contains(d.N))
            return Hold(row, "Включена в предишен отчет");
        // The receipt can name a different firm or retail customer from the original order.
        // A credit must always retain the original receipt's recipient.
        if (sale == null || d.PartnerN != sale.PartnerN || d.Partner?.CompanyPartnerN != null && buyer.Kind != "firm" ||
            (d.SourceDocumentN ?? d.N) != sale.N || d.DocumentDate < sale.Day || original != null && d.SourceDocumentN == null)
            return Hold(row, "Проверете връзката с продажбата и получателя");
        return Classify(row);
    }

    private bool BeforeHandover(ReportPayment payment) => sale == null ||
        payment.Recorded <= sale.Created && payment.SubmissionId != sale.SubmissionId && payment.Day <= sale.Day;

    private SalesReportDocument Deposit(ReportPayment payment)
    {
        var gross = Cents(payment.Amount);
        var net = AdvanceNet(gross);
        return new()
        {
            Key = PaymentKey(payment.N), Type = "deposit", PaymentN = payment.N.ToString(CultureInfo.InvariantCulture),
            No = payment.N.ToString(CultureInfo.InvariantCulture), Order = order.N, Day = payment.Day,
            Kind = buyer.Kind, Buyer = buyer.Name, PartnerN = order.PartnerN, Store = payment.Location,
            Net = net, Gross = gross, Vat = gross - net, Paid = gross
        };
    }

    private string? AddPayment(List<SalesReportDocument> ledger, ReportPayment payment,
        ILookup<long, ReportPayment> reversals, string? pending)
    {
        var current = Current(payment.Day);
        var deposit = Deposit(payment);
        var advance = advances.FirstOrDefault(b => b.SourceN == payment.N);
        var bill = advance ?? bills.FirstOrDefault();
        var prior = history.FirstOrDefault(h => h.PaymentN == payment.N && h.Kind == "Deposit");
        var changes = reversals[payment.N].ToArray();
        foreach (var adjustment in changes.SelectMany(p => reversals[p.N]).Where(p => Current(p.Day)))
            ledger.Add(Hold(Reversal(adjustment, deposit, AdvanceNet(Cents(adjustment.Amount))),
                "Корекция на върнато капаро. Проверете плащането и предходното връщане."));
        if (bill != null)
        {
            if (current) ledger.Add(Billed(deposit, bill, null));
            foreach (var reversal in changes.Where(p => Current(p.Day)))
                ledger.Add(Billed(Reversal(reversal, deposit, AdvanceNet(Cents(reversal.Amount))), bill,
                    notes.FirstOrDefault(n => n.RefundN == reversal.N)?.Number));
            return null;
        }
        // The single report includes the entire handover. Payments received this month
        // were never reported separately, so neither they nor their reversals contribute again.
        if (current && single?.Period == month)
        {
            ledger.Add(LinkedToSingle(deposit, true));
            foreach (var reversal in changes.Where(p => Current(p.Day)))
                ledger.Add(LinkedToSingle(Reversal(reversal, deposit, AdvanceNet(Cents(reversal.Amount))), true));
            return null;
        }
        // An omitted payment in an already closed period contributes nothing. Its later
        // handover is included at full value. Never deduct a mere order deposit estimate.
        if (!current && prior == null && closed.Contains(First(payment.Day))) return null;

        var issue = pending;
        if (current && order.InvoiceRequested)
            issue = "По поръчката е поискана фактура. Проверете фактурирането.";
        if (current && advances.Length != 0)
            issue = "По друга част от аванса има фактура. Проверете плащанията преди отчитане";
        if (!current && prior == null)
            issue = "Първо сверете капарото за " + Month(payment.Day) + " в предишния отчет";
        if (prior != null && (prior.Period != First(payment.Day) || Cents(prior.Gross) != deposit.Gross))
            issue = "Капарото се различава от приключения отчет";
        // A refund before a separately reported handover still belongs to the month of
        // the refund. The single report deducted only the balance after that refund.
        if (history.Any(h => h.PaymentN == payment.N && h.Kind == "Deduction" && !h.IsSingle))
            issue = "Капарото вече е приспаднато";
        if (changes.Any(p => p.Day < payment.Day || p.Amount >= 0 || reversals[p.N].Any()) ||
            payment.Amount + changes.Sum(p => p.Amount) < 0)
            issue = "Проверете корекциите по капарото";
        var balance = prior == null ? deposit.Gross : Cents(prior.Gross);
        var basis = prior == null ? deposit.Net : Cents(prior.Net);
        var refunds = new List<SalesReportDocument>();
        foreach (var reversal in changes)
        {
            var next = balance + Cents(reversal.Amount);
            var nextBasis = AdvanceNet(next);
            var refund = Reversal(reversal, deposit, nextBasis - basis);
            if (Current(reversal.Day))
                refunds.Add(refund with { Requires = current ? [deposit.Key] : [], FromNumber = prior?.Number });
            else
            {
                var reported = history.FirstOrDefault(h => h.PaymentN == reversal.N && h.Kind == "Refund");
                if (reported == null || reported.Gross != reversal.Amount || Cents(reported.Net) != refund.Net)
                    issue = "Проверете отчитането на върнатото капаро за " + Month(reversal.Day);
            }
            balance = next;
            basis = nextBasis;
        }
        if (current) ledger.Add(issue == null ? Classify(deposit) : Hold(deposit, issue));
        foreach (var refund in refunds)
            ledger.Add(issue == null ? Classify(refund) : Hold(refund, issue));
        if (issue != null || sale == null || !Current(sale.Day) || balance <= 0) return issue;
        ledger.Add(deposit with
        {
            Key = "a" + deposit.No, Type = "deduct", OriginN = sale.N, Origin = sale.Number,
            OriginalDay = deposit.Day, Day = sale.Day, FromNumber = prior?.Number, Paid = 0,
            Gross = -balance, Net = -basis, Vat = basis - balance,
            Requires = current ? [DocumentKey(sale.N), deposit.Key] : [DocumentKey(sale.N)]
        });
        return null;
    }

    private static SalesReportDocument Reversal(ReportPayment reversal, SalesReportDocument deposit, long net)
    {
        var gross = Cents(reversal.Amount);
        var no = reversal.N.ToString(CultureInfo.InvariantCulture);
        return deposit with
        {
            Key = PaymentKey(reversal.N), Type = "refund", PaymentN = no, No = no, OriginalPaymentN = deposit.No,
            OriginalDay = deposit.Day, Day = reversal.Day, Store = reversal.Location,
            Net = net, Gross = gross, Vat = gross - net, Paid = gross
        };
    }
}
