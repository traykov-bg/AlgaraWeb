using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers
{
    using Algara.Web.Services.Cart;

    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public class OrderController(CartService cart) : Controller
    {
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var snapshot = await cart.GetAsync();
            return Request.Headers["X-Requested-With"] == "XMLHttpRequest"
                ? PartialView("_Cart", snapshot)
                : View(snapshot);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Add(int productN, int? variantN, int quantity = 1)
        {
            var result = ModelState.IsValid ? await cart.AddAsync(productN, variantN, quantity) : new(CartLineIssue.InvalidQuantity);
            TempData["CartMessage"] = result.Success ? "Added" : "Issue" + result.Issue;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Update(int productN, int? variantN, int quantity)
        {
            var result = ModelState.IsValid ? await cart.UpdateAsync(productN, variantN, quantity) : new(CartLineIssue.InvalidQuantity);
            TempData["CartMessage"] = result.Success ? "Updated" : "Issue" + result.Issue;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public IActionResult Remove(int productN, int? variantN)
        {
            if (ModelState.IsValid) cart.Remove(productN, variantN);
            return RedirectToAction(nameof(Index));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public IActionResult Clear()
        {
            cart.Clear();
            return RedirectToAction(nameof(Index));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Restore([FromForm] List<CartEntry> entries, int position = 0)
        {
            var result = ModelState.IsValid && entries != null
                ? await cart.RestoreAsync(entries, position)
                : new CartChangeResult(CartLineIssue.InvalidQuantity);
            TempData["CartMessage"] = result.Success ? "Restored" : "Issue" + result.Issue;
            return RedirectToAction(nameof(Index));
        }
    }
}
