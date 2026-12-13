using Algara.Identity.Data;
using Algara.Identity.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Algara.Web.Services.Email;

public sealed class StoreContactMessage
{
    public string? Topic { get; set; }
    public string? ReplyEmail { get; set; }
    public string? Message { get; set; }

    public EmailOutboxMessage? CreateEmail(StoreContactOptions contact, EmailOutboxFactory outbox)
    {
        var subject = Topic switch
        {
            "product" => "Въпрос за продукт",
            "order" => "Моята поръчка",
            "delivery" => "Доставка",
            "other" => "Друг въпрос",
            _ => null
        };
        var email = ReplyEmail?.Trim();
        if (!contact.CanSubmit || subject == null || !EmailOutboxFactory.IsMailbox(email) || email!.Length > 160 ||
            string.IsNullOrWhiteSpace(Message) || Message.Length > 1200 || Message.Contains('\0')) return null;

        // Visitor input belongs only in the protected, plain-text payload.
        return outbox.Create(contact.Recipient!, $"Алгара · Контакти · {subject}",
            $"Имейл за отговор (от посетителя) — {email}\n\n{Message.Trim()}", null, DateTime.UtcNow.AddDays(1), null);
    }
}

public sealed class StoreContactService(IdentityDbContext db, ISmtpSecretProtector secrets, EmailOutboxFactory outbox,
    IOptions<StoreContactOptions> settings, IConfiguration configuration)
{
    public async Task<bool> QueueAsync(StoreContactMessage form, CancellationToken ct)
    {
        var email = form.CreateEmail(settings.Value, outbox);
        if (email == null || !configuration.GetValue("Email:WorkerEnabled", true)) return false;
        var smtp = await db.SmtpConfigurations.AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, ct);
        if (!EmailDeliveryReadiness.TryGetPassword(smtp, secrets, out _)) return false;

        db.EmailOutboxMessages.Add(email);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
