using System.Linq.Expressions;
using Algara.Identity.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed record AdminWithdrawalRow(ContractWithdrawal Request, string MailState)
{
    public bool CanRetry => MailState is EmailOutboxStates.Failed or EmailOutboxStates.Cancelled;
}

public sealed record AdminWithdrawalList(
    IReadOnlyList<AdminWithdrawalRow> Rows, bool All, int ActiveCount, int TotalCount, ReportPager Pager)
{
    // Staff review and acceptance by the mail server are independent.
    public static Expression<Func<ContractWithdrawal, bool>> NeedsAttention =>
        request => request.ReviewedAtUtc == null || request.EmailMessage.State != EmailOutboxStates.Accepted;
}
