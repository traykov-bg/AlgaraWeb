using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin
{
    public class AdminOrderDetailViewModel
    {
        public int? HistoricalReceiptN { get; set; }
        public WarehouseOption? SingleReport { get; set; }
        public List<WarehouseOption> Documents { get; set; } = [];
        public List<WarehouseOption> Invoices { get; set; } = [];
        public bool SalesActive { get; set; }
        public bool StockDocuments { get; set; }
        public bool AccountingDocuments { get; set; }
        public DateOnly? StockIssuedOn { get; set; }
        public List<HandoverStock> StockPreview { get; set; } = [];
        public Dictionary<OrderStatus, Algara.Web.Services.Payments.OrderStatusPaymentNotice> PaymentNotices { get; set; } = [];
        public bool CanOverridePayment { get; set; }
        public bool CanChange { get; set; }
        public bool Tracked { get; set; }
        public bool CanSchedule { get; set; }
        public string? OfferTerms { get; set; }
        public string? OfferDescription { get; set; }
        public IReadOnlyDictionary<int, string?> Images { get; set; } = new Dictionary<int, string?>();
        public decimal? Paid { get; set; }
        public AdminOrderUpfrontNotice? UpfrontNotice { get; set; }
        public decimal? RequiredDeposit { get; set; }
        public IReadOnlyList<ScheduleCalendarVisit> Visits { get; set; } = [];
        public IReadOnlyDictionary<string, string> ActorNames { get; set; } = new Dictionary<string, string>();
        public IReadOnlyList<OrderEvent> History { get; set; } = [];
        public Order                   Order           { get; set; } = null!;
        public string                  UserDisplayName { get; set; } = string.Empty;
        public string                  UserEmail       { get; set; } = string.Empty;
        public IEnumerable<OrderStatus> AllStatuses    { get; set; } = Enum.GetValues<OrderStatus>();
    }
}
