using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Algara.Web.Authorization;

// Links to document operations also appear on order, warehouse and payment pages.
[HtmlTargetElement("a", Attributes = "asp-action")]
public sealed class OrderDocumentLinkTagHelper : TagHelper
{
    [ViewContext, HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        var controller = context.AllAttributes["asp-controller"]?.Value?.ToString() ??
            ViewContext.RouteData.Values["controller"]?.ToString();
        if (controller != "AdminSales") return;
        var required = AdminSalesController.RequiredMode(context.AllAttributes["asp-action"]?.Value?.ToString());
        if (required != OrderDocumentMode.OrdersOnly &&
            await OrderDocumentModes.ForRequestAsync(ViewContext.HttpContext) < required)
            output.SuppressOutput();
    }
}
