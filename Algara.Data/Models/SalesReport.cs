namespace Algara.Data.Models;

// The snapshot includes reviewed exclusions as well as the printable rows.
// Only selected sources are linked below and reserved against reuse.
public sealed class SalesReport
{
    public int InvoiceN { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public int CompanyN { get; set; }
    public DateOnly Period { get; set; }
    // Both report types share a number series. Only a monthly report closes a period.
    public bool IsSingle { get; set; }
    public string Snapshot { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public List<SalesReportSource> Sources { get; set; } = [];
}

public sealed class SalesReportSource
{
    public long N { get; set; }
    public int InvoiceN { get; set; }
    public SalesReport Report { get; set; } = null!;
    public int? DocumentN { get; set; }
    public long? PaymentN { get; set; }
    public OrderPayment? Payment { get; set; }
    public int OrderN { get; set; }
    public string Kind { get; set; } = "";
    public decimal NetAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
}
