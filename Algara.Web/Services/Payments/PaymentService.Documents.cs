using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Payments;

public sealed partial class PaymentService
{
    public static string? DocumentPermission(PaymentEntryKind kind) => kind switch
    {
        PaymentEntryKind.Receipt => PermissionCatalog.Payments.Record,
        PaymentEntryKind.Correction or PaymentEntryKind.Refund => PermissionCatalog.Payments.Correct,
        _ => null
    };

    public Task<string?> AttachDocumentAsync(int orderN, long paymentN, PaymentEntryKind kind,
        PreparedPrivateDocument document, ClaimsPrincipal actor, CancellationToken ct)
    {
        var permission = DocumentPermission(kind);
        if (permission == null) return Task.FromResult<string?>("Изберете запис за плащане. / Select a payment entry.");

        return WriteAsync(actor, permission, async () =>
        {
            if (!await CanViewPaymentsAsync(actor, ct))
                return "Нямате право за преглед. / Permission denied.";

            var entry = await db.OrderPayments.Where(p => p.N == paymentN && p.OrderN == orderN && p.Kind == kind)
                .Select(p => new { Payment = p, p.Order.Status }).SingleOrDefaultAsync(ct);
            if (entry == null) return "Плащането не е намерено. / Payment not found.";
            if (await db.OrderPaymentDocuments.AnyAsync(d => d.OrderPaymentN == paymentN, ct))
                return "Към това плащане вече има документ. / This payment already has a document.";

            var now = clock.GetUtcNow().UtcDateTime;
            var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
            db.OrderPaymentDocuments.Add(CreateDocument(entry.Payment, document, actorId, now));
            db.Set<OrderEvent>().Add(new OrderEvent
            {
                OrderN = orderN, Action = "PaymentDocumentAttached", ActorId = actorId,
                OccurredAtUtc = now, Status = entry.Status, Details = JsonSerializer.Serialize(new { PaymentN = paymentN })
            });
            return null;
        }, ct);
    }

    private async Task<bool> CanViewPaymentsAsync(ClaimsPrincipal actor, CancellationToken ct, bool invoice = false)
    {
        // Check the current permissions inside the access-management transaction.
        await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseSqlServer(db.Database.GetDbConnection()).Options);
        await identity.Database.UseTransactionAsync(db.Database.CurrentTransaction!.GetDbTransaction(), ct);
        var access = new StaffAccessService(identity);
        return await access.HasPermissionAsync(actor, PermissionCatalog.Payments.View, ct)
            && await access.HasPermissionAsync(actor, PermissionCatalog.Orders.View, ct)
            && (!invoice || await access.HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct)
                && await access.HasPermissionAsync(actor, PermissionCatalog.Partners.View, ct));
    }

    private static OrderPaymentDocument CreateDocument(OrderPayment payment, PreparedPrivateDocument document, string actorId, DateTime now)
        => new()
        {
            OrderPayment = payment, FileName = "payment-document" + document.Extension, Contents = document.Contents,
            UploadedById = actorId, UploadedAtUtc = now
        };
}
