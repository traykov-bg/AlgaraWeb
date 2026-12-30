using System.Security.Claims;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Services.Email;
using Algara.Web.ViewModels;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Withdrawals;

public sealed class WithdrawalService(IdentityDbContext db, EmailOutboxFactory outbox, TimeProvider clock)
{
    internal async Task<ContractWithdrawal> SubmitAsync(WithdrawalDraft draft, CancellationToken ct)
    {
        var submitted = clock.GetUtcNow().UtcDateTime;
        var existing = await FindAsync(draft.Id, ct);
        if (existing != null) return existing;

        var row = CreateDeclaration(draft, submitted);
        QueueReceipt(row);
        db.ContractWithdrawals.Add(row);
        try
        {
            // One commit covers both the declaration and its confirmation, even when SMTP is offline.
            await db.SaveChangesAsync(ct);
            return row;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Two tabs may have confirmed the same preview concurrently. The losing insert rolled back.
            db.Entry(row).State = EntityState.Detached;
            db.Entry(row.EmailMessage).State = EntityState.Detached;
            var winner = await FindAsync(draft.Id, ct);
            if (winner == null) throw;
            return winner;
        }
    }

    internal Task<ContractWithdrawal?> FindAsync(Guid id, CancellationToken ct) =>
        db.ContractWithdrawals.AsNoTracking().Include(w => w.EmailMessage).SingleOrDefaultAsync(w => w.Id == id, ct);

    internal Task<string?> ReceiptAsync(Guid id, CancellationToken ct) =>
        db.ContractWithdrawals.AsNoTracking().Where(w => w.Id == id).Select(w => w.ReceiptText).SingleOrDefaultAsync(ct);

    internal static ContractWithdrawal CreateDeclaration(WithdrawalDraft draft, DateTime submittedUtc)
    {
        var form = draft.Form;
        var row = new ContractWithdrawal
        {
            Id = draft.Id, SubmittedAtUtc = submittedUtc, English = draft.English,
            Name = form.Name, Contract = form.Contract, Email = form.Email, Items = form.Items
        };
        var local = OrderTime.InSofia(submittedUtc);
        var time = FormattableString.Invariant($"{local:dd.MM.yyyy HH:mm:ss} (Europe/Sofia) · {submittedUtc:yyyy-MM-dd HH:mm:ss} UTC");
        const string merchant = "„Алгара дизайн“ ЕООД · 208361442";
        row.ReceiptText = row.English
            ? $"""
                {merchant}
                Acknowledgement of receipt of your withdrawal
                Reference: {row.Reference}
                Submitted: {time}

                {form.Statement(true)}
                Name: {row.Name}
                Order: {row.Contract}
                Confirmation email: {row.Email}
                Scope of withdrawal: {row.Items ?? "Entire order"}

                Please keep this copy. It confirms receipt of your declaration. Any return and refund are handled separately.
                """
            : $"""
                {merchant}
                Потвърждение за получено изявление за отказ от поръчка
                Номер: {row.Reference}
                Подадено на: {time}

                {form.Statement(false)}
                Име: {row.Name}
                Поръчка: {row.Contract}
                Имейл за потвърждение: {row.Email}
                Обхват на отказа: {row.Items ?? "Цялата поръчка"}

                Запазете това копие. То удостоверява получаването на изявлението Ви. Връщането на стоки и възстановяването на суми се обработват отделно.
                """;
        return row;
    }

    private void QueueReceipt(ContractWithdrawal row)
    {
        var subject = row.English ? "Algara · Withdrawal received" : "Алгара · Получен отказ от поръчка";
        row.EmailMessage = outbox.Create(row.Email, subject, row.ReceiptText, null, null, null);
        row.EmailMessageId = row.EmailMessage.Id;
    }

    public Task<bool> ReviewByStaffAsync(Guid id, string version, ClaimsPrincipal actor, CancellationToken ct) =>
        UpdateAsync(id, version, actor, retry: false, ct);

    public Task<bool> RetryEmailAsync(Guid id, string version, ClaimsPrincipal actor, CancellationToken ct) =>
        UpdateAsync(id, version, actor, retry: true, ct);

    private async Task<bool> UpdateAsync(Guid id, string version, ClaimsPrincipal actor, bool retry, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Shared',
                 @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51004, 'Access management is busy.', 1;
            """, ct);
        var access = new StaffAccessService(db);
        if (!await access.HasPermissionAsync(actor, PermissionCatalog.Orders.View, ct)
            || !await access.HasPermissionAsync(actor, PermissionCatalog.Orders.ChangeStatus, ct)) return false;
        var user = await StaffAccessService.FindAuthenticatedUserAsync(db, actor, ct);
        if (user == null) return false;

        var row = await db.ContractWithdrawals.Include(w => w.EmailMessage).SingleOrDefaultAsync(w => w.Id == id, ct);
        if (row == null || Convert.ToBase64String(row.RowVersion) != version) return false;
        if (retry)
        {
            if (row.EmailMessage.State is not (EmailOutboxStates.Failed or EmailOutboxStates.Cancelled)) return false;
            QueueReceipt(row);
            db.EmailOutboxMessages.Add(row.EmailMessage);
        }
        else
        {
            if (row.ReviewedAtUtc.HasValue) return false;
            row.ReviewedAtUtc = clock.GetUtcNow().UtcDateTime;
            row.ReviewedByUserN = user.N;
        }

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException) { return false; }
    }
}
