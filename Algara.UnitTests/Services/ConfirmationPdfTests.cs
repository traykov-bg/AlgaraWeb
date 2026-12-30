using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Email;
using Microsoft.AspNetCore.DataProtection;
using PdfSharp.Pdf.IO;
using System.Text.Json;

namespace Algara.UnitTests.Services;

public class ConfirmationPdfTests
{
    private static Order Example() => new()
    {
        N = 1729, ContactName = "Елена Примерова", ContactEmail = "customer@example.test",
        Status = OrderStatus.Confirmed, CreatedAt = DateTime.UnixEpoch, ConfirmedAtUtc = DateTime.UnixEpoch.AddDays(1),
        TermsAcceptedAtUtc = DateTime.UnixEpoch, TotalAmount = 150,
        DeliverySnapshot = JsonSerializer.Serialize(new { Method = 1, TermsPolicyVersion = PolicyVersions.Terms, City = "Пловдив" }),
        OrderItems = [new() { N = 15, ProductName = "Модул „Лъч“", Quantity = 2, UnitPrice = 75 }]
    };
    private static readonly EmailOutboxFactory Outbox = new(new EphemeralDataProtectionProvider());

    [Fact]
    public void ConfirmedOrderSealsDocumentWithTermsAndBlankWithdrawalFieldsBeforeRetry()
    {
        var order = Example();
        var message = OrderStatusEmail.Create(Outbox, order, paid: 75m)!;
        Assert.True(Outbox.TryReadPayload(message, out var initial));
        var attachment = Assert.IsType<OrderConfirmationAttachment>(initial.OrderConfirmation);
        Assert.Equal(order.N, attachment.OrderNumber);
        Assert.Contains("Общите условия", initial.Text);
        using var pdf = PdfReader.Open(new MemoryStream(attachment.Pdf), PdfDocumentOpenMode.Import);
        Assert.Equal(6, pdf.PageCount);
        Assert.Contains("1729", pdf.Info.Title);
        Assert.DoesNotContain("ОБРАЗЕЦ", pdf.Info.Title.ToUpperInvariant());
        Assert.Equal(5, pdf.AcroForm!.Fields.Count);
        order.OrderItems.Clear();
        order.DeliverySnapshot = null;
        order.TotalAmount = 0;
        Assert.True(Outbox.TryReadPayload(message, out var retry));
        Assert.Equal(attachment.Pdf, retry.OrderConfirmation!.Pdf);
    }

    [Fact]
    public void UnknownRevisionStillProducesConfirmationWithoutClaimingPresentTerms()
    {
        var order = Example();
        order.DeliverySnapshot = """{"TermsPolicyVersion":"1.0"}""";
        var message = OrderStatusEmail.Create(Outbox, order, paid: 0)!;
        Assert.True(Outbox.TryReadPayload(message, out var payload));
        Assert.DoesNotContain("Общите условия", payload.Text);
        using var pdf = PdfReader.Open(new MemoryStream(payload.OrderConfirmation!.Pdf), PdfDocumentOpenMode.Import);
        Assert.Equal(2, pdf.PageCount);
        Assert.Equal(5, pdf.AcroForm!.Fields.Count);
    }

    [Fact]
    public void ManyLongNamesFlowOntoMorePagesWithOneForm()
    {
        var order = Example();
        order.OrderItems = Enumerable.Range(1, 25).Select(n => new OrderItem
        {
            N = n, ProductName = new string('я', 190), VariantName = "Модул " + n, UnitPrice = 6, Quantity = 1
        }).ToList();
        var message = OrderStatusEmail.Create(Outbox, order, paid: 150)!;
        Assert.True(Outbox.TryReadPayload(message, out var payload));
        using var pdf = PdfReader.Open(new MemoryStream(payload.OrderConfirmation!.Pdf), PdfDocumentOpenMode.Import);
        Assert.True(pdf.PageCount > 6);
        Assert.Equal(5, pdf.AcroForm!.Fields.Count);
    }

    [Theory]
    [InlineData(OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Shipped)]
    public void OtherStatusMailDoesNotIncludeTheConfirmation(OrderStatus status)
    {
        var order = Example();
        order.Status = status;
        var message = OrderStatusEmail.Create(Outbox, order)!;
        Assert.True(Outbox.TryReadPayload(message, out var payload));
        Assert.Null(payload.OrderConfirmation);
        Assert.DoesNotContain("PDF", payload.Text);
    }
}
