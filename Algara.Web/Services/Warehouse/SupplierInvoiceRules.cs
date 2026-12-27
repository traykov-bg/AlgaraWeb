using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public static class SupplierInvoiceRules
{
    public const string Stale = "Данните са променени. Заредете отново редовете и проверете остатъка.";
    public const string Duplicate = "Вече има такъв документ със същия номер от този доставчик.";

    // StockValue is the net amount allocated when the entire delivery was posted.
    // Allocate gross cents across that same set, including fully invoiced lines.
    public static Dictionary<int, decimal>? GrossByItem(Document delivery)
    {
        var lines = delivery.Items.OrderBy(r => r.N).ToArray();
        if (lines.Length == 0 || lines.Any(r => r.StockValue is null or < 0 || r.Quantity <= 0 ||
            r.VatRate is not (0 or 20) || r.IsService || r.ValueOnly) ||
            lines.Sum(r => r.StockValue) != delivery.NetAmount || delivery.NetAmount > delivery.TotalAmount)
            return null;

        var exact = lines.ToDictionary(r => r.N, r => r.UnitPrice * r.Quantity * (100m - r.Discount) / 100m *
            (r.UnitPriceIncludesVat ? 1m : 1m + r.VatRate / 100m));
        if (Round(exact.Values.Sum()) != delivery.TotalAmount) return null;
        var gross = lines.ToDictionary(r => r.N, r => Math.Max(r.StockValue!.Value, decimal.Floor(exact[r.N] * 100m) / 100m));
        var cents = (int)((delivery.TotalAmount - gross.Values.Sum()) * 100m);
        var candidates = lines.Where(r => r.VatRate > 0).ToArray();
        if (cents > 0)
        {
            foreach (var r in candidates.OrderByDescending(r => exact[r.N] - gross[r.N]).Take(cents))
                gross[r.N] += .01m;
        }
        // A rounded net can exceed the gross floor by a cent. Never assign negative VAT.
        while (cents < 0)
        {
            var donors = candidates.Where(r => gross[r.N] > r.StockValue)
                .OrderByDescending(r => gross[r.N] - exact[r.N]).Take(-cents).ToList();
            if (donors.Count == 0) return null;
            foreach (var r in donors) gross[r.N] -= .01m;
            cents += donors.Count;
        }
        return gross.Values.Sum() == delivery.TotalAmount ? gross : null;
    }

    private static decimal Round(decimal x) => decimal.Round(x, 2, MidpointRounding.AwayFromZero);

    public static (decimal Net, decimal Vat) Portion(SupplierInvoiceSource row, int quantity)
    {
        var net = SaleRules.Share(row.Net, row.Remaining, quantity, 2);
        var gross = SaleRules.Share(row.Net + row.Vat, row.Remaining, quantity, 2);
        return (net, gross - net);
    }

    public static (decimal Net, decimal Vat) Adjustment(SupplierInvoiceSource row, int type, decimal net)
    {
        if (type == InvoiceType.Debit) return (net, Round(net * row.Rate / 100m));
        if (type != InvoiceType.Credit || net <= 0 || net > row.Net) throw new ArgumentOutOfRangeException(nameof(net));
        return (-net, -Round(row.Vat * net / row.Net));
    }

    public static string? Check(SupplierInvoiceInput form, DateOnly today)
    {
        if (form.TypeN is not (InvoiceType.Sale or InvoiceType.Credit or InvoiceType.Debit) ||
            form.SubmissionId == Guid.Empty || form.SupplierN <= 0 || form.CompanyN <= 0 ||
            form.SupplierN == form.CompanyN || (form.TypeN == InvoiceType.Sale) != (form.SourceN == null) ||
            form.Expense && form.SourceN != null || form.SourceN is <= 0 ||
            form.ReturnN.HasValue && (form.ReturnN <= 0 || form.TypeN != InvoiceType.Credit)) return Stale;
        if (form.Date == null || form.Date > today || form.Date < new DateOnly(2000, 1, 1))
            return "Проверете датата на получения документ.";
        if (form.Expense && (form.DueOn == null || form.DueOn < form.Date))
            return "Падежът не може да предхожда датата на фактурата.";
        if (form.Number?.Trim().Length > 64 || form.Number?.Any(char.IsControl) == true)
            return "Въведете номер от доставчика до 64 знака на един ред.";
        if (form.SourceN.HasValue && (string.IsNullOrWhiteSpace(form.Reason) || form.Reason.Trim().Length > 1000))
            return "Посочете основание за известието до 1000 знака.";
        if (form.Gross is not decimal gross || !PaymentRules.Money(gross))
            return "Въведете положителната сума с ДДС от оригинала с до два знака след десетичната запетая.";
        if (form.Rows.Count == 0 || form.Expense && form.Rows.Count > 100 ||
            !form.Expense && form.Rows.Select(r => r.N).Distinct().Count() != form.Rows.Count)
            return "Проверете избраните редове. Допускат се до 100 реда с разходи.";
        return null;
    }

    public static string? Fill(SupplierInvoicePage page, IReadOnlyDictionary<int, DocumentItem> goods,
        IReadOnlyDictionary<int, InvoiceItem> originals)
    {
        var form = page.Input;
        var invoice = page.Invoice;
        if (Check(form, page.Today) is { } problem) return problem;
        if (page.DuplicateN != null) return Duplicate;
        if (page.Original?.Date > form.Date) return "Датата на известието е преди датата на фактурата.";
        var sources = page.Sources.ToDictionary(s => s.N);
        if (form.ReturnN != null && (page.ReturnNumber == null || page.Original?.Expense != false ||
            form.Rows.Count != sources.Count || form.Rows.Any(r => !sources.TryGetValue(r.N, out var s) ||
                r.Net != s.Net || s.Net + s.Vat <= 0))) return Stale;
        var number = form.Number?.Trim();
        invoice.IsSupplierNumber = !string.IsNullOrWhiteSpace(number);
        if (!invoice.IsSupplierNumber && page.LastNumber == long.MaxValue)
            return "Броячът за входящи документи е изчерпан.";
        invoice.Number = invoice.IsSupplierNumber ? number! : (page.LastNumber + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        invoice.CompanyN = form.CompanyN;
        invoice.PartnerN = form.SupplierN;
        invoice.InvoiceTypeN = form.TypeN;
        invoice.InvoiceNumberN = InvoiceNumber.Received;
        invoice.Direction = DocumentDirection.Incoming;
        invoice.Status = "Received";
        invoice.SubmissionId = form.SubmissionId;
        invoice.InvoiceDate = invoice.TaxDate = form.Date!.Value;
        invoice.DueOn = form.Expense ? form.DueOn : null;
        invoice.Supplier = new SupplierInvoiceDetail
        {
            IsExpense = form.Expense, SourceInvoiceN = form.SourceN, ReturnDocumentN = form.ReturnN,
            Reason = form.SourceN.HasValue ? form.Reason?.Trim() : null
        };
        foreach (var row in form.Rows)
        {
            var item = new InvoiceItem { Quantity = 1, Unit = "бр.", LineType = InvoiceLineType.Sale };
            if (form.Expense)
            {
                if (row.N != 0 || row.Net is not decimal net || !PaymentRules.Money(net) ||
                    row.Rate is not (0 or 20) || string.IsNullOrWhiteSpace(row.Name) || row.Name.Trim().Length > 400)
                    return "Въведете описание до 400 знака, сума без ДДС и ставка за всяка услуга или разход.";
                item.Name = row.Name.Trim();
                item.IsService = true;
                item.VatRate = row.Rate;
                item.NetAmount = net;
                item.VatAmount = Round(net * row.Rate / 100m);
            }
            else if (!sources.TryGetValue(row.N, out var source)) return Stale;
            else if (form.SourceN.HasValue)
            {
                if (row.Net is null || row.Net == 0 && !form.ReturnN.HasValue) continue;
                if (!originals.TryGetValue(row.N, out var original)) return Stale;
                if (form.ReturnN == null && (source.Remaining <= 0 || !PaymentRules.Money(row.Net.Value)))
                    return "Въведете положителна сума без ДДС за коригираните редове.";
                if (form.TypeN == InvoiceType.Credit && row.Net > source.Net)
                    return $"Намалението за „{source.Name}“ надхвърля остатъка от {source.Net:N2} € без ДДС.";
                item.SourceInvoiceItemN = original.N;
                item.LineType = form.TypeN == InvoiceType.Credit ? InvoiceLineType.Credit : InvoiceLineType.Debit;
                item.ProductN = original.ProductN;
                item.VariantN = original.VariantN;
                item.Name = original.Name;
                item.Sku = original.Sku;
                item.Specification = original.Specification;
                item.IsService = original.IsService;
                item.VatRate = original.VatRate;
                (item.NetAmount, item.VatAmount) = form.ReturnN.HasValue
                    ? (-source.Net, -source.Vat) : Adjustment(source, form.TypeN, row.Net.Value);
            }
            else
            {
                if (row.Quantity == 0) continue;
                if (row.Quantity is not int qty || qty < 1 || qty > source.Remaining)
                    return $"За „{source.Name}“ въведете от 0 до {source.Remaining} бр.";
                if (!goods.TryGetValue(row.N, out var line)) return Stale;
                item.DocumentItemN = line.N;
                item.Quantity = qty;
                item.ProductN = line.ProductN;
                item.VariantN = line.VariantN;
                item.Name = line.Name;
                item.Sku = line.Sku;
                item.Specification = line.Specification;
                item.Unit = line.Unit;
                item.VatRate = line.VatRate;
                item.Discount = line.Discount;
                item.UnitPrice = line.UnitPriceIncludesVat
                    ? decimal.Round(line.UnitPrice * 100m / (100m + line.VatRate), 6, MidpointRounding.AwayFromZero)
                    : line.UnitPrice;
                (item.NetAmount, item.VatAmount) = Portion(source, qty);
            }
            if (!item.DocumentItemN.HasValue) item.UnitPrice = item.NetAmount;
            item.TotalAmount = item.NetAmount + item.VatAmount;
            item.SupplierInvoice = invoice.Supplier;
            invoice.Items.Add(item);
        }
        if (invoice.Items.Count == 0) return "Въведете поне един ред за завеждане.";
        invoice.NetAmount = invoice.Items.Sum(i => i.NetAmount);
        invoice.VatAmount = invoice.Items.Sum(i => i.VatAmount);
        invoice.TotalAmount = invoice.NetAmount + invoice.VatAmount;
        if (Math.Abs(invoice.TotalAmount) != form.Gross)
            return $"Редовете дават {Math.Abs(invoice.TotalAmount):N2} € с ДДС. Сверете сумата с оригинала.";
        return null;
    }

    public static string Fingerprint(SupplierInvoicePage page)
    {
        var invoice = page.Invoice;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            page.Input, page.Original, page.Sources, page.Balances, page.ReturnNumber,
            invoice.IssuerSnapshot, invoice.PartnerSnapshot, invoice.Number, invoice.NetAmount, invoice.VatAmount,
            Rows = invoice.Items.Select(r => new { r.DocumentItemN, r.SourceInvoiceItemN, r.ProductN, r.VariantN,
                r.Sku, r.Name, r.Specification, r.Quantity, r.UnitPrice, r.Discount, r.VatRate, r.NetAmount, r.VatAmount })
        })));
    }
}
