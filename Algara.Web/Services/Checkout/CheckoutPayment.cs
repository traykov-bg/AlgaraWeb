using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Shipping;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

internal static class TransferAccount
{
    internal static string Normalize(string? value) =>
        (value ?? "").Replace(" ", "").Replace("\u00a0", "").ToUpperInvariant();

    internal static Task<Partner?> MerchantAsync(ShopDbContext db, CancellationToken ct) =>
        db.OwnCompanyRegisters.AsNoTracking().Where(r => r.N == OwnCompanyRegister.SingletonN &&
                r.Company != null && r.Company.IsActive && r.Company.CompanyPartnerN == r.CompanyN)
            .Select(r => r.Company).SingleOrDefaultAsync(ct);

    internal static bool ValidBic(string? value) => string.IsNullOrEmpty(value) ||
        value.Length is 8 or 11 && value.Take(6).All(char.IsAsciiLetterUpper) &&
        value.Skip(6).All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));

    internal static string? Ending(string? value) => value is { Length: >= 4 } ? value[^4..] : null;

    // Check the IBAN before publishing it. The merchant must still verify ownership.
    internal static bool Valid(string? recipient, string? iban)
    {
        return !string.IsNullOrWhiteSpace(recipient) && recipient.Length <= 160 && !recipient.Any(char.IsControl) && ValidIban(iban);
    }

    internal static bool ValidIban(string? iban)
    {
        if (iban is not { Length: >= 15 and <= 34 } || !char.IsAsciiLetterUpper(iban[0]) ||
            !char.IsAsciiLetterUpper(iban[1]) || !char.IsAsciiDigit(iban[2]) || !char.IsAsciiDigit(iban[3]) ||
            iban.Substring(2, 2) is "00" or "01" or "99") return false;
        if (iban.StartsWith("BG", StringComparison.Ordinal) &&
            (iban.Length != 22 || !iban[4..8].All(char.IsAsciiLetterUpper) || !iban[8..14].All(char.IsAsciiDigit)))
            return false;
        int remainder = 0;
        foreach (var c in iban[4..] + iban[..4])
        {
            if (char.IsAsciiDigit(c)) remainder = (remainder * 10 + c - '0') % 97;
            else if (char.IsAsciiLetterUpper(c)) remainder = (remainder * 100 + c - 'A' + 10) % 97;
            else return false;
        }
        return remainder == 1;
    }
}

// These are instructions. Only the payments ledger establishes receipt.
// A future online card provider needs confirmed settlement separate from in-store POS.
internal static class CheckoutPayment
{
    internal const string Receipt = "OnReceipt";
    internal const string StorePos = "StorePos";
    internal const string Transfer = "BankTransfer";
    internal const string Split = "BankSplit";
    internal const string OnlineCard = "OnlineCard";

    internal static bool Supported(string? choice) => choice is Receipt or StorePos or Transfer or Split;
    internal static bool Bank(string? choice) => choice is Transfer or Split;

    internal static string? Choice(Order order, bool includeStaff = false)
    {
        var data = OrderSnapshotJson.Read(order.DeliverySnapshot);
        var choice = data.Text("Payment");
        if (!Supported(choice) || data.Method() is not { } method ||
            choice == StorePos && method != DeliveryMethod.Pickup) return null;
        var plan = data.Text("PaymentPlan");
        // Staff orders and proformas may specify OnReceipt without a storefront payment plan.
        if (includeStaff && order.CreatedByStaffId != null && plan == null && choice == Receipt) return Receipt;
        return plan == "v1" || order.InquiryN > 0 && order.InquiryOfferN > 0 ? choice : null;
    }

    // A revised on-receipt agreement follows the destination. Never move a bank agreement to collection.
    internal static string? RevisedChoice(string? choice, DeliveryMethod method, decimal total, bool posActive)
    {
        if (choice is not (Receipt or StorePos)) return choice;
        if (method != DeliveryMethod.Pickup) return Receipt;
        return choice == StorePos || posActive && Payments.CashPaymentLimit.Reached(total) ? StorePos : Receipt;
    }

    internal static CourierPayment RevisedCourier(Order order, decimal received, decimal services, bool manufacture,
        bool? exempt = null)
    {
        if (Choice(order, includeStaff: true) is not { } choice) return default;
        var waived = exempt ?? order.DepositExempt == true;
        var rate = manufacture && !waived ? order.DepositPercent ?? 50m : 0m;
        return new(Bank(choice), rate, received, services)
        {
            PreviouslyApprovedMinimum = order.Status == OrderStatus.Confirmed && !order.DepositRecheckRequired
                ? Payments.PaymentRules.Deposit(order, waived) : null
        };
    }

