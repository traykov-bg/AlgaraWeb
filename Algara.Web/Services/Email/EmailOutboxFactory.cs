using System.Net.Mail;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Algara.Identity.Models;
using Microsoft.AspNetCore.DataProtection;

namespace Algara.Web.Services.Email;

// Deliberately not a record: generated ToString must not include a token-bearing URL.
public sealed class EmailOutboxPayload
{
    public string Text { get; set; } = string.Empty;
    public string? ActionUrl { get; set; }
    public string? ActionLabel { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ExpiryReminderOrderN { get; set; }
    [JsonIgnore]
    public OrderConfirmationAttachment? OrderConfirmation { get; internal set; }
}

public sealed class OrderConfirmationAttachment(int orderNumber, byte[] pdf)
{
    internal const int MaxBytes = 8 * 1024 * 1024;
    public int OrderNumber { get; } = orderNumber;
    public byte[] Pdf { get; } = pdf;

    internal bool IsValid => OrderNumber > 0 && Pdf is { Length: <= MaxBytes } &&
        Pdf.AsSpan().StartsWith("%PDF-"u8);
}

public sealed class EmailOutboxFactory(IDataProtectionProvider protection)
{
    private const int BodyLimit = 32768;
    private const string ConfirmationPrefix = "pdf2:";
    private const int EnvelopeLimit = 12 * 1024 * 1024;
    private readonly IDataProtector protector = protection.CreateProtector("Algara.EmailOutbox.Payload.v1");

    public EmailOutboxMessage Create(string recipient, string subject, string text, string? actionUrl,
        DateTime? expiresAtUtc, Guid? tokenId, string? actionLabel = null, int? expiryReminderOrderN = null,
        OrderConfirmationAttachment? orderConfirmation = null)
    {
        if (!IsMailbox(recipient)) throw new ArgumentException("Invalid recipient.", nameof(recipient));
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 200 || subject.Any(char.IsControl))
            throw new ArgumentException("Invalid subject.", nameof(subject));
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8000)
            throw new ArgumentException("Invalid message body.", nameof(text));
        if (orderConfirmation != null && (!orderConfirmation.IsValid || tokenId != null || expiryReminderOrderN != null))
            throw new ArgumentException("Invalid order confirmation attachment.", nameof(orderConfirmation));
        if (actionUrl != null && !IsActionUrl(actionUrl))
            throw new ArgumentException("Invalid action URL.", nameof(actionUrl));
        if (actionLabel != null && (actionUrl == null || string.IsNullOrWhiteSpace(actionLabel) ||
            actionLabel.Length > 200 || actionLabel.Any(char.IsControl)))
            throw new ArgumentException("Invalid action label.", nameof(actionLabel));
        var now = DateTime.UtcNow;
        if (expiresAtUtc.HasValue && expiresAtUtc.Value <= now)
            throw new ArgumentException("Message already expired.", nameof(expiresAtUtc));
        var message = new EmailOutboxMessage
        {
            Recipient = recipient, Subject = subject, TokenId = tokenId,
            CreatedAtUtc = now, NextAttemptAtUtc = now, ExpiresAtUtc = expiresAtUtc
        };
        // Bind the protected body to the immutable recipient, subject and row ID as well as its purpose.
        var bound = ForMessage(message);
        var body = bound.Protect(JsonSerializer.Serialize(new EmailOutboxPayload
        {
            Text = text, ActionUrl = actionUrl, ActionLabel = actionLabel, ExpiryReminderOrderN = expiryReminderOrderN
        }));
        if (body.Length > BodyLimit)
            throw new ArgumentException("Message body is too large.", nameof(text));
        message.ProtectedPayload = orderConfirmation == null ? body : SealConfirmation(bound, body, orderConfirmation);
        return message;
    }

    public bool TryReadPayload(EmailOutboxMessage message, out EmailOutboxPayload payload)
    {
        payload = new();
        if (message.ProtectedPayload is not { Length: <= EnvelopeLimit } body) return false;
        try
        {
            var bound = ForMessage(message);
            OrderConfirmationAttachment? confirmation = null;
            if (body.StartsWith(ConfirmationPrefix, StringComparison.Ordinal))
            {
                if (message.TokenId != null) return false;
                var sealedBytes = Base64Url.DecodeFromChars(body.AsSpan(ConfirmationPrefix.Length));
                var envelope = bound.CreateProtector("OrderConfirmation.v2").Unprotect(sealedBytes);
                if (envelope.Length < 8) return false;
                var number = BinaryPrimitives.ReadInt32LittleEndian(envelope);
                var bodyLength = BinaryPrimitives.ReadInt32LittleEndian(envelope.AsSpan(4));
                if (bodyLength is <= 0 or > BodyLimit || bodyLength > envelope.Length - 8) return false;
                body = Encoding.ASCII.GetString(envelope, 8, bodyLength);
                confirmation = new(number, envelope[(8 + bodyLength)..]);
                if (!confirmation.IsValid) return false;
            }
            if (body.Length > BodyLimit) return false;
            var decoded = JsonSerializer.Deserialize<EmailOutboxPayload>(bound.Unprotect(body));
            if (decoded == null || string.IsNullOrWhiteSpace(decoded.Text) || decoded.Text.Length > 8000 ||
                (decoded.ActionUrl != null && !IsActionUrl(decoded.ActionUrl)) ||
                (confirmation != null && decoded.ExpiryReminderOrderN != null)) return false;
            decoded.OrderConfirmation = confirmation;
            payload = decoded;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return false; }
    }

    // A single authenticated envelope binds the original body and PDF for every delivery attempt.
    // Keep the PDF binary until the final encoding. An older worker cannot read this as a text-only mail.
    private static string SealConfirmation(IDataProtector bound, string body, OrderConfirmationAttachment attachment)
    {
        var envelope = new byte[8 + body.Length + attachment.Pdf.Length];
        BinaryPrimitives.WriteInt32LittleEndian(envelope, attachment.OrderNumber);
        BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(4), body.Length);
        Encoding.ASCII.GetBytes(body, envelope.AsSpan(8));
        attachment.Pdf.CopyTo(envelope, 8 + body.Length);
        var sealedBytes = bound.CreateProtector("OrderConfirmation.v2").Protect(envelope);
        return string.Create(ConfirmationPrefix.Length + Base64Url.GetEncodedLength(sealedBytes.Length), sealedBytes,
            static (target, bytes) =>
            {
                ConfirmationPrefix.AsSpan().CopyTo(target);
                Base64Url.EncodeToChars(bytes, target[ConfirmationPrefix.Length..]);
            });
    }

    private IDataProtector ForMessage(EmailOutboxMessage message) => protector.CreateProtector(
        message.Id.ToString("N"), message.Recipient, message.Subject, message.TokenId?.ToString("N") ?? "none");

    public static bool IsMailbox(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256 &&
        !value.Any(char.IsControl) && MailAddress.TryCreate(value, out var address) && address.Address == value;

    public static bool IsActionUrl(string value)
    {
        if (value.Length > 4096 || value.Any(char.IsControl) || value.Contains('\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0) return false;
        return SmtpSettingsRules.TryPublicSiteUrl(uri.GetLeftPart(UriPartial.Authority), out _);
    }
}
