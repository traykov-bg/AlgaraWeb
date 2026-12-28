namespace Algara.Data.Models;

public sealed class OwnCompanyRegister
{
    public const int SingletonN = 1;

    public int N { get; set; } = SingletonN;
    public int? CompanyN { get; set; }
    public Partner? Company { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

public enum StoreType { Warehouse = 1, Shop = 2, Production = 3 }

public sealed class Store
{
    // The partner site owns the name, address and company relationship.
    public int N { get; set; }
    public StoreType StoreType { get; set; } = StoreType.Warehouse;
    public bool IncludeInAvailability { get; set; } = true;
    public Partner Partner { get; set; } = null!;
}

// Direction of the document, independent of the effect on stock.
public enum DocumentDirection { Incoming = 1, Outgoing = 2 }

public sealed class DocumentType
{
    public const int Receipt = 1;
    public const int Credit = 2;
    public const int Transfer = 5;
    public const int Production = 7;
    public const int Scrap = 8;
    public const int Inventory = 9;
    public const int Opening = 11;
    // Internal issues never consume a customer document number.
    public const int OrderIssue = 12;

    public int N { get; set; }
    public string Name { get; set; } = string.Empty;

    // New stocktakes use the outgoing counter even if all differences are positive.
    public static bool SupportsDirection(int typeN, DocumentDirection direction) => direction switch
    {
        DocumentDirection.Incoming => typeN is Receipt or Credit or Transfer or Production or Opening,
        DocumentDirection.Outgoing => typeN is Receipt or Credit or Transfer or Scrap or Inventory,
        _ => false
    };

    public static string DisplayName(int typeN, DocumentDirection direction, string name) => (typeN, direction) switch
    {
        (Receipt, DocumentDirection.Incoming) => "Доставка",
        (Credit, DocumentDirection.Incoming) => "Връщане към доставчик",
        (Transfer, DocumentDirection.Outgoing) => "Прехвърляне от склад",
        (Transfer, DocumentDirection.Incoming) => "Прехвърляне в склад",
        _ => name
    };
}

public sealed class DocumentNumber
{
    public int StoreN { get; set; }
    public long InNumber { get; set; }
    public long OutNumber { get; set; }
}

public sealed class InvoiceType
{
    public const int Sale = 1;
    public const int Credit = 2;
    public const int Debit = 3;
    public const int Advance = 4;
    public const int Proforma = 5;
    public const int SalesReport = 6;

    public int N { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class InvoiceNumber
{
    // N is the shared series code. A counter belongs to one company.
    public const int Issued = 1;
    public const int Proforma = 2;
    public const int SalesReport = 3;
    public const int Received = 4;
    public const long MaxIssuedNumber = 9_999_999_999L;
    public static IReadOnlyList<int> Series { get; } = [Issued, Proforma, SalesReport, Received];

    public static int? SeriesFor(int typeN, DocumentDirection direction) => (typeN, direction) switch
    {
        (InvoiceType.Sale or InvoiceType.Credit or InvoiceType.Debit, DocumentDirection.Incoming) => Received,
        (InvoiceType.Sale or InvoiceType.Credit or InvoiceType.Debit or InvoiceType.Advance, DocumentDirection.Outgoing) => Issued,
        (InvoiceType.Proforma, DocumentDirection.Outgoing) => Proforma,
        (InvoiceType.SalesReport, DocumentDirection.Outgoing) => SalesReport,
        _ => null
    };

    public int CompanyN { get; set; }
    public int N { get; set; }
    public long LastNumber { get; set; }
}
