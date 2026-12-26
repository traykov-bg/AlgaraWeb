using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed partial class StaffOrderService
{
    private static string ProformaOwner(ClaimsPrincipal actor, int n) => Owner(actor) + ":proforma:" + n;

    private async Task<Proforma?> ReadProformaAsync(int n, bool tracking, CancellationToken ct)
    {
        if (await new SalesQueries(db, clock).CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var source = tracking ? db.Proformas.AsTracking() : db.Proformas.AsNoTracking();
        return await source.Include(p => p.Invoice).ThenInclude(i => i.Items)
            .SingleOrDefaultAsync(p => p.InvoiceN == n && p.Invoice.CompanyN == company.N &&
                p.Invoice.InvoiceTypeN == InvoiceType.Proforma && p.Invoice.InvoiceNumberN == InvoiceNumber.Proforma &&
                p.Invoice.Direction == DocumentDirection.Outgoing && p.Invoice.Status == "Issued", ct);
    }

    private static bool SameRecipient(Proforma source, Partner partner)
    {
        var billing = partner.Company ?? partner;
        return partner.N == source.RecipientN && billing.N == source.Invoice.PartnerN && billing.IsActive &&
            WarehousePostingService.Snapshot(billing, partner) == source.RecipientSnapshot;
    }

    public async Task<ProformaOrderForm?> PrepareProformaOrderAsync(int n, ProformaOrderForm? posted,
        IdentityDbContext identity, ClaimsPrincipal actor, CancellationToken ct)
    {
        var source = await ReadProformaAsync(n, false, ct);
        if (source == null) return null;
        var page = posted ?? new ProformaOrderForm();
        page.Source = source;
        page.Error = ProformaOrderRules.BlockReason(source, PaymentRules.Today(clock));
        if (page.Error != null) return page;
        var partner = await new SalesQueries(db, clock).Customers(source.Invoice.CompanyN)
            .AsNoTracking().Include(p => p.Company).SingleOrDefaultAsync(p => p.N == source.RecipientN, ct);
        if (partner == null || !SameRecipient(source, partner))
        {
            page.Error = "Получателят липсва или е променен. Проверете избрания обект и фирмата.";
            return page;
        }
        page.Staff = new StaffOrderForm { PartnerN = partner.N, Partner = partner };
        await LoadCustomersAsync(page.Staff, db, identity, actor, ct);
        if (page.Staff.ActiveAccountCount > 0 && page.Staff.Customers.Count == 0)
        {
            page.Error = "Нямате право за избор на клиентски акаунт за този получател.";
            return page;
        }
        if (posted == null)
        {
            var owner = ProformaOwner(actor, n);
            page.SubmissionToken = tokens.Issue(owner);
            page.PreviewToken = tokens.Quote(tokens.Read(page.SubmissionToken, owner)!,
                ProformaOrderRules.Fingerprint(source, partner));
            page.CustomerUserN = page.Staff.CustomerUserN;
            var user = page.Staff.Customers.SingleOrDefault(u => u.N == page.CustomerUserN);
            page.ContactName = user?.ContactName ?? partner.ContactPerson ?? "";
            page.Phone = user?.Phone ?? partner.Phone ?? "";
        }
        return page;
    }

    public Task<int?> CreateProformaOrderAsync(ProformaOrderForm page, ClaimsPrincipal actor, CancellationToken ct)
    {
        var form = page.Staff;
        form.ContactName = page.ContactName;
        form.Phone = page.Phone;
        form.Channel = page.Channel;
        form.CustomerUserN = page.CustomerUserN;
        form.SubmissionToken = page.SubmissionToken;
        form.PreviewToken = page.PreviewToken;
        form.CustomerAgreed = page.CustomerAgreed;
        form.Reason = "Приета проформа №" + page.Source.Invoice.Number;
        return RunAsync(form, actor, true, page.Source.InvoiceN, ct);
    }

    // Runs inside the serializable staff order transaction, after staff and
    // account checks. A concurrent acceptance can only return the linked order.
    private async Task<int?> SaveProformaOrderAsync(int n, Partner partner, StaffOrderForm form,
        CheckoutTicket ticket, IdentityDbContext identity, ClaimsPrincipal actor, CancellationToken ct)
    {
        int? Fail(string error) { form.Error = error; return null; }

        var source = await ReadProformaAsync(n, true, ct);
        if (source == null) return Fail("Проверете собствената фирма и избраната проформа.");
        if (source.ConvertedOrderN is int previous) return previous;
        if (ProformaOrderRules.BlockReason(source, PaymentRules.Today(clock)) is { } problem) return Fail(problem);
        if (!SameRecipient(source, partner) ||
            !tokens.Matches(form.PreviewToken, ticket, ProformaOrderRules.Fingerprint(source, partner)))
            return Fail("Прегледът е изтекъл или данните са променени. Презаредете проформата.");
        if (!form.CustomerAgreed) return Fail(StaffOrderForm.AgreementRequired);

        var invoice = source.Invoice;
        var now = clock.GetUtcNow().UtcDateTime;
        var ids = invoice.Items.Where(i => i.ProductN.HasValue).Select(i => i.ProductN!.Value).Distinct().ToArray();
        var catalog = await new SalesQueries(db, clock).Catalog().Where(p => ids.Contains(p.N))
            .ToDictionaryAsync(p => p.N, ct);
        var services = await OrderServiceLines.LoadRegistryAsync(db, ct);
        var free = await WarehouseAvailability.FreeAsync(db, invoice.CompanyN, ids, now, ct);
        var (items, error) = ProformaOrderRules.PrepareItems(invoice.Items, catalog, services, free);
        if (items == null) return Fail(error!);
        var actorId = CheckoutService.Owner(actor);
        var order = new Order
        {
            PartnerN = partner.N, PartnerSnapshot = OrderPartnerSnapshot.Create(partner), UserN = form.CustomerUserN,
            CreatedByStaffId = actorId, CreateById = actorId, CreationChannel = form.Channel, SubmissionId = ticket.Id,
            ContactName = form.ContactName.Trim(), ContactPhone = form.Phone.Trim(), CreatedAt = now, ExpiresAtUtc = now.AddDays(7),
            DeliverySnapshot = DeliverySnapshotJson.Serialize(new { Method = DeliveryMethod.Pickup, Currency = "EUR", Payment = "OnReceipt" }),
            OrderItems = items, TotalAmount = invoice.TotalAmount
        };
        await RegisterStaffOrderAsync(order, new
        {
            form.Channel, form.Reason, form.PartnerN, form.CustomerUserN, CustomerAgreedAtUtc = now,
            ProformaN = n, ProformaNumber = invoice.Number
        }, ct);
        await db.SaveChangesAsync(ct);
        if (order.TotalAmount != invoice.TotalAmount) return Fail("Сумата на поръчката се различава от проформата.");

        source.ConvertedOrderN = order.N;
        db.InvoiceHistory.Add(new InvoiceHistory
        {
            InvoiceN = n, Action = "ProformaConverted", ActorId = actorId, CreatedAtUtc = now,
            ActorName = await identity.Users.Where(u => u.Id == actorId).Select(u => u.DisplayName).SingleAsync(ct),
            Details = JsonSerializer.Serialize(new { OrderN = order.N, order.TotalAmount, order.SubmissionId })
        });
        await db.SaveChangesAsync(ct);
        return order.N;
    }
}
