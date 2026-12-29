using Algara.Data.Models;
using Algara.Web.Services.Checkout;

namespace Algara.Web.ViewModels.Admin;

// Keep the amount needed for confirmation separate from the final order balance.
public sealed record AdminOrderUpfrontNotice(string Title, string Explanation, bool Warning,
    decimal? Shortfall = null, DateTime? DeadlineUtc = null)
{
    public static AdminOrderUpfrontNotice? Create(Order order, decimal? paid, OrderPaymentAssessment? assessment, DateTime now)
    {
        if (paid == null || assessment == null || order.Status is not (OrderStatus.Pending or OrderStatus.Confirmed))
            return null;

        if (!assessment.KnownTerms)
            return order.Status == OrderStatus.Pending && paid > 0
                ? new("Платена сума — проверете условията",
                    "Липсват данни за необходимия аванс. Проверете уговорката с клиента и потвърдете ръчно.", true)
                : null;

        if (assessment.Sufficient || assessment.Shortfall <= 0)
            return order.Status == OrderStatus.Pending && paid > 0
                ? new("Платена сума — необходимо потвърждение",
                    "Проверете наличностите и условията на поръчката преди потвърждение.", true)
                : null;

        // A correction, an agreed edit or an authorized exception can all leave a
        // confirmed order below the minimum. The review must not undo confirmation.
        if (order.Status == OrderStatus.Confirmed)
            return new("Плащане под минимума",
                "Поръчката остава потвърдена. Проверете плащанията и уговорените условия преди предаване.",
                true, assessment.Shortfall);

        if (paid > 0 && order.ExpiresAtUtc <= now)
            return new(assessment.FullTransfer ? "Просрочен банков превод" : "Просрочено капаро",
                "Има частично плащане. Поръчката остава отворена. Уточнете доплащането с клиента.",
                true, assessment.Shortfall, order.ExpiresAtUtc);

        return new(assessment.FullTransfer ? "Очаква банков превод" : "Очаква капаро",
            "За потвърждение е необходимо да се отчете оставащата част от аванса.",
            false, assessment.Shortfall, order.ExpiresAtUtc);
    }
}
