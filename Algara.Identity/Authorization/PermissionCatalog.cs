namespace Algara.Identity.Authorization;

public sealed record PermissionDefinition(string Key, string Module, string Name, bool AdminOnly = false)
{
    // The creation form has no role key yet. It uses the same limits as an ordinary staff role.
    public bool CanBeGrantedTo(string roleName) => roleName == StaffRoles.Admin ||
        (!AdminOnly && (Key != PermissionCatalog.Users.ResetPassword || roleName == StaffRoles.Moderator));
}

public static class PermissionCatalog
{
    public static class Dashboard { public const string View = "Dashboard.View"; }
    public static class Products
    {
        public const string View = "Products.View", Create = "Products.Create", Edit = "Products.Edit",
            ChangePrice = "Products.ChangePrice", ChangeStock = "Products.ChangeStock", Deactivate = "Products.Deactivate",
            Export = "Products.Export", Import = "Products.Import";
    }
    public static class Options { public const string View = "Options.View", Create = "Options.Create", Edit = "Options.Edit", Deactivate = "Options.Deactivate"; }
    public static class Categories { public const string View = "Categories.View", Create = "Categories.Create", Edit = "Categories.Edit", Deactivate = "Categories.Deactivate", Delete = "Categories.Delete"; }
    public static class Content { public const string View = "Content.View", Create = "Content.Create", Edit = "Content.Edit", Deactivate = "Content.Deactivate"; }
    public static class Promotions { public const string View = "Promotions.View", Create = "Promotions.Create", Edit = "Promotions.Edit", Deactivate = "Promotions.Deactivate", Delete = "Promotions.Delete"; }
    public static class Orders { public const string View = "Orders.View", ChangeStatus = "Orders.ChangeStatus", Split = "Orders.Split", Create = "Orders.Create", Edit = "Orders.Edit"; }
    public static class Payments { public const string View = "Payments.View", Record = "Payments.Record", Correct = "Payments.Correct", Override = "Payments.Override"; }
    public static class Scheduling { public const string View = "Scheduling.View", Manage = "Scheduling.Manage", Override = "Scheduling.Override"; }
    public static class Inquiries { public const string View = "Inquiries.View", Create = "Inquiries.Create", Manage = "Inquiries.Manage"; }
    public static class Companies { public const string View = "Companies.View", Create = "Companies.Create", Edit = "Companies.Edit", Deactivate = "Companies.Deactivate"; }
    public static class Partners { public const string View = "Partners.View", Create = "Partners.Create", Edit = "Partners.Edit", Deactivate = "Partners.Deactivate", Move = "Partners.Move"; }
    public static class PartnerGroups { public const string View = "PartnerGroups.View", Create = "PartnerGroups.Create", Edit = "PartnerGroups.Edit", Move = "PartnerGroups.Move"; }
    public static class Users
    {
        public const string View = "Users.View", ViewDossier = "Users.ViewDossier", AddNotes = "Users.AddNotes",
            ManagePartnerLinks = "Users.ManagePartnerLinks", ViewDossierHistory = "Users.ViewDossierHistory",
            SendAccountEmails = "Users.SendAccountEmails", ManageInvitations = "Users.ManageInvitations",
            EditProfile = "Users.EditProfile", ManageAddresses = "Users.ManageAddresses", Unlock = "Users.Unlock",
            SuspendAccess = "Users.SuspendAccess", ViewSessions = "Users.ViewSessions", RevokeSessions = "Users.RevokeSessions",
            PreviewCustomer = "Users.PreviewCustomer", AssistCustomer = "Users.AssistCustomer", ResetPassword = "Users.ResetPassword";
    }
    public static class Sales
    {
        public const string View = "Sales.View";
        public const string Print = "Sales.Print";
        public const string Handover = "Sales.Handover";
        public const string Issue = "Sales.Issue";
        public const string Correct = "Sales.Correct";
        public const string Cancel = "Sales.Cancel";
        public const string Report = "Sales.Report";
    }
    public static class Warehouse
    {
        public const string View = "Warehouse.View";
        public const string Transfer = "Warehouse.Transfer";
        public const string Inventory = "Warehouse.Inventory";
        public const string Production = "Warehouse.Production";
        public const string Revalue = "Warehouse.Revalue";
    }
    public static class Prices
    {
        public const string Purchase = "Prices.Purchase";
        public const string Cost = "Prices.Cost";
    }
    public static class Suppliers
    {
        public const string View = "Suppliers.View";
        public const string Receive = "Suppliers.Receive";
        public const string Invoices = "Suppliers.Invoices";
        public const string Correct = "Suppliers.Correct";
        public const string Return = "Suppliers.Return";
        public const string Settle = "Suppliers.Settle";
    }
    public static class Access { public const string AssignRoles = "Access.AssignRoles", ManagePermissions = "Access.ManagePermissions", ViewHistory = "Access.ViewHistory"; }
    public static class Settings { public const string Manage = "Settings.Manage"; }

