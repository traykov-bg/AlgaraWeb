using Algara.Web.Services.Inquiries;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.Web.Services.Checkout;

/// <summary>Split values use persisted order-item IDs, not offer-editor indexes.</summary>
public sealed class OrderServiceAmountsBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext context)
    {
        var amounts = new Dictionary<int, decimal>();
        if (context.HttpContext.Request.HasFormContentType)
        foreach (var pair in context.HttpContext.Request.Form.Where(p => p.Key.StartsWith(context.ModelName + "[", StringComparison.Ordinal)))
        {
            context.ModelState.SetModelValue(pair.Key, new ValueProviderResult(pair.Value));
            var indexText = pair.Key.EndsWith(']') ? pair.Key[(context.ModelName.Length + 1)..^1] : "";
            if (amounts.Count >= 20 || !pair.Key.EndsWith(']') || !int.TryParse(indexText, out var itemN) || itemN <= 0 ||
                amounts.ContainsKey(itemN) || pair.Value.Count != 1 || !ServiceAmountsBinder.TryAmount(pair.Value[0], out var amount))
                context.ModelState.TryAddModelError(pair.Key, "Въведете валидна сума за услугата.");
            else amounts.Add(itemN, amount);
        }
        context.Result = ModelBindingResult.Success(amounts);
        return Task.CompletedTask;
    }
}
