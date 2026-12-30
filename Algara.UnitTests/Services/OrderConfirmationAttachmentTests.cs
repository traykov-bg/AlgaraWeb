using Algara.Identity.Models;
using Algara.Web.Services.Email;
using Microsoft.AspNetCore.DataProtection;
using MimeKit;

namespace Algara.UnitTests.Services;

public sealed class OrderConfirmationAttachmentTests
{
    private const string Recipient = "recipient@example.test";
    private const string Subject = "Алгара — № 1842";
    private const string Body = "Поръчката Ви е потвърдена.";
    private static readonly SmtpConfiguration Settings = new() { FromEmail = "sender@example.test", FromName = "Алгара" };

    private static byte[] Pdf(int length = 64000)
    {
        var pdf = new byte[length];
        "%PDF-1.7\nSynthetic private content\n"u8.CopyTo(pdf);
        "%%EOF\n"u8.CopyTo(pdf.AsSpan(length - 6));
        return pdf;
    }

    [Fact]
    public void QueuedPdf_SurvivesRetriesAndMimeSerializationWithoutRegeneration()
    {
        var provider = new EphemeralDataProtectionProvider();
        var pdf = Pdf();
        var row = new EmailOutboxFactory(provider).Create(Recipient, Subject, Body, null, null, null,
            orderConfirmation: new(1842, pdf));
        Assert.True(row.ProtectedPayload!.Length > 32768);
        Assert.DoesNotContain("Synthetic private content", row.ProtectedPayload);
        Assert.DoesNotContain(Body, row.ProtectedPayload);
        Array.Clear(pdf);

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            row.Attempts = attempt;
            Assert.True(new EmailOutboxFactory(provider).TryReadPayload(row, out var payload));
            var confirmation = Assert.IsType<OrderConfirmationAttachment>(payload.OrderConfirmation);
            Assert.Equal(1842, confirmation.OrderNumber);
            Assert.Equal(Pdf(), confirmation.Pdf);
            using var mail = AccountSmtpEmailSender.BuildMessage(Settings, row, payload);
            using var wire = new MemoryStream();
            mail.WriteTo(wire);
            wire.Position = 0;
            using var parsed = MimeMessage.Load(wire);
            Assert.Equal(mail.MessageId, parsed.MessageId);
            Assert.Equal(Recipient, Assert.Single(parsed.To.Mailboxes).Address);
            Assert.Contains(Body, parsed.TextBody);
            Assert.Contains(Body, System.Net.WebUtility.HtmlDecode(parsed.HtmlBody));
            var part = Assert.IsType<MimePart>(Assert.Single(parsed.Attachments));
            Assert.Equal("application/pdf", part.ContentType.MimeType);
            Assert.Equal("Algara-porachka-1842.pdf", part.FileName);
            using var saved = new MemoryStream();
            part.Content!.DecodeTo(saved);
            Assert.Equal(Pdf(), saved.ToArray());
            Array.Clear(confirmation.Pdf);
        }
    }

    [Fact]
    public void MissingOrUnrelatedEnvelope_CannotBecomeAnUnattachedEmail()
    {
        var factory = new EmailOutboxFactory(new EphemeralDataProtectionProvider());
        var row = factory.Create(Recipient, Subject, Body, null, null, null, orderConfirmation: new(1842, Pdf(100)));
        var original = row.ProtectedPayload!;
        var other = factory.Create(Recipient, Subject, Body, null, null, null);
        other.ProtectedPayload = original;
        Assert.False(factory.TryReadPayload(other, out _));
        row.Recipient = "other@example.test";
        Assert.False(factory.TryReadPayload(row, out _));
        row.Recipient = Recipient;
        row.Subject += " changed";
        Assert.False(factory.TryReadPayload(row, out _));
        row.Subject = Subject;
        foreach (var invalid in new[] { original[5..], original[..^12], "pdf2:?", "pdf2:", null })
        {
            row.ProtectedPayload = invalid;
            Assert.False(factory.TryReadPayload(row, out var payload));
            Assert.Null(payload.OrderConfirmation);
            Assert.Empty(payload.Text);
        }
    }

    [Fact]
    public void InvalidAttachmentsOrUnrelatedMailKinds_AreRejected()
    {
        var factory = new EmailOutboxFactory(new EphemeralDataProtectionProvider());
        void Reject(OrderConfirmationAttachment attachment, Guid? token = null, int? reminder = null) =>
            Assert.Throws<ArgumentException>(() =>
                factory.Create(Recipient, Subject, Body, null, null, token,
                    expiryReminderOrderN: reminder, orderConfirmation: attachment));

        Reject(new(1842, []));
        Reject(new(1842, "wrong file"u8.ToArray()));
        Reject(new(0, Pdf()));
        Reject(new(1842, Pdf(OrderConfirmationAttachment.MaxBytes + 1)));
        Reject(new(1842, Pdf()), token: Guid.NewGuid());
        Reject(new(1842, Pdf()), reminder: 1842);
    }

    [Fact]
    public void OriginalProtectionFormatAndBodyLimitRemainInForce()
    {
        var provider = new EphemeralDataProtectionProvider();
        var factory = new EmailOutboxFactory(provider);
        var row = factory.Create(Recipient, Subject, Body, null, null, null);
        var legacy = provider.CreateProtector("Algara.EmailOutbox.Payload.v1")
            .CreateProtector(row.Id.ToString("N"), Recipient, Subject, "none");
        Assert.Equal(Body, System.Text.Json.JsonSerializer.Deserialize<EmailOutboxPayload>(
            legacy.Unprotect(row.ProtectedPayload!))!.Text);
        row.ProtectedPayload = legacy.Protect("""{"Text":"Existing queued email"}""");
        Assert.True(factory.TryReadPayload(row, out var payload));
        Assert.Equal("Existing queued email", payload.Text);
        Assert.Null(payload.OrderConfirmation);
        using var mail = AccountSmtpEmailSender.BuildMessage(Settings, row, payload);
        Assert.Empty(mail.Attachments);
        var large = new string('я', 7000);
        Assert.Throws<ArgumentException>(() => factory.Create(Recipient, Subject, large, null, null, null));
        Assert.Throws<ArgumentException>(() => factory.Create(Recipient, Subject, large, null, null, null,
            orderConfirmation: new(1842, Pdf())));
    }
}