    public static IReadOnlyList<PermissionDefinition> All { get; } = Array.AsReadOnly(new[]
    {
        new PermissionDefinition(Dashboard.View,"Табло","Преглед"),
        new(Products.View,"Продукти","Преглед"), new(Products.Create,"Продукти","Създаване"), new(Products.Edit,"Продукти","Редакция"),
        new(Products.ChangePrice,"Продукти","Промяна на цени"), new(Products.ChangeStock,"Продукти","Промяна на наличности"), new(Products.Deactivate,"Продукти","Активиране и деактивиране"),
        new(Products.Export,"Продукти","Експорт на каталог"), new(Products.Import,"Продукти","Импорт на каталог и наличности"),
        new(Options.View,"Дамаски и цветове","Преглед"), new(Options.Create,"Дамаски и цветове","Създаване"), new(Options.Edit,"Дамаски и цветове","Редакция"), new(Options.Deactivate,"Дамаски и цветове","Активиране и деактивиране"),
        new(Categories.View,"Категории","Преглед"), new(Categories.Create,"Категории","Създаване"), new(Categories.Edit,"Категории","Редакция"), new(Categories.Deactivate,"Категории","Активиране и деактивиране"), new(Categories.Delete,"Категории","Изтриване"),
        new(Content.View,"Съдържание","Преглед"), new(Content.Create,"Съдържание","Създаване"), new(Content.Edit,"Съдържание","Редакция"), new(Content.Deactivate,"Съдържание","Активиране и деактивиране"),
        new(Promotions.View,"Промоции","Преглед"), new(Promotions.Create,"Промоции","Създаване"), new(Promotions.Edit,"Промоции","Редакция"), new(Promotions.Deactivate,"Промоции","Активиране и деактивиране"), new(Promotions.Delete,"Промоции","Изтриване"),
        new(Orders.View,"Поръчки","Преглед"), new(Orders.ChangeStatus,"Поръчки","Промяна на статус"), new(Orders.Split,"Поръчки","Разделяне на поръчки"), new(Orders.Create,"Поръчки","Служебно създаване"), new(Orders.Edit,"Поръчки","Редакция преди изпращане"),
        new(Payments.View,"Плащания","Преглед"), new(Payments.Record,"Плащания","Отчитане"), new(Payments.Correct,"Плащания","Корекции и възстановявания"), new(Payments.Override,"Плащания","Изключения от капаро и пълно плащане"),
        new(Scheduling.View,"График","Преглед на посещения и екипи"), new(Scheduling.Manage,"График","Организиране на графика и екипите"), new(Scheduling.Override,"График","Разрешаване на застъпващи се посещения"),
        new(Inquiries.View,"Запитвания","Преглед"), new(Inquiries.Create,"Запитвания","Служебно създаване"), new(Inquiries.Manage,"Запитвания","Обработка и оферти"),
        new(Companies.View,"Фирми","Преглед"), new(Companies.Create,"Фирми","Създаване"), new(Companies.Edit,"Фирми","Редакция"), new(Companies.Deactivate,"Фирми","Активиране и деактивиране"),
        new(Partners.View,"Контрагенти","Преглед"), new(Partners.Create,"Контрагенти","Създаване"), new(Partners.Edit,"Контрагенти","Редакция"), new(Partners.Deactivate,"Контрагенти","Активиране и деактивиране"), new(Partners.Move,"Контрагенти","Преместване"),
        new(PartnerGroups.View,"Групи контрагенти","Преглед"), new(PartnerGroups.Create,"Групи контрагенти","Създаване"), new(PartnerGroups.Edit,"Групи контрагенти","Редакция"), new(PartnerGroups.Move,"Групи контрагенти","Преместване"),
        new(Users.View,"Потребители","Преглед"), new(Users.ViewDossier,"Потребители","Преглед на клиентско досие"),
        new(Users.AddNotes,"Потребители","Добавяне на вътрешни бележки"), new(Users.ManagePartnerLinks,"Потребители","Свързване и откачане на контрагент"),
        new(Users.ViewDossierHistory,"Потребители","Преглед на историята на досието"),
        new(Users.SendAccountEmails,"Потребители","Изпращане на имейли за достъп"),
        new(Users.ManageInvitations,"Потребители","Покани за клиентски акаунт"),
        new(Users.EditProfile,"Потребители","Редакция на имена и телефон"),
        new(Users.ManageAddresses,"Потребители","Управление на адреси"),
        new(Users.Unlock,"Потребители","Отключване след неуспешни входове"),
        new(Users.SuspendAccess,"Потребители","Временно спиране и възстановяване на достъпа"),
        new(Users.ViewSessions,"Потребители","Преглед на сесии"),
        new(Users.RevokeSessions,"Потребители","Прекратяване на сесии"),
        new(Users.PreviewCustomer,"Потребители","Преглед като клиента"),
        new(Users.AssistCustomer,"Потребители","Ограничено съдействие на клиента"),
        new(Users.ResetPassword,"Потребители","Задаване на нова парола без имейл"),
        new(Access.AssignRoles,"Достъп","Даване и отнемане на роли",true),
        new(Access.ManagePermissions,"Достъп","Матрица на правата",true), new(Access.ViewHistory,"Достъп","Преглед на историята"),
        new(Sales.View, "Продажби и фактури", "Преглед на продажбите"),
        new(Sales.Print, "Продажби и фактури", "Печат и PDF на продажби"),
        new(Sales.Handover, "Продажби и фактури", "Предаване и разписка"),
        new(Sales.Issue, "Продажби и фактури", "Издаване на фактури и проформи"),
        new(Sales.Correct, "Продажби и фактури", "Корекции и известия"),
        new(Sales.Cancel, "Продажби и фактури", "Анулиране на документ"),
        new(Sales.Report, "Продажби и фактури", "Приключване на месечен отчет"),
        new(Warehouse.View, "Склад", "Наличности и движения"),
        new(Warehouse.Transfer, "Склад", "Прехвърляне по текуща стойност"),
        new(Warehouse.Inventory, "Склад", "Инвентаризация и брак"),
        new(Warehouse.Production, "Склад", "Приемане от производство"),
        new(Warehouse.Revalue, "Склад", "Промяна на трансферна цена"),
        new(Prices.Purchase, "Цени и себестойност", "Покупни цени"),
        new(Prices.Cost, "Цени и себестойност", "Складова себестойност"),
        new(Suppliers.View, "Доставчици", "Преглед на доставки и количества"),
        new(Suppliers.Receive, "Доставчици", "Въвеждане на доставка"),
        new(Suppliers.Invoices, "Доставчици", "Входящи фактури и оригинали"),
        new(Suppliers.Correct, "Доставчици", "Входящи известия и корекции"),
        new(Suppliers.Return, "Доставчици", "Връщане на стока"),
        new(Suppliers.Settle, "Доставчици", "Възстановяване и прихващане"),
        new(Settings.Manage,"Настройки","Критични настройки",true)
    });

