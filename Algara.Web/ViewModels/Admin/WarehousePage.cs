using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Algara.Web.ViewModels.Admin;

public sealed class WarehouseFilter
{
    public string Tab { get; set; } = "stock";
    public string? Operation { get; set; }
    public string? Q { get; set; }
    public string? State { get; set; }
    public int? StoreN { get; set; }
    public int? SelectedStoreN { get; set; }
    public int? TypeN { get; set; }
    public DocumentDirection? Direction { get; set; }
    public int? PartnerN { get; set; }
    public int? MethodN { get; set; }
    public int? ProductN { get; set; }
    public int? VariantN { get; set; }
    public int? OrderN { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public bool AllDates { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;

    public void Normalize(DateOnly today)
    {
        if (Operation is not ("delivery" or "opening" or "production" or "transfer" or "inventory" or "scrap"))
            Operation = null;
        Tab = Tab switch
        {
            "moves" or "deliveries" or "debts" or "outgoing" or "stock" or "reconcile" => Tab,
            _ => "stock"
        };
        if (Tab != "moves" || Direction is not (DocumentDirection.Incoming or DocumentDirection.Outgoing))
            Direction = null;
        if (Tab == "moves" && !AllDates && !From.HasValue && !To.HasValue && !ProductN.HasValue)
        {
            From = today.AddDays(-29);
            To = today;
        }
        if (Tab == "debts" && State == null) State = "open";
        Q = string.IsNullOrWhiteSpace(Q) ? null : Q.Trim();
        var maxLength = Tab == "reconcile" ? 150 : 120;
        if (Q?.Length > maxLength) Q = Q[..maxLength];
        PageSize = PageSize is 10 or 50 ? PageSize : 20;
    }

    public string ListController => Tab == "reconcile" ? "AdminWarehouseReconciliation" : "AdminWarehouse";

    // Keep only the list context. A different operation must not inherit the previous form.
    public Dictionary<string, string?> Routes(bool backToList = false)
    {
        var reconcile = Tab == "reconcile" && backToList;
        var values = new Dictionary<string, string?>
        {
            ["tab"] = reconcile ? null : Tab, ["q"] = Q, ["state"] = State,
            ["storeN"] = StoreN?.ToString(), ["typeN"] = TypeN?.ToString(),
            ["direction"] = ((int?)Direction)?.ToString(),
            ["partnerN"] = PartnerN?.ToString(), ["methodN"] = MethodN?.ToString(),
            ["productN"] = Tab == "stock" ? null : ProductN?.ToString(),
            ["variantN"] = Tab == "stock" ? null : VariantN?.ToString(),
            ["orderN"] = OrderN?.ToString(),
            ["from"] = From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["allDates"] = AllDates ? "true" : null,
            ["page"] = Page > 1 ? Page.ToString() : null,
            [reconcile ? "size" : "pageSize"] = PageSize == 20 ? null : PageSize.ToString()
        };
        return values.Where(kv => kv.Value != null).ToDictionary();
    }
}

public sealed class WarehousePage
{
    public WarehousePermissions Access { get; init; } = new();
    public WarehouseFilter Filter { get; init; } = new();
    public WarehouseInput Draft { get; set; } = new();
    public string? Error { get; set; }
    public DateOnly Today { get; init; }
    public int CompanyN { get; init; }
    public string? CompanyName { get; init; }
    public List<WarehouseStoreOption> Stores { get; set; } = [];
    public int SuggestedStoreN()
    {
        if (Filter.SelectedStoreN is int selected) return selected;
        if (Filter.StoreN is int filtered) return filtered;
        if (Stores.Count == 1) return Stores[0].N;
        if (Filter.Operation == "production")
        {
            var workshops = Stores.Where(s => s.StoreType == StoreType.Production).Take(2).ToList();
            if (workshops.Count == 1) return workshops[0].N;
        }
        return 0;
    }
    public List<WarehouseOption> Types { get; set; } = [];
    public List<WarehouseOption> Methods { get; set; } = [];
    public WarehouseSupplier? Supplier { get; set; }
    public List<WarehouseProduct> Products { get; set; } = [];
    public List<WarehouseStockRow> Stocks { get; set; } = [];
    public List<WarehouseMovementRow> Movements { get; set; } = [];
    public List<WarehouseBill> Bills { get; set; } = [];
    public List<WarehousePaidRow> Payments { get; set; } = [];
    public List<(string Label, string Value)> Summary { get; } = [];
    public int Count { get; private set; }
    public int Pages => Math.Max(1, (int)Math.Ceiling(Count / (double)Filter.PageSize));
    public int Skip => (Filter.Page - 1) * Filter.PageSize;
    public void SetCount(int count)
    {
        Count = count;
        Filter.Page = Math.Clamp(Filter.Page, 1, Pages);
    }
}

public sealed record WarehouseOption(int N, string Name);
public sealed record WarehouseStoreOption(int N, string Name, StoreType StoreType, bool IncludeInAvailability);
public sealed record WarehouseSupplier(int N, string Name, string Code, string? Eik, bool Gross);
public sealed record WarehouseOrderLine(int N, int OrderN, int ProductN, int? VariantN, string? Name, int Quantity);
public sealed record WarehouseProduct(int ProductN, int? VariantN, string Name, string Sku, string? Variant)
{
    public List<WarehouseBalance> Stores { get; set; } = [];
}
public sealed record WarehouseBalance(int StoreN, int ProductN, int? VariantN, int Quantity, int Reserved,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    decimal? Value, string Version);
public sealed class WarehouseStockRow
{
    public int ProductN { get; init; }
    public int? VariantN { get; init; }
    public string Name { get; init; } = "";
    public string Sku { get; init; } = "";
    public string? Variant { get; init; }
    public long Quantity { get; init; }
    public long Reserved { get; init; }
    public int? ActiveSiteFree { get; set; }
    public List<WarehouseBalance> Stores { get; set; } = [];
    public long SiteAvailability(IReadOnlySet<int> enabledStores) =>
        Stores.Where(s => enabledStores.Contains(s.StoreN)).Sum(s => (long)s.Quantity - s.Reserved);
}
public sealed record WarehouseMovementRow(int? DocumentN, int TypeN, DocumentDirection Direction, string Type, string Number, DateOnly PostedOn, string Store,
    string Name, string Sku, int Quantity, decimal? Value, decimal? Revaluation, int QuantityAfter, decimal? StockValueAfter);
public sealed class WarehouseBill
{
    public int N { get; init; }
    public int? SupplierCompanyN { get; init; }
    public string SettlementKey => (IsExpense ? "I:" : "D:") + N;
    public string SettlementName => (IsExpense ? "Разходна фактура №" : "Доставка №") + Number;
    public DateOnly DocumentDate { get; init; }
    public bool IsExpense { get; init; }
    public string Number { get; init; } = "";
    public bool Internal { get; init; }
    public string Supplier { get; init; } = "";
    public string Store { get; init; } = "";
    public DateOnly PostedOn { get; init; }
    public DateOnly? DueOn { get; init; }
    public string? FirstItem { get; init; }
    public int Lines { get; init; }
    public long Quantity { get; init; }
    public decimal Net { get; init; }
    public decimal Total { get; init; }
    public decimal Adjustment { get; init; }
    public decimal Paid { get; init; }
    public decimal AdjustedTotal => Total + Adjustment;
    public decimal Balance => AdjustedTotal - Paid;
}
public sealed record WarehousePaidRow(int? DocumentN, int? InvoiceN, string Number, string Supplier, DateOnly PaidOn, string Method, decimal Amount);
public sealed record WarehouseSupplierDocument(int N, int TypeN, string Number, bool Internal, DateOnly Date, decimal Amount, int? ReturnN = null);
public sealed record WarehouseParty(string SiteName, WarehouseSite? Site);
public sealed record WarehouseSite(string SiteName);
public sealed class WarehouseDocumentPage
{
    public WarehousePermissions Access { get; init; } = new();
    public WarehouseFilter? Origin { get; set; }
    public int CompanyN { get; init; }
    public string CompanyName { get; init; } = "";
    public string StoreName { get; init; } = "";
    public string? PartnerName { get; init; }
    public required Document Document { get; init; }
    public bool IsDelivery => Document.DocumentTypeN == DocumentType.Receipt && Document.Direction == DocumentDirection.Incoming;
    public string Type { get; init; } = "";
    public DateOnly Today { get; init; }
    public string? Error { get; set; }
    public List<WarehouseOption> Methods { get; set; } = [];
    public List<WarehouseOption> Related { get; set; } = [];
    public List<WarehouseSupplierDocument> SupplierDocuments { get; set; } = [];
    public Dictionary<int, int> InvoicedUnits { get; set; } = [];
    public Dictionary<int, int> ReturnedUnbilled { get; set; } = [];
    public decimal ReturnedUnbilledAmount { get; set; }
    public int RemainingUnits => Document.Items.Sum(i => i.Units - InvoicedUnits.GetValueOrDefault(i.N) - ReturnedUnbilled.GetValueOrDefault(i.N));
    public decimal RemainingAmount => Document.TotalAmount - ReturnedUnbilledAmount -
        SupplierDocuments.Where(i => i.TypeN == InvoiceType.Sale).Sum(i => i.Amount);
    public decimal Revaluation { get; set; }
    public decimal Adjustment { get; set; }
    public decimal AdjustedTotal => Document.TotalAmount + Adjustment;
    public decimal Paid => Document.SupplierPayments.Sum(p => p.Amount);
    public decimal Balance => AdjustedTotal - Paid;
    public SupplierPaymentInput Payment { get; set; } = new();
    public SupplierReferenceInput Reference { get; set; } = new();
    public WarehouseInput? ReturnTransfer { get; set; }
}
