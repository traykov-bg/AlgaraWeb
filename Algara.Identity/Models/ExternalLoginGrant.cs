namespace Algara.Identity.Models;

public sealed class ExternalLoginGrant
{
    public Guid Id { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}