    public static PermissionDefinition? Find(string key) => All.FirstOrDefault(p => p.Key == key);

    /// <summary>Direct prerequisites shared by the permission editor and server validation.</summary>
    public static IEnumerable<string> RequiredGrants(string key)
    {
        var view = key.Split('.')[0] + ".View";
        if (key != view && Find(view) != null) yield return view;
        if (key == Products.Create) yield return Products.ChangePrice;
        if (key == Sales.Handover) yield return Orders.View;
        if (key is Warehouse.Production or Warehouse.Revalue) yield return Prices.Cost;
        if (key == Warehouse.Revalue) yield return Warehouse.Transfer;
        if (key == Prices.Purchase) yield return Suppliers.View;
        if (key is Prices.Cost or Suppliers.Receive or Suppliers.Return) yield return Warehouse.View;
        if (key is Suppliers.Receive or Suppliers.Invoices or Suppliers.Return or Suppliers.Settle) yield return Prices.Purchase;
        if (key == Suppliers.Correct) yield return Suppliers.Invoices;
        if (key == Suppliers.Settle) yield return Payments.Correct;
        if (key is Scheduling.View or Payments.View) yield return Orders.View;
        if (key == Scheduling.Override) yield return Scheduling.Manage;
        if (key is PartnerGroups.View or Users.ManagePartnerLinks) yield return Partners.View;
        if (RequiresCustomerDossier(key)) yield return Users.ViewDossier;
        if (key == Users.ManageInvitations) yield return Users.ManagePartnerLinks;
        if (key == Users.RevokeSessions) yield return Users.ViewSessions;
    }

