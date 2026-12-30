using System.ComponentModel.DataAnnotations.Schema;

namespace Algara.Identity.Models;

// Evidence of a declaration received, independent of order status and the delivery queue.
// A customer's reference is not proof of ownership and must not grant access to an order.
public sealed class ContractWithdrawal
{
    public Guid Id { get; set; }
    [NotMapped] public string Reference => $"WD-{Id:N}";
    public DateTime SubmittedAtUtc { get; set; }
    public string Name { get; set; } = "";
    public string Contract { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Items { get; set; }
    public bool English { get; set; }
    public string ReceiptText { get; set; } = "";

    public Guid EmailMessageId { get; set; }
    public EmailOutboxMessage EmailMessage { get; set; } = null!;
    public int? ReviewedByUserN { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