    internal static bool RequiresDeposit(CartSnapshot cart) =>
        cart.Lines.Any(line => line.IndividualManufacture || line.Availability == ProductAvailability.MadeToOrder);

    internal static Task<CheckoutPaymentPolicy> PolicyAsync(ShopDbContext db, CartSnapshot cart,
        DeliveryMethod method, Partner? partner, CancellationToken ct) =>
        PolicyAsync(db, RequiresDeposit(cart), method, partner, ct);

    internal static async Task<CheckoutPaymentPolicy> PolicyAsync(ShopDbContext db, bool required,
        DeliveryMethod method, Partner? partner, CancellationToken ct)
    {
        var policy = await db.PaymentPolicies.AsNoTracking().SingleAsync(p => p.N == 1, ct);
        // IDs from the seeded accounting catalogue are stable even if labels are translated or renamed.
        var active = await db.PaymentMethods.Where(m => m.IsActive && (m.N == 1 || m.N == 2 || m.N == 3 || m.N == 4))
            .Select(m => m.N).ToListAsync(ct);
        var merchant = await TransferAccount.MerchantAsync(db, ct);
        var bank = active.Contains(2) && TransferAccount.Valid(merchant?.TransferRecipient, merchant?.TransferIban);
        var pickupDeposit = required && partner?.DepositExempt != true
            ? policy.DepositPercent : 0m;
        return new(required, policy.DepositPercent, required && partner?.DepositExempt == true, bank,
            active.Contains(DeliveryQuoteService.Provider(method).HasValue ? 4 : 1),
            Convert.ToBase64String(policy.RowVersion) + "/" + merchant?.N + "/" +
                Convert.ToBase64String(merchant?.RowVersion ?? []), partner?.N, merchant?.N)
        {
            Pickup = method == DeliveryMethod.Pickup,
            // A deposit still needs a bank transfer. The terminal is for the balance at collection.
            PickupPosEnabled = active.Contains(3) && (pickupDeposit == 0m || bank && pickupDeposit < 100m)
        };
    }
}

internal sealed record CheckoutPaymentPolicy(bool Required, decimal Percent, bool Exempt,
    bool BankAvailable, bool ReceiptAvailable, string Version, int? PartnerN, int? MerchantN = null)
{
    internal bool CashRestricted { get; init; }
    internal bool Pickup { get; init; }
    internal bool PickupPosEnabled { get; init; }
    internal bool StorePosAvailable => CashRestricted && Pickup && PickupPosEnabled;

    internal CheckoutPaymentPolicy ForTotal(decimal total) =>
        Payments.CashPaymentLimit.Reached(total) ? this with { CashRestricted = true, ReceiptAvailable = false } : this;

    internal string? CashError(string choice)
    {
        if (choice == CheckoutPayment.StorePos)
            return StorePosAvailable ? null : "Changed";
        if (!CashRestricted) return null;
        if (!BankAvailable) return "CashPaymentLimitNoBank";
        return CheckoutPayment.Bank(choice) ? null : "CashPaymentLimit";
    }

    internal decimal Rate => Required && !Exempt ? Percent : 0m;
    internal decimal Deposit(decimal total) => CourierPayment.Minimum(total, Rate);
    internal bool Available => BankAvailable || (ReceiptAvailable || StorePosAvailable) && Rate == 0;

    // Preview can change a no-longer-applicable selection. Submit must match it exactly.
    internal string Normalize(string choice, decimal? total = null)
    {
        if (Rate == 100m || total is > 0m && Deposit(total.Value) >= total) return CheckoutPayment.Transfer;
        if (choice == CheckoutPayment.StorePos && StorePosAvailable) return choice;
        if (!BankAvailable) return CheckoutPayment.Receipt;
        if (choice == CheckoutPayment.Split && Rate == 0m ||
            choice == CheckoutPayment.Receipt && !ReceiptAvailable) return CheckoutPayment.Transfer;
        return choice;
    }

    internal CourierPayment Courier(string choice, decimal services = 0m, decimal? agreedDeliveryAmount = null) =>
        new(CheckoutPayment.Bank(choice), Rate, Services: services) { AgreedDeliveryAmount = agreedDeliveryAmount };
}