    public static bool RequiresCustomerDossier(string key) => key is
        Users.AddNotes or Users.ManagePartnerLinks or Users.ViewDossierHistory or Users.SendAccountEmails or
        Users.ManageInvitations or Users.EditProfile or Users.ManageAddresses or Users.Unlock or
        Users.SuspendAccess or Users.ViewSessions or Users.RevokeSessions or Users.PreviewCustomer or Users.AssistCustomer or Users.ResetPassword;

    public static bool IsDocumentPermission(string key) =>
        key.StartsWith("Sales.", StringComparison.Ordinal) || key.StartsWith("Warehouse.", StringComparison.Ordinal) ||
        key.StartsWith("Prices.", StringComparison.Ordinal) || key.StartsWith("Suppliers.", StringComparison.Ordinal);

    // Document and dossier rights require an explicit grant, including for future staff-role defaults.
    public static IReadOnlyList<string> DefaultGrants(string role) => All
        .Where(p => role == StaffRoles.Admin || !IsDocumentPermission(p.Key))
        .Where(p => role == StaffRoles.Admin || p.Key is not
            (Users.ViewDossier or Users.AddNotes or Users.ManagePartnerLinks or Users.ViewDossierHistory or Users.SendAccountEmails or Users.ManageInvitations or
             Users.EditProfile or Users.ManageAddresses or Users.Unlock or Users.SuspendAccess or Users.ViewSessions or Users.RevokeSessions or
             Users.PreviewCustomer or Users.AssistCustomer or Users.ResetPassword or Orders.Split or Orders.Create or Orders.Edit or Inquiries.View or Inquiries.Create or Inquiries.Manage or Payments.View or Payments.Record or Payments.Correct or Payments.Override or
             Scheduling.View or Scheduling.Manage or Scheduling.Override or Products.Export or Products.Import))
        .Where(p => role switch
    {
        StaffRoles.Admin => true,
        StaffRoles.Moderator => !p.AdminOnly,
        StaffRoles.CatalogEditor => new[] { "Dashboard", "Products", "Options", "Categories", "Content", "Promotions" }.Contains(p.Key.Split('.')[0]),
        StaffRoles.OrderManager => new[] { "Dashboard", "Orders", "Companies", "Partners", "PartnerGroups", "Users" }.Contains(p.Key.Split('.')[0]),
        _ => false
    }).Select(p => p.Key).ToArray();
}
