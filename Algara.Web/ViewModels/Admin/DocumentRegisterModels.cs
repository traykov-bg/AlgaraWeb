using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed class DocumentRegisterSettings
{
    public OwnCompanyForm OwnCompany { get; set; } = new();
    public NewStoreForm NewStore { get; set; } = new();
    public InitialInvoiceForm InitialInvoice { get; set; } = new();
    public DocumentCompanyRow? Company { get; set; }
    public bool CanCreateStore { get; set; }
    public bool MissingSeries { get; set; }
    public List<DocumentStoreRow> Stores { get; set; } = [];
    public List<InvoiceNumberRow> InvoiceNumbers { get; set; } = [];
    public List<RegisterTypeRow> DocumentTypes { get; set; } = [];
    public List<RegisterTypeRow> InvoiceTypes { get; set; } = [];
}

public sealed class OwnCompanyForm
{
    public int? CompanyN { get; set; }
    public string? Version { get; set; }
}

public sealed class NewStoreForm
{
    public int? CompanyN { get; set; }
    public string? Version { get; set; }
    public string? Name { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    public StoreType StoreType { get; set; } = StoreType.Warehouse;
    public bool IncludeInAvailability { get; set; } = true;
}

public sealed class EditStoreForm
{
    public int? CompanyN { get; set; }
    public string? Version { get; set; }
    public int StoreN { get; set; }
    public StoreType? StoreType { get; set; }
    public bool? IncludeInAvailability { get; set; }
    public StoreType? OriginalStoreType { get; set; }
    public bool? OriginalIncludeInAvailability { get; set; }
}

public sealed class InitialInvoiceForm
{
    public int? CompanyN { get; set; }
    public string? Version { get; set; }
    public int? Series { get; set; }
    public long? LastNumber { get; set; }
}

public sealed record DocumentCompanyRow(int N, string Name, string? Eik, string Code);
public sealed record DocumentStoreRow(int N, string Name, string Code, string? City, string? Address, long? InNumber, long? OutNumber,
    StoreType StoreType, bool IncludeInAvailability);
public sealed record InvoiceNumberRow(int Series, long LastNumber);
public sealed record RegisterTypeRow(int N, string Name, bool IsIncoming, int? Series = null);
