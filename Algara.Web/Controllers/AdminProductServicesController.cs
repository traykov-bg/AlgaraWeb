using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    private void PrepareServiceProductInput(AdminProductFormViewModel vm, Product? existing)
    {
        if (existing != null && existing.IsService != vm.IsService)
        {
            vm.IsService = existing.IsService;
            ModelState.Remove(nameof(vm.IsService));
            ModelState.AddModelError(nameof(vm.IsService), "Видът стока или услуга се избира при създаване и не може да се променя. Създайте отделен артикул.");
        }
        if (!vm.IsService) return;

        // A service has no physical inventory or shipping properties. Ignore even
        // forged physical inputs before checking field permissions or MVC errors.
        vm.Materials = null;
        vm.EnglishMaterials = null;
        vm.WidthCm = vm.HeightCm = vm.DepthCm = null;
        vm.StockQuantity = null;
        vm.OrderMode = ProductOrderMode.StockOnly;
        vm.ManufacturingDays = null;
        vm.OptionKind = ProductOptionKind.None;
        vm.Variants = [];
        vm.FabricSurcharges = [];
        vm.ShippingParcels = [];
        vm.AllowsCourier = vm.UseCatalogDimensionsForShipping = false;
        vm.IsCustomizable = vm.IsFeatured = false;
        vm.IsStaffOnly = existing?.IsStaffOnly ?? false;
        string[] ignored = [nameof(vm.Materials), nameof(vm.EnglishMaterials), nameof(vm.WidthCm), nameof(vm.HeightCm), nameof(vm.DepthCm),
            nameof(vm.StockQuantity), nameof(vm.OrderMode), nameof(vm.ManufacturingDays), nameof(vm.OptionKind), nameof(vm.Variants), nameof(vm.FabricSurcharges), nameof(vm.ShippingParcels),
            nameof(vm.AllowsCourier), nameof(vm.UseCatalogDimensionsForShipping), nameof(vm.IsCustomizable), nameof(vm.IsFeatured), nameof(vm.IsStaffOnly)];
        foreach (var key in ModelState.Keys.Where(key => ignored.Any(field => key == field || key.StartsWith(field + "[", StringComparison.Ordinal) || key.StartsWith(field + ".", StringComparison.Ordinal))).ToArray())
            ModelState.Remove(key);
    }
}
