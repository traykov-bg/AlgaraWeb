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
    public const int Sale = 1;
    public const int Credit = 2;
    public const int Delivery = 3;
    public const int TransferOut = 5;
    public const int TransferIn = 6;

    public int N { get; set; }
    public string Name { get; set; } = string.Empty;
    public DocumentDirection Direction { get; set; }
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
    public DocumentDirection Direction { get; set; }
    public int InvoiceNumberN { get; set; }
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

    public int CompanyN { get; set; }
    public int N { get; set; }
    public long LastNumber { get; set; }
}
