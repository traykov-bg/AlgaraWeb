using Algara.Web.Services.Email;
using Microsoft.AspNetCore.DataProtection;

namespace Algara.UnitTests.Services;

public sealed class StoreContactTests
{
    private readonly EmailOutboxFactory outbox = new(new EphemeralDataProtectionProvider());
    private readonly StoreContactOptions contact = new() { Email = "public@example.test", Recipient = "store@example.test" };

    [Theory]
    [InlineData(null, null)]
    [InlineData(" ", null)]
    [InlineData("+359 (32) 123-456", "+35932123456")]
    [InlineData("0894 00 00 00", "0894000000")]
    [InlineData("089 542 7262", "0895427262")]
    [InlineData("032 / 123-456", null)]
    [InlineData("1234567;ext=8", null)]
    [InlineData("0123456789", "0123456789")]
    public void ContactOnlyOffersConfiguredDialableNumbers(string? phone, string? expected)
        => Assert.Equal(expected, new StoreContactOptions { Phone = phone }.DialNumber);

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("a@example.test,b@example.test")]
    [InlineData("a@example.test\r\nBcc: b@example.test")]
    public void PublicAddressAloneDoesNotEnableServerMail(string? recipient)
    {
        contact.Recipient = recipient;
        Assert.False(contact.CanSubmit);
        Assert.Equal("public@example.test", contact.PublicEmail);
        Assert.Null(Draft().CreateEmail(contact, outbox));
    }

    [Theory]
    [InlineData("product", "Въпрос за продукт")]
    [InlineData("order", "Моята поръчка")]
    [InlineData("delivery", "Доставка")]
    [InlineData("other", "Друг въпрос")]
    public void VisitorInputStaysInTheProtectedBody(string topic, string subject)
    {
        var message = Draft();
        message.Topic = topic;
        var queued = message.CreateEmail(contact, outbox);
        Assert.NotNull(queued);
        Assert.Equal(contact.Recipient, queued.Recipient);
        Assert.Equal("Алгара · Контакти · " + subject, queued.Subject);
        Assert.Null(queued.TokenId);
        Assert.DoesNotContain("visitor@example.test", queued.ProtectedPayload);
        Assert.True(outbox.TryReadPayload(queued, out var payload));
        Assert.Contains("visitor@example.test", payload.Text);
        Assert.EndsWith(message.Message!.Trim(), payload.Text);
        Assert.Null(payload.ActionUrl);
    }

    [Theory]
    [InlineData("arbitrary", "test@example.test", "Hi")]
    [InlineData("other", "test@example.test\nBcc: x@example.test", "Hi")]
    [InlineData("other", "invalid", "Hi")]
    [InlineData("other", "test@example.test", "\n \t")]
    [InlineData("other", "test@example.test", "bad\0input")]
    [InlineData(null, null, null)]
    public void RejectsUnknownTopicBadEmailAndBlankMessages(string? topic, string? email, string? text)
    {
        var message = new StoreContactMessage { Topic = topic, ReplyEmail = email, Message = text };
        Assert.Null(message.CreateEmail(contact, outbox));
    }

    [Fact]
    public void ReplyAndMessageLengthLimitsApplyOnTheServer()
    {
        var message = Draft();
        message.Message = new string('Я', 1200);
        Assert.NotNull(message.CreateEmail(contact, outbox));
        message.Message += "!";
        Assert.Null(message.CreateEmail(contact, outbox));
        message.Message = "Hello";
        message.ReplyEmail = new string('x', 160) + "@example.test";
        Assert.Null(message.CreateEmail(contact, outbox));
    }

    private static StoreContactMessage Draft() => new()
    {
        Topic = "product", ReplyEmail = "visitor@example.test", Message = "  Въпрос <Лина> & маса\nВтори ред  "
    };
}
