using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record WarehousePermissions
{
    public bool Stock { get; init; }
    public bool Transfer { get; init; }
    public bool Inventory { get; init; }
    public bool Deliveries { get; init; }
    public bool Purchase { get; init; }
    public bool Cost { get; init; }
    public bool Revalue { get; init; }
    public bool Payments { get; init; }
    public bool Invoices { get; init; }
    public bool Sales { get; init; }
    public bool Settings { get; init; }
    public bool Financial => Purchase && Payments;

    public static async Task<WarehousePermissions> ReadAsync(StaffAccessService access, ClaimsPrincipal actor, CancellationToken ct)
    {
        Task<bool> Has(string key) => access.HasPermissionAsync(actor, key, ct);
        var stock = await Has(PermissionCatalog.Warehouse.View);
        var deliveries = await Has(PermissionCatalog.Suppliers.View);
        var purchase = deliveries && await Has(PermissionCatalog.Prices.Purchase);
        var cost = stock && await Has(PermissionCatalog.Prices.Cost);
        return new()
        {
            Stock = stock, Deliveries = deliveries, Purchase = purchase, Cost = cost,
            Transfer = stock && await Has(PermissionCatalog.Warehouse.Transfer),
            Inventory = stock && await Has(PermissionCatalog.Warehouse.Inventory),
            Revalue = cost && await Has(PermissionCatalog.Warehouse.Revalue),
            Payments = await Has(PermissionCatalog.Payments.View),
            Invoices = purchase && await Has(PermissionCatalog.Suppliers.Invoices),
            Sales = await Has(PermissionCatalog.Sales.View),
            Settings = await Has(PermissionCatalog.Settings.Manage)
        };
    }

    public bool CanList(string tab) => tab switch
    {
        "stock" or "moves" => Stock,
        "deliveries" => Deliveries,
        "debts" or "outgoing" => Financial,
        "reconcile" => Settings,
        _ => false
    };

    public bool CanOpen(int type, DocumentDirection direction) => type switch
    {
        DocumentType.Receipt when direction == DocumentDirection.Incoming => Deliveries,
        DocumentType.Credit when direction == DocumentDirection.Incoming => Purchase,
        DocumentType.Receipt or DocumentType.Credit when direction == DocumentDirection.Outgoing => Sales,
        DocumentType.Transfer or DocumentType.Inventory or DocumentType.Production or DocumentType.Scrap or DocumentType.Opening or DocumentType.OrderIssue => Stock,
        _ => false
    };

    public static string Operation(string? operation) => operation switch
    {
        "production" => PermissionCatalog.Warehouse.Production,
        "transfer" => PermissionCatalog.Warehouse.Transfer,
        "inventory" or "scrap" => PermissionCatalog.Warehouse.Inventory,
        "delivery" => PermissionCatalog.Suppliers.Receive,
        _ => PermissionCatalog.Settings.Manage
    };

    public static async Task<bool> HasOperationsAsync(StaffAccessService access, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (!await access.HasPermissionAsync(actor, PermissionCatalog.Warehouse.View, ct)) return false;
        return await access.HasPermissionAsync(actor, PermissionCatalog.Warehouse.Transfer, ct) ||
            await access.HasPermissionAsync(actor, PermissionCatalog.Warehouse.Inventory, ct) ||
            await access.HasPermissionAsync(actor, PermissionCatalog.Warehouse.Production, ct) ||
            await access.HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct);
    }

    // Both the controller and the transaction use this list. Even a submitted price
    // equal to the current average requires permission to enter prices.
    public static string[] Required(WarehouseInput form)
    {
        var keys = new List<string> { PermissionCatalog.Warehouse.View, Operation(form.Operation) };
        var priced = form.Lines.Any(l => l.UnitPrice.HasValue);
        if (form.Operation == "delivery")
        {
            keys.Add(PermissionCatalog.Suppliers.View);
            keys.Add(PermissionCatalog.Prices.Purchase);
        }
        else if (form.Operation == "production" || priced)
        {
            keys.Add(PermissionCatalog.Prices.Cost);
            if (form.Operation == "transfer") keys.Add(PermissionCatalog.Warehouse.Revalue);
        }
        if (form.Lines.Any(l => l.OrderItemN.HasValue)) keys.Add(PermissionCatalog.Orders.View);
        return keys.ToArray();
    }
}
