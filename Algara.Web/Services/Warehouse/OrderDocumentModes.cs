using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public enum OrderDocumentMode { OrdersOnly, Stock, Accounting }

public static class OrderDocumentModes
{
    public const string StockDisabled = "Складовите документи за клиенти са изключени за фирмата.";
    public const string AccountingDisabled = "Счетоводните документи за клиенти са изключени за фирмата.";

    public static Task<OrderDocumentMode> GetAsync(ShopDbContext db, CancellationToken ct) =>
        Current(db).Select(a => !a.StockDocumentsEnabled ? OrderDocumentMode.OrdersOnly :
            a.AccountingDocumentsEnabled ? OrderDocumentMode.Accounting : OrderDocumentMode.Stock)
            .SingleOrDefaultAsync(ct);

    internal static IQueryable<WarehouseActivation> Current(ShopDbContext db) =>
        db.WarehouseActivations.Where(a => db.OwnCompanyRegisters.Any(r =>
            r.N == OwnCompanyRegister.SingletonN && r.CompanyN == a.CompanyN));

    // Share only the UI lookup. Posting always reads the current flags under the warehouse lock.
    public static async Task<OrderDocumentMode> ForRequestAsync(HttpContext context)
    {
        if (context.Items[typeof(OrderDocumentModes)] is OrderDocumentMode mode) return mode;
        var db = context.RequestServices.GetRequiredService<ShopDbContext>();
        mode = await GetAsync(db, context.RequestAborted);
        context.Items[typeof(OrderDocumentModes)] = mode;
        return mode;
    }

    internal static OrderDocumentMode RequiredForWrite(Type entity, string[] permissions)
    {
        // Incoming invoices use the same entity type. Only customer operations require these grants.
        if (permissions.Contains(PermissionCatalog.Sales.Issue) || entity == typeof(SalesReport) ||
            entity == typeof(InvoiceCancellation) ||
            entity == typeof(Invoice) && permissions.Contains(PermissionCatalog.Sales.Correct))
            return OrderDocumentMode.Accounting;
        if (entity == typeof(Document) && permissions.Any(p => p is PermissionCatalog.Sales.Handover
                or PermissionCatalog.Sales.Correct or PermissionCatalog.Sales.Cancel))
            return OrderDocumentMode.Stock;
        return OrderDocumentMode.OrdersOnly;
    }

    internal static string? BlockReason(OrderDocumentMode current, OrderDocumentMode required) =>
        current >= required ? null : required == OrderDocumentMode.Accounting ? AccountingDisabled : StockDisabled;
}
