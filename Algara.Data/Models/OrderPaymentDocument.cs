namespace Algara.Data.Models;

public sealed class OrderPaymentDocument
{
    public long OrderPaymentN { get; set; }
    public OrderPayment OrderPayment { get; set; } = null!;
    public string FileName { get; set; } = "";
    public byte[] Contents { get; set; } = [];
    public DateTime UploadedAtUtc { get; set; }
    public string UploadedById { get; set; } = "";
}
