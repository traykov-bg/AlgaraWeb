namespace Algara.Web.ViewModels;

public sealed class WithdrawalForm
{
    public string Name { get; set; } = "";
    public string Contract { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Items { get; set; }

    public string Statement(bool english) => string.IsNullOrWhiteSpace(Items)
        ? english ? "I withdraw from the entire order identified below."
                  : "Уведомявам Ви, че се отказвам от цялата поръчка."
        : english ? "I withdraw from my order only for the items listed below."
                  : "Уведомявам Ви, че се отказвам само от изброените стоки в поръчката.";
}

public sealed class WithdrawalReview
{
    public required WithdrawalForm Form { get; init; }
    public required string Token { get; init; }
    public bool English { get; init; }
}

public sealed class WithdrawalReceipt
{
    public required WithdrawalForm Form { get; init; }
    public required string Reference { get; init; }
    public required DateTime SubmittedAtSofia { get; init; }
    public required string DownloadToken { get; init; }
    public bool English { get; init; }
    public bool MailAccepted { get; init; }
    public bool MailFailed { get; init; }
}
