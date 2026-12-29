using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin
{
    public class AdminOrderRowViewModel
    {
        public bool SplitRequested { get; set; }
        public int DocumentCount { get; set; }
        public bool ReadyInStore { get; set; }
        public bool NeedsTransfer { get; set; }
        public IReadOnlyList<(string Name, string? ImageUrl)> Preview { get; set; } = [];
        public int ItemCount => Order.OrderItems.Where(i => !i.IsService).Sum(i => i.Quantity);
        public int MoreItems => Math.Max(0, Order.OrderItems.Count(i => !i.IsService) - Preview.Count);
        public decimal? Paid { get; set; }
        public bool Tracked { get; set; }
        public Order  Order           { get; set; } = null!;
        public string UserDisplayName { get; set; } = string.Empty;
        public string UserEmail       { get; set; } = string.Empty;
    }

    public class AdminOrderListViewModel
    {
        public bool SplitRequested { get; set; }
        public int SplitRequestCount { get; set; }
        public bool SalesActive { get; set; }
        public Services.Shipping.DeliveryMethod? Delivery { get; set; }
        public Dictionary<OrderStatus, int> Counts { get; set; } = [];
        public int Page { get; set; }
        public int Pages { get; set; }
        public int PageSize { get; set; }
        public int Count { get; set; }
        public IEnumerable<AdminOrderRowViewModel> Rows         { get; set; } = [];
        public string? Search { get; set; }
        public OrderStatus?                        StatusFilter { get; set; }
    }
}
