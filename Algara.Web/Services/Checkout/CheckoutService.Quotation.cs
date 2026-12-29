using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

internal sealed record CheckoutPreview(DeliveryQuote? Quote = null, CheckoutPaymentPolicy? Policy = null,
    string? Fingerprint = null, string? ErrorKey = null, LeadEstimate? Estimate = null);

public sealed partial class CheckoutService
{
    internal async Task<CheckoutPreview> PreviewAsync(CartSnapshot snapshot, CheckoutForm form,
        ClaimsPrincipal actor, bool submitting, CancellationToken ct)
    {
        if (!CheckoutPayment.Supported(form.Payment) || !Enum.IsDefined(form.Method))
            return new(ErrorKey: "InvalidDetails");
        // Individual specifications are agreed in the inquiry, never priced from cart data.
        if (snapshot.Lines.Any(l => l.IndividualManufacture)) return new(ErrorKey: "InquiryRequired");
        if (!snapshot.CanQuote) return new(ErrorKey: "InvalidCart");
        Partner? partner = null;
        if (Owner(actor) != "guest")
        {
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            var user = await StaffAccessService.FindAuthenticatedUserAsync(identity, actor, ct);
            if (user == null) return new(ErrorKey: "Expired");
            var memberships = CustomerOrderAccess.SiteMemberships(db).Where(link => link.UserN == user.N);
            if (form.SiteN.HasValue) memberships = memberships.Where(link => link.PartnerN == form.SiteN);
            var sites = await CustomerOrderAccess.IsStaffAsync(identity, user.N, ct) ? [] :
                await memberships.AsNoTracking().Select(link => link.Partner).Take(2).ToListAsync(ct);
            if (sites.Count == 1) partner = sites[0];
            else if (sites.Count > 1 || form.SiteN.HasValue) return new(ErrorKey: "SelectCompanySite");
        }
        else if (form.SiteN.HasValue) return new(ErrorKey: "SelectCompanySite");

        var policy = await CheckoutPayment.PolicyAsync(db, snapshot, form.Method, partner, ct);
        if (submitting && !policy.Available) return new(ErrorKey: "BankUnavailable");
        var selected = policy.Normalize(form.Payment);
        if (submitting && form.Payment != selected) return new(ErrorKey: "Changed");
        var result = await delivery.CalculateAsync(snapshot, form.Method, form.City, form.PostalCode, form.Address,
            form.OfficeCode, ct, policy.Courier(selected));
        if (result.Quote == null) return new(ErrorKey: result.ErrorKey ?? "InvalidCart");
        var effective = policy.Normalize(selected, result.Quote.Total);
        if (submitting && effective != form.Payment) return new(ErrorKey: "Changed");
        form.Payment = effective;
        var estimate = await new LeadTimes(db).EstimateAsync(snapshot, form.Method, ct);
        return new(result.Quote, policy, CheckoutTokens.Fingerprint(snapshot, form, result.Quote,
            JsonSerializer.Serialize(new { policy, estimate })), Estimate: estimate);
    }
}
