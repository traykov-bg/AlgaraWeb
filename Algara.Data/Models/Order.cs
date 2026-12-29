namespace Algara.Data.Models
{
    public enum OrderStatus
    {
        Pending = 0,
        Confirmed = 1,
        Shipped = 2,
        Delivered = 3,
        Cancelled = 4
    }

    public class Order
    {
        public int N { get; set; }
        public decimal? DepositPercent { get; set; }
        public bool DepositRequired { get; set; }
        public bool DepositRecheckRequired { get; set; }
        public bool? DepositExempt { get; set; }
        public int? DeferredPaymentDays { get; set; }
        public DateOnly? DeliveredOn { get; set; }
        public DateOnly? PaymentDueOn { get; set; }
        public ICollection<OrderPayment> Payments { get; set; } = new List<OrderPayment>();

        /// <summary>
        /// FK към Users.N — без навигационно свойство, за да се избегне циклична референция
        /// между Algara.Data и Algara.Identity. FK constraint-ът се добавя ръчно в миграцията.
        /// </summary>
        public int? UserN { get; set; }
        public int? InquiryN { get; set; }
        public int? InquiryOfferN { get; set; }
        public int? SplitFromN { get; set; }
        public int? PartnerN { get; set; }
        public string? PartnerSnapshot { get; set; }
        public string? CreationChannel { get; set; }
        public string? CreatedByStaffId { get; set; }

        public Guid? SubmissionId { get; set; }
        public string? GuestTokenHash { get; set; }
        public string? ContactName { get; set; }
        public string? ContactEmail { get; set; }
        public string? ContactPhone { get; set; }
        public string? DeliverySnapshot { get; set; }
        public string? TimingSnapshot { get; set; }
        public string? WaybillNumber { get; set; }
        public string? Comment { get; set; }
        public string? InvoiceDetails { get; set; }
        public decimal DeliveryAmount { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
        public DateTime? ConfirmedAtUtc { get; set; }
        public DateTime? TermsAcceptedAtUtc { get; set; }
        public byte[] RowVersion { get; set; } = [];

        public OrderStatus Status { get; set; } = OrderStatus.Pending;
        public decimal TotalAmount { get; set; }
        public decimal CreditedAmount { get; set; }
        public decimal DebitedAmount { get; set; }
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public decimal AmountDue => TotalAmount + DebitedAmount - CreditedAmount;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public string? CreateById { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public string? UpdateById { get; set; }
        // The metadata writer copies CLR properties before the item trigger runs.
        [System.Text.Json.Serialization.JsonIgnore]
        public DateTimeOffset? ServerUpdatedAt { get; set; }

        public void RecordUpdate(string actorId, DateTime at)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
            UpdateById = actorId;
            UpdatedAt = at;
        }

        public ICollection<OrderItem> OrderItems { get; set; } = new List<OrderItem>();
    }
}
