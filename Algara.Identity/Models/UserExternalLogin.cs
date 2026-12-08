namespace Algara.Identity.Models;

public sealed class UserExternalLogin
{
    public int UserN { get; set; }
    public ApplicationUser User { get; set; } = null!;
    public string Provider { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public DateTime LinkedAtUtc { get; set; }
}
