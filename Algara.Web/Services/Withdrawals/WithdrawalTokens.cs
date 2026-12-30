using System.Security.Cryptography;
using System.Text.Json;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.DataProtection;

namespace Algara.Web.Services.Withdrawals;

// The protected preview is the only input to confirmation. No personal data in URLs or TempData.
internal sealed class WithdrawalDraft
{
    public Guid Id { get; init; }
    public WithdrawalForm Form { get; init; } = new();
    public bool English { get; init; }
    public DateTimeOffset Expires { get; init; }
}

public sealed class WithdrawalTokens(IDataProtectionProvider protection, TimeProvider clock)
{
    private readonly IDataProtector review = protection.CreateProtector("Algara.Withdrawal.Preview.v1");
    private readonly IDataProtector download = protection.CreateProtector("Algara.Withdrawal.Receipt.v1");

    internal string Preview(WithdrawalForm form, bool english) =>
        review.Protect(JsonSerializer.Serialize(new WithdrawalDraft
        {
            Id = Guid.NewGuid(), Form = form, English = english, Expires = clock.GetUtcNow().AddHours(24)
        }));

    internal string Translate(WithdrawalDraft draft, bool english) =>
        review.Protect(JsonSerializer.Serialize(new WithdrawalDraft
        {
            Id = draft.Id, Form = draft.Form, English = english, Expires = draft.Expires
        }));

    internal WithdrawalDraft? ReadPreview(string? value)
    {
        var draft = Read<WithdrawalDraft>(review, value);
        return draft != null && draft.Id != Guid.Empty && draft.Expires > clock.GetUtcNow()
            && !WithdrawalRules.Errors(draft.Form).Any() ? draft : null;
    }

    private sealed record Receipt(Guid Id, DateTimeOffset Expires);

    internal string Download(Guid id) =>
        download.Protect(JsonSerializer.Serialize(new Receipt(id, clock.GetUtcNow().AddHours(24))));

    internal Guid? ReadDownload(string? value)
    {
        var receipt = Read<Receipt>(download, value);
        return receipt != null && receipt.Id != Guid.Empty && receipt.Expires > clock.GetUtcNow() ? receipt.Id : null;
    }

    private static T? Read<T>(IDataProtector protector, string? value) where T : class
    {
        if (value?.Length is not (> 0 and <= 16000)) return null;
        try { return JsonSerializer.Deserialize<T>(protector.Unprotect(value)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }
}
