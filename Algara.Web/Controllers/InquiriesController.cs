using System.Globalization;
using System.Security.Claims;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Email;
using Algara.Web.Services.Inquiries;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ContentDispositionHeaderValue = Microsoft.Net.Http.Headers.ContentDispositionHeaderValue;

namespace Algara.Web.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class InquiriesController(ShopDbContext db, InquiryService service, CheckoutTokens tokens,
    StaffAccessService access, IProductRepository products) : Controller
{
    private CancellationToken Ct => HttpContext.RequestAborted;
    private string? Guest(int n) => Request.Cookies["Algara.Inquiry." + n];
    private void SetGuest(int n, string token) => Response.Cookies.Append("Algara.Inquiry." + n, token,
        new CookieOptions { HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Strict,
            Path = "/inquiries", MaxAge = TimeSpan.FromDays(30), IsEssential = true });

    [HttpGet("/inquiries/new")]
    public async Task<IActionResult> New(int? productN, int? variantN = null, int quantity = 1)
    {
        var form = new InquiryForm { ProductN = productN, VariantN = variantN, Quantity = quantity, SubmissionToken = tokens.Issue(InquiryService.Owner(User, false)) };
        if (!await PopulateProduct(form, true)) return NotFound();
        return await NewViewAsync(form);
    }

    [HttpPost("/inquiries/product"), ValidateAntiForgeryToken]
    public IActionResult ProductEntry(int productN, int? variantN, int quantity = 1) =>
        RedirectToAction(nameof(New), new { productN, variantN, quantity });

    private string? LocalImage(string? source)
    {
        var url = StorefrontLink.Resolve(source, Request.PathBase);
        return url?.StartsWith('/') == true ? url : null;
    }

    private (string? Url, string? Hex) Swatch(CatalogColor? color)
    {
        var hex = color?.HexColor;
        return (LocalImage(color?.ImageUrl) ?? LocalImage(color?.Fabric?.ImageUrl),
            hex is { Length: 7 } && hex[0] == '#' && hex.Skip(1).All(char.IsAsciiHexDigit) ? hex : null);
    }

    private async Task<ViewResult> NewViewAsync(InquiryForm form)
    {
        if (!form.Staff && !form.ProductN.HasValue)
            form.CustomImageUrl = LocalImage(await products.GetPublicFabricImageAsync());
        return View("New", form);
    }

    private async Task<bool> PopulateProduct(InquiryForm form, bool initial)
    {
        form.ProductSelection = null;
        form.SelectedProduct = null;
        if (!form.ProductN.HasValue) return form.VariantN == null;
        var product = form.Staff ? await products.GetByNAsync(form.ProductN.Value)
            : await products.GetPublicDetailAsync(form.ProductN.Value);
        if (product == null || product.IsStaffOnly || product.IsService) return false;
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        form.ProductSelection = InquiryProductSelection.Describe(product, form.VariantN, form.Quantity, language, out var variant);
        if (form.ProductSelection == null) return false;
        if (!form.Staff)
        {
            var color = variant?.Color;
            var swatch = Swatch(color);
            form.SelectedProduct = new InquiryProductCard(
                product.GetName(language), variant?.Sku ?? product.Sku,
                PublicProductImages.Resolve(product, variant, Request.PathBase),
                color?.Fabric?.GetName(language), color?.GetName(language),
                swatch.Url, swatch.Hex);
        }
        if (initial) {
            form.Dimensions = InquiryProductSelection.Dimensions(product, language);
            form.Materials = product.GetMaterials(language);
            form.Description = (product.OrderMode, language) switch
            {
                (ProductOrderMode.InquiryOnly, "en") => "Please send a quote with the price and delivery time for the selected item.",
                (ProductOrderMode.InquiryOnly, _) => "Моля за оферта с цена и срок за доставка на избрания артикул.",
                (_, "en") => "Please advise availability and delivery timeframe for the selected item.",
                _ => "Моля за информация за наличност и срок за доставка на избрания артикул."
            };
        }
        return true;
    }

    [HttpGet("/admin/inquiries/new"), RequirePermission(PermissionCatalog.Inquiries.View, PermissionCatalog.Inquiries.Create)]
    public IActionResult StaffNew(int? productN) => View("New", new InquiryForm { Staff = true, ProductN = productN, SubmissionToken = tokens.Issue(InquiryService.Owner(User, true)) });

    [HttpPost("/inquiries/new"), ValidateAntiForgeryToken, EnableRateLimiting("Inquiries")]
    [RequestSizeLimit(27 * 1024 * 1024), RequestFormLimits(MultipartBodyLengthLimit = 26 * 1024 * 1024)]
    public Task<IActionResult> Create(InquiryForm form) => CreateCore(form, false);

    // Staff workflow uses permission/CSRF/live session checks, not the public IP-based anti-spam quota.
    [HttpPost("/admin/inquiries/new"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Inquiries.View, PermissionCatalog.Inquiries.Create)]
    [RequestSizeLimit(27 * 1024 * 1024), RequestFormLimits(MultipartBodyLengthLimit = 26 * 1024 * 1024)]
    public Task<IActionResult> StaffCreate(InquiryForm form) => CreateCore(form, true);

    private async Task<IActionResult> CreateCore(InquiryForm form, bool staff)
    {
        form.Staff = staff;
        if (!await PopulateProduct(form, false)) { form.Error = "ProductUnavailable"; return await NewViewAsync(form); }
        if (!ModelState.IsValid) { form.Error = "Invalid"; return await NewViewAsync(form); }
        var inquiry = await service.CreateAsync(form, User, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, Ct);
        if (inquiry == null) return await NewViewAsync(form);
        if (!staff && inquiry.CustomerId == null)
        {
            var ticket = tokens.Read(form.SubmissionToken, InquiryService.Owner(User, false))!;
            SetGuest(inquiry.N, ticket.GuestSecret);
        }
        return RedirectToAction(staff ? nameof(StaffDetails) : nameof(Details), new { n = inquiry.N });
    }

    [HttpGet("/inquiries"), Authorize]
    public async Task<IActionResult> Mine(int page = 1, string? filter = null)
    {
        var id = await service.CurrentCustomerIdAsync(User, Ct);
        if (id == null) return Forbid();

        var own = db.Set<FurnitureInquiry>().AsNoTracking().Where(q => q.CustomerId == id);
        var counts = await own.GroupBy(q => q.Status).Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(c => c.Status, c => c.Count, Ct);
        var model = new CustomerInquiryList(counts, filter, page);
        var rows = await model.ApplyPage(own).Select(q => new
        {
            q.N, q.Status, q.CreatedAtUtc, q.UpdatedAtUtc, q.ProductName, q.ProductN, q.VariantN, q.OrderN,
            Summary = q.Dimensions != "" ? q.Dimensions : q.Materials != "" ? q.Materials : q.Description,
            Price = q.Offers.OrderByDescending(o => o.N).Select(o => (decimal?)o.Price).FirstOrDefault()
        }).ToListAsync(Ct);

        var productIds = rows.Where(q => q.ProductN.HasValue).Select(q => q.ProductN!.Value).Distinct().ToArray();
        var variantIds = rows.Where(q => q.VariantN.HasValue).Select(q => q.VariantN!.Value).Distinct().ToArray();
        var images = await PublicProductImages.LoadAsync(db, productIds, variantIds, Ct);
        var fabric = rows.Any(q => q.ProductN == null) ? LocalImage(await products.GetPublicFabricImageAsync()) : null;
        foreach (var row in rows)
        {
            string? image = row.ProductN == null ? fabric : null;
            if (row.ProductN is int productN && images.TryGetValue(productN, out var product))
                image = PublicProductImages.Resolve(product,
                    product.GetSelectableVariants().SingleOrDefault(v => v.N == row.VariantN), Request.PathBase);

            var summary = row.Summary;
            if (summary.Length > 160)
                summary = summary[..(char.IsHighSurrogate(summary[159]) ? 159 : 160)] + "…";
            model.Items.Add(new(row.N, row.Status, row.CreatedAtUtc, row.UpdatedAtUtc,
                row.ProductName, summary, image, row.Price, row.OrderN));
        }
        return View("Mine", model);
    }

    [HttpGet("/admin/inquiries"), RequirePermission(PermissionCatalog.Inquiries.View)]
    public async Task<IActionResult> Index(string? q, InquiryStatus? status, int page = 1, string? owner = null)
    {
        const int pageSize = 25;
        if (!ModelState.IsValid || owner is not (null or "" or "mine" or "unassigned")) return BadRequest();
        page = Math.Clamp(page, 1, 100000);
        var rows = db.Set<FurnitureInquiry>().AsNoTracking();
        if (status.HasValue) rows = rows.Where(x => x.Status == status);
        if (owner == "mine")
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId)) return Forbid();
            rows = rows.Where(x => x.AssignedStaffId == userId);
        }
        else if (owner == "unassigned") rows = rows.Where(x => x.AssignedStaffId == null);
        if (!string.IsNullOrWhiteSpace(q))
        {
            q = q.Trim();
            if (q.Length > 121) q = q[..(char.IsHighSurrogate(q[120]) ? 120 : 121)];
            int.TryParse(q.TrimStart('№', '#'), out var n);
            rows = rows.Where(x => x.N == n || x.ContactName.Contains(q) || x.Phone.Contains(q) ||
                x.Email != null && x.Email.Contains(q) || x.ProductName != null && x.ProductName.Contains(q));
        }
        var items = await rows.OrderByDescending(x => x.N).Skip((page - 1) * pageSize).Take(pageSize + 1)
            .Select(x => new StaffInquiryRow(x.N, x.ContactName, x.Phone, x.ProductName,
                db.Products.Where(p => p.N == x.ProductN).Select(p => p.Images.OrderBy(i => i.DisplayOrder)
                    .ThenBy(i => i.N).Select(i => i.ImageUrl).FirstOrDefault() ?? p.ImageUrl).FirstOrDefault(),
                x.Channel, x.Attachments.Count, x.Status, x.UpdatedAtUtc,
                x.AssignedStaffId == null ? null : x.Events.Where(e => e.ActorId == x.AssignedStaffId)
                    .OrderByDescending(e => e.N).Select(e => e.ActorName).FirstOrDefault(), x.Description.Substring(0, 220)))
            .ToListAsync(Ct);
        var hasNext = items.Count > pageSize;
        if (hasNext) items.RemoveAt(pageSize);
        return View("List", new StaffInquiryList(items, q, status, owner, page, hasNext));
    }

    [HttpGet("/inquiries/{n:int}")]
    public Task<IActionResult> Details(int n, int page = 1, string? filter = null) =>
        DetailCore(n, false, page: page, filter: filter);
    [HttpGet("/admin/inquiries/{n:int}"), RequirePermission(PermissionCatalog.Inquiries.View)]
    public Task<IActionResult> StaffDetails(int n) => DetailCore(n, true);

    [HttpGet("/admin/inquiries/products"), RequirePermission(PermissionCatalog.Inquiries.View, PermissionCatalog.Inquiries.Manage,
        PermissionCatalog.Orders.View, PermissionCatalog.Orders.Create, PermissionCatalog.Partners.View)]
    public async Task<IActionResult> Products(string? q) => Json(await ProductChoices(q));

    private async Task<List<AgreedOfferLine>> ProductChoices(string? search)
    {
        var choices = new List<AgreedOfferLine>();
        if (search?.Trim() is not { Length: >= 2 and <= 100 } query) return choices;
        var ids = await db.Products.AsNoTracking().Where(p => p.IsActive && !p.IsService &&
            (p.Name.Contains(query) || p.Sku.Contains(query) || p.Variants.Any(v => v.Sku.Contains(query))))
            .OrderBy(p => p.Name).ThenBy(p => p.N).Select(p => p.N).Take(15).ToListAsync(Ct);
        var repository = new Algara.Data.Repositories.ProductRepository(db);
        foreach(var id in ids) {
            var product = await repository.GetByNAsync(id);
            if (product == null) continue;
            var variants = product.OptionKind == ProductOptionKind.None ? new int?[] { null } :
                product.GetSelectableVariants().OrderByDescending(v => v.Sku.Contains(query,StringComparison.OrdinalIgnoreCase)).Select(v => (int?)v.N);
            foreach(var variant in variants.Take(30 - choices.Count))
                if(InquiryOfferBuilder.Selection(product,variant,1,DateTime.UtcNow) is {} choice) choices.Add(choice);
            if(choices.Count == 30) break;
        }
        return choices;
    }

    private string? ApplyAssemblyName(InquiryUpdate draft, IReadOnlyDictionary<string, Product> registry)
    {
        if (!registry.TryGetValue(ServiceProductRoles.Assembly, out var assembly) || string.IsNullOrWhiteSpace(assembly.Name))
            return null;

        var name = assembly.Name.Trim();
        for (var i = 0; i < draft.Services.Count; i++)
        {
            var item = draft.Services[i];
            if (item.ServiceRole != ServiceProductRoles.Assembly || !string.IsNullOrWhiteSpace(item.Name)) continue;
            // Keep the agreed amount and any errors on other fields. An empty posted
            // value would otherwise override the registry name on redisplay.
            draft.Services[i] = item with { Name = name };
            ModelState.Remove($"Services[{i}].Name");
        }
        return name;
    }

    private async Task<IActionResult> DetailCore(int n, bool staff, string? error = null, InquiryUpdate? draft = null,
        int page = 1, string? filter = null)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var inquiry = await db.Set<FurnitureInquiry>().AsNoTracking().SingleOrDefaultAsync(x => x.N == n, Ct);
        if (inquiry == null || !await service.CanReadAsync(inquiry, User, Guest(n), staff, Ct)) return NotFound();
        inquiry.Offers = await db.Set<InquiryOffer>().AsNoTracking().Where(x => x.InquiryN == n).OrderByDescending(x => x.N).ToListAsync(Ct);
        if (staff) inquiry.Events = await db.Set<InquiryEvent>().AsNoTracking().Where(x => x.InquiryN == n).OrderByDescending(x => x.N).ToListAsync(Ct);
        var files = await db.Set<InquiryAttachment>().AsNoTracking().Where(x => x.InquiryN == n).Select(x => new { x.N, x.FileName }).ToListAsync(Ct);
        var canManage = staff && InquiryService.Next(inquiry.Status, "Note", true).HasValue
            && await access.HasPermissionAsync(User, PermissionCatalog.Inquiries.Manage, Ct);
        var canConvert = canManage && InquiryService.Next(inquiry.Status, "Offer", true).HasValue
            && await access.HasPermissionAsync(User, PermissionCatalog.Orders.View, Ct)
            && await access.HasPermissionAsync(User, PermissionCatalog.Orders.Create, Ct)
            && await access.HasPermissionAsync(User, PermissionCatalog.Partners.View, Ct);
        if (canConvert && draft == null) {
            var latest = inquiry.Offers.FirstOrDefault();
            draft = new InquiryUpdate { Version = Convert.ToBase64String(inquiry.RowVersion), Terms = latest?.Terms,
                Description = latest?.Description ?? inquiry.Description, DeliveryAmount = latest?.DeliveryAmount,
                Lines = AgreedOffer.Lines(latest?.LinesJson), Services = AgreedOffer.Services(latest?.ServicesJson) };
            if (latest == null && inquiry.ProductN.HasValue && inquiry.Quantity.HasValue &&
                await InquiryOfferBuilder.SelectionAsync(db, inquiry.ProductN.Value, inquiry.VariantN, inquiry.Quantity.Value, DateTime.UtcNow) is {} initial) {
                initial.Comment = string.Join("\n", new[] { inquiry.Dimensions, inquiry.Materials, inquiry.Description }.Where(x => !string.IsNullOrWhiteSpace(x)));
                draft.Lines.Add(initial);
            }
        }
        var assemblyName = canConvert && draft != null
            ? ApplyAssemblyName(draft, await OrderServiceLines.LoadRegistryAsync(db, Ct))
            : null;
        var choices = canConvert ? await ProductChoices(draft?.ProductSearch) : [];
        var linkedOrder = inquiry.OrderN.HasValue
            ? await db.Orders.Where(o => o.N == inquiry.OrderN).Select(o => new { o.Status, o.UserN }).SingleOrDefaultAsync(Ct)
            : null;
        var model = new InquiryDetails { Inquiry = inquiry, Staff = staff, Error = error,
            Draft = draft ?? new InquiryUpdate { Version = Convert.ToBase64String(inquiry.RowVersion) },
            CanConvert = canConvert, Choices = choices.Take(30).ToList(), AssemblyServiceName = assemblyName,
            LinkedOrderStatus = linkedOrder?.Status,
            CanViewLinkedOrder = !staff && User.Identity?.IsAuthenticated == true &&
                inquiry.CustomerId is string customerId && linkedOrder?.UserN is int ownerN &&
                await service.CustomerOwnsOrderAsync(customerId, ownerN, Ct),
            CanManage = canManage,
            AssignedToMe = staff && inquiry.AssignedStaffId != null && inquiry.AssignedStaffId == User.FindFirstValue(ClaimTypes.NameIdentifier),
            Attachments = files.Select(x => (x.N, x.FileName)).ToList(),
            AccessLink = !staff && inquiry.CustomerId == null && InquiryService.HasGuestAccess(inquiry, Guest(n)) ?
                Url.Action(nameof(Access)) + "#" + Guest(n) : null };
        if (staff)
        {
            if (inquiry.ProductN is int selected)
                model.ImageUrl = (await Services.AdminOrderRead.ImagesAsync(db, [selected], Ct)).GetValueOrDefault(selected);
            return View("Details", model);
        }

        model.Page = Math.Max(1, page);
        model.Filter = CustomerInquiryList.NormalizeFilter(filter);
        (model.SelectedDescription, model.CustomerMessage) = InquiryProductSelection.SplitDescription(inquiry);
        if (inquiry.ProductN is int productN)
        {
            var images = await PublicProductImages.LoadAsync(db, [productN],
                inquiry.VariantN is int variantN ? [variantN] : [], Ct);
            if (images.TryGetValue(productN, out var product))
            {
                var variant = product.GetSelectableVariants().SingleOrDefault(v => v.N == inquiry.VariantN);
                model.ImageUrl = PublicProductImages.Resolve(product, variant, Request.PathBase);
                (model.SwatchImageUrl, model.SwatchColorHex) = Swatch(variant?.Color);
            }
        }
        else model.ImageUrl = LocalImage(await products.GetPublicFabricImageAsync());
        if (inquiry.Status == InquiryStatus.Offered)
            model.ReturnTariffId = await service.CurrentTariffIdAsync(Ct);
        return View("CustomerDetails", model);
    }

    [HttpPost("/inquiries/{n:int}/reply"), ValidateAntiForgeryToken, EnableRateLimiting("Inquiries")]
    public Task<IActionResult> Reply(int n, InquiryUpdate form, int page = 1, string? filter = null) =>
        UpdateCore(n, form, false, page, CustomerInquiryList.NormalizeFilter(filter));
    [HttpPost("/admin/inquiries/{n:int}"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Inquiries.View, PermissionCatalog.Inquiries.Manage)]
    public async Task<IActionResult> Update(int n, InquiryUpdate form)
    {
        if (form.Lines.Count > 30 || form.Services.Count > 20) return BadRequest();
        if (form.Command is "Search" or "AddService" || form.Command.StartsWith("Add:") || form.Command.StartsWith("Remove:") || form.Command.StartsWith("RemoveService:")) {
            if (!await access.HasPermissionAsync(User, PermissionCatalog.Orders.Create, Ct)) return Forbid();
            if (form.Command.StartsWith("Add:")) {
                var parts = form.Command.Split(':');
                if (parts.Length == 3 && int.TryParse(parts[1], out var product) && int.TryParse(parts[2], out var variant) && form.Lines.Count < 30 &&
                    await InquiryOfferBuilder.SelectionAsync(db, product, variant == 0 ? null : variant, 1, DateTime.UtcNow) is {} line) form.Lines.Add(line);
            }
            if (form.Command.StartsWith("Remove:") && int.TryParse(form.Command[7..], out var index) && index >= 0 && index < form.Lines.Count) { form.Lines.RemoveAt(index); ReindexDraft("Lines",index); }
            if (form.Command.StartsWith("RemoveService:") && int.TryParse(form.Command[14..], out var serviceIndex) && serviceIndex >= 0 && serviceIndex < form.Services.Count) { form.Services.RemoveAt(serviceIndex); ReindexDraft("Services",serviceIndex); }
            if (form.Command == "AddService" && form.Services.Count < 20) form.Services.Add(new("", 0));
            // Structural changes need reindexed controls. Raw invalid decimals stay in ModelState on other actions.
            return await DetailCore(n, true, "DraftOnly", form);
        }
        return await UpdateCore(n, form, true);
    }

    private void ReindexDraft(string prefix, int removed)
    {
        var entries=ModelState.Where(p=>p.Key.StartsWith(prefix+"[",StringComparison.Ordinal)).ToArray();
        foreach(var entry in entries)ModelState.Remove(entry.Key);
        foreach(var entry in entries) {
            var end=entry.Key.IndexOf(']');
            if(end<0 || !int.TryParse(entry.Key[(prefix.Length+1)..end],out var index) || index==removed)continue;
            var key=prefix+"["+(index>removed?index-1:index)+entry.Key[end..];
            ModelState.SetModelValue(key,entry.Value!.RawValue,entry.Value.AttemptedValue);
            foreach(var error in entry.Value.Errors)ModelState.TryAddModelError(key,error.ErrorMessage.Length>0?error.ErrorMessage:"Invalid value.");
            if(entry.Value.Errors.Count==0)ModelState[key]!.ValidationState=Microsoft.AspNetCore.Mvc.ModelBinding.ModelValidationState.Valid;
        }
    }

    // Only decision fields are validated; posted draft fields are retained for redisplay.
    [HttpPost("/admin/inquiries/{n:int}/complete"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Inquiries.View, PermissionCatalog.Inquiries.Manage)]
    public async Task<IActionResult> Complete(int n, InquiryUpdate form)
    {
        if (!await db.Set<InquiryOffer>().AnyAsync(o => o.InquiryN == n, Ct)) return BadRequest();
        // Preserve an unsent offer draft for redisplay only; these fields never enter the decision.
        foreach (var name in ModelState.Keys.Concat(Request.Form.Keys).Distinct().Where(k => k is "Price" or "Terms" or "Description" or "DeliveryAmount" || k.StartsWith("Lines[") || k.StartsWith("Services[")).ToArray())
            if (Request.HasFormContentType && Request.Form.TryGetValue(name, out var value))
            {
                ModelState.Remove(name);
                ModelState.SetModelValue(name, value, value.ToString());
                ModelState[name]!.ValidationState = Microsoft.AspNetCore.Mvc.ModelBinding.ModelValidationState.Skipped;
            }
        form.Command = "Complete";
        return await UpdateCore(n, form, true);
    }

    private async Task<IActionResult> UpdateCore(int n, InquiryUpdate form, bool staff, int page = 1, string? filter = null)
    {
        form.N = n;
        if (form.Command is not ("Offer" or "Complete"))
            foreach (var key in ModelState.Keys.Where(k => k.StartsWith("Lines[") || k.StartsWith("Services[") || k == "DeliveryAmount").ToArray()) ModelState.Remove(key);
        if (form.Command is not ("Offer" or "Complete")) {
            ModelState.Remove(nameof(form.Price)); ModelState.Remove(nameof(form.Terms)); ModelState.Remove(nameof(form.Description));
        }
        if (staff) {
            if (string.IsNullOrWhiteSpace(form.Note)) ModelState.AddModelError("Note", "FieldRequired");
            if (form.Command == "Complete" && !form.Agreement) ModelState.AddModelError("Agreement", "Agreement");
            var createsOffer = form.Command == "Offer" || (form.Command == "Complete" && !await db.Set<InquiryOffer>().AnyAsync(o => o.InquiryN == n, Ct));
            if (createsOffer) {
                if (string.IsNullOrWhiteSpace(form.Terms)) ModelState.AddModelError("Terms", "FieldRequired");
                if (string.IsNullOrWhiteSpace(form.Description)) ModelState.AddModelError("Description", "FieldRequired");
                if (form.Lines.Count == 0) ModelState.AddModelError("ProductSearch", "FieldItems");
                for (var i = 0; i < form.Lines.Count; i++) {
                    var line = form.Lines[i]; var key = $"Lines[{i}]";
                    if (line.Quantity is < 1 or > 99) ModelState.AddModelError(key+".Quantity", "FieldQuantity");
                    if (!AgreedOffer.Money(line.UnitPrice)) ModelState.AddModelError(key+".UnitPrice", "FieldPrice");
                    var catalog = await InquiryOfferBuilder.SelectionAsync(db,line.ProductN,line.VariantN,1,DateTime.UtcNow);
                    if (catalog == null) ModelState.AddModelError(key+".Quantity", "FieldInvalid");
                    else if ((catalog.IndividualManufacture || line.IndividualManufacture || catalog.CatalogUnitPrice != line.UnitPrice) && string.IsNullOrWhiteSpace(line.Comment)) ModelState.AddModelError(key+".Comment", "FieldComment");
                    if (line.Comment?.Length > 6000) ModelState.AddModelError(key+".Comment", "FieldInvalid");
                }
                var serviceRegistry = await OrderServiceLines.LoadRegistryAsync(db, Ct);
                ApplyAssemblyName(form, serviceRegistry);
                for (var i = 0; i < form.Services.Count; i++) {
                    var item = form.Services[i];
                    if (item.ServiceRole is not (ServiceProductRoles.Assembly or ServiceProductRoles.Additional)) ModelState.AddModelError($"Services[{i}].ServiceRole", "FieldInvalid");
                    else if (!serviceRegistry.ContainsKey(item.ServiceRole)) ModelState.AddModelError($"Services[{i}].ServiceRole", "ServiceNotConfigured");
                    if (string.IsNullOrWhiteSpace(item.Name)) ModelState.AddModelError($"Services[{i}].Name", "FieldRequired");
                    else if (item.Name.Length > 100 || item.Name.Any(char.IsControl)) ModelState.AddModelError($"Services[{i}].Name", "FieldInvalid");
                    if (!AgreedOffer.Money(item.Amount,true)) ModelState.AddModelError($"Services[{i}].Amount", "FieldInvalid");
                }
                if (form.DeliveryAmount.HasValue && !AgreedOffer.Money(form.DeliveryAmount.Value,true)) ModelState.AddModelError("DeliveryAmount", "FieldInvalid");
            }
        }
        var error = ModelState.IsValid ? await service.UpdateAsync(form, User, Guest(n), staff, Ct) : "Invalid";
        if (error != null) { Response.StatusCode = error == "AccessDenied" ? 404 : 409; return await DetailCore(n, staff, error, form, page, filter); }
        if (staff)
        {
            var inDialog = Request.Headers["X-Algara-Editor"] == "inquiry";
            if (form.Command == "Offer")
            {
                TempData["Success"] = $"Офертата по запитване № {n} е записана.";
                if (!inDialog) return RedirectToAction(nameof(Index));
                Response.Headers.Location = Url.Action(nameof(Index));
                return NoContent();
            }
            if (inDialog)
            {
                // Render the saved version, including the new concurrency token and allowed actions.
                ModelState.Clear();
                return await DetailCore(n, true);
            }
        }
        return staff ? RedirectToAction(nameof(StaffDetails), new { n })
            : RedirectToAction(nameof(Details), new { n, page = page > 1 ? page : (int?)null, filter });
    }

    [HttpGet("/inquiries/{n:int}/files/{id:int}")]
    public Task<IActionResult> Download(int n, int id, [FromQuery] bool preview = false) => FileCore(n, id, false, preview);
    [HttpGet("/admin/inquiries/{n:int}/files/{id:int}"), RequirePermission(PermissionCatalog.Inquiries.View)]
    public Task<IActionResult> StaffDownload(int n, int id) => FileCore(n, id, true);
    private async Task<IActionResult> FileCore(int n, int id, bool staff, bool preview = false)
    {
        var inquiry = await db.Set<FurnitureInquiry>().AsNoTracking().SingleOrDefaultAsync(x => x.N == n, Ct);
        if (inquiry == null || !await service.CanReadAsync(inquiry, User, Guest(n), staff, Ct)) return NotFound();
        var file = await db.Set<InquiryAttachment>().AsNoTracking().SingleOrDefaultAsync(x => x.N == id && x.InquiryN == n, Ct);
        if (file == null) return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        if (preview)
        {
            var contentType = InquiryFiles.PreviewContentType(file);
            if (contentType == null) return NotFound();
            var disposition = new ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(file.FileName);
            Response.GetTypedHeaders().ContentDisposition = disposition;
            Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
            Response.Headers["X-Frame-Options"] = "DENY";
            return File(file.Contents, contentType, enableRangeProcessing: true);
        }
        Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
        return File(file.Contents, "application/octet-stream", file.FileName);
    }

    [HttpGet("/inquiries/access")]
    public IActionResult Access() { Response.Headers["Referrer-Policy"] = "no-referrer"; return View(); }
    [HttpPost("/inquiries/access"), ValidateAntiForgeryToken, EnableRateLimiting("Inquiries")]
    public async Task<IActionResult> Access(string? token)
    {
        if (!AccountEmailRules.TryParse(token, out var id, out _)) return NotFound();
        var inquiry = await db.Set<FurnitureInquiry>().AsNoTracking().SingleOrDefaultAsync(x => x.SubmissionId == id, Ct);
        if (inquiry == null || !InquiryService.HasGuestAccess(inquiry, token)) return NotFound();
        // The customer account remains authoritative for account-owned inquiries.
        if (inquiry.CustomerId != null && User.Identity?.IsAuthenticated != true)
            return Challenge(new Microsoft.AspNetCore.Authentication.AuthenticationProperties {
                RedirectUri = Url.Action(nameof(Details), new { n = inquiry.N }) });
        if (inquiry.CustomerId == null) SetGuest(inquiry.N, token!);
        return RedirectToAction(nameof(Details), new { n = inquiry.N });
    }
}
