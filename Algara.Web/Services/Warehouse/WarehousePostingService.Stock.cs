using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    internal static string[] StockPermissions(WarehouseInput form) => WarehousePermissions.Required(form);

    internal static string StockRequest(WarehouseInput form, string? inventoryVersion, bool fromExcel = true)
    {
        // Keep existing replay keys and distinguish the new manual review from an import.
        var request = inventoryVersion switch
        {
            null => JsonSerializer.SerializeToUtf8Bytes(form),
            _ when fromExcel => JsonSerializer.SerializeToUtf8Bytes(new { form, inventoryVersion }),
            _ => JsonSerializer.SerializeToUtf8Bytes(new { form, inventoryVersion, fromExcel })
        };
        return Convert.ToHexString(SHA256.HashData(request));
    }

    private async Task<Document> PostStockAsync(Posting p, WarehouseInput form, CancellationToken ct,
        string? inventoryVersion = null, bool fromExcel = true)
    {
        if (form.SubmissionId == Guid.Empty || form.Note?.Length > 2000 || form.Lines.Count == 0)
            throw new Rejected("Проверете формуляра и добавете поне един ред.");
        if (form.Operation != "inventory" && form.Lines.Count > 100)
            throw new Rejected("За тази операция се допускат до 100 реда на документ.");

        // A retry after a lost response must not consume a second number or repeat a movement.
        var request = StockRequest(form, inventoryVersion, fromExcel);
        var prior = await db.Documents.Include(d => d.History).SingleOrDefaultAsync(d => d.SubmissionId == form.SubmissionId, ct);
        if (prior != null)
        {
            if (prior.CreatedById != p.ActorId || prior.StoreN != form.StoreN ||
                !prior.History.Any(h => h.Action == "Posted" &&
                    JsonSerializer.Deserialize<PostedDetails>(h.Details!)?.Request == request))
                throw new Rejected(Reused);
            return prior;
        }

        var source = await StoreAsync(form.StoreN, p.Company.N, ct);
        var transfer = form.Operation == "transfer";
        var delivery = form.Operation == "delivery";
        if (form.Operation is "transfer" or "scrap" && form.Lines.Count != 1)
            throw new Rejected("Изберете точно един артикул и вариант за тази операция.");
        if (!transfer && form.SourceDocumentN != null) throw new Rejected("Невалиден документ за обратно прехвърляне.");
        if ((form.Operation is "inventory" or "scrap" || form.SourceDocumentN.HasValue) && string.IsNullOrWhiteSpace(form.Note))
            throw new Rejected("Въведете основание за операцията.");
        if (form.Operation == "inventory")
        {
            if (inventoryVersion != null && !MatchesExcelSnapshot(form, inventoryVersion,
                    await new InventoryExcelService(db).SnapshotAsync(form.StoreN, ct, allowManual: !fromExcel), fromExcel))
                throw new Rejected("Данните са променени. Прегледайте отново преброените количества.");
            return await PostInventoryAsync(p, form, source, request, ct);
        }
        if (form.Operation is "opening" or "delivery" && (form.DocumentDate is not DateOnly date ||
                date < new DateOnly(2000, 1, 1) || date > p.Today))
            throw new Rejected("Проверете датата на документа. Тя не може да е след днес.");

        Partner? partner = null;
        string? reference = null;
        if (delivery)
        {
            if (form.DueOn == null || form.DueOn < form.DocumentDate)
                throw new Rejected("Падежът не може да е преди датата на документа.");
            partner = await db.Partners.Include(s => s.Company).SingleOrDefaultAsync(s =>
                s.N == form.PartnerN && s.IsActive && s.CompanyPartnerN != null && s.CompanyPartnerN != p.Company.N &&
                s.Company!.IsActive && s.Company.CompanyPartnerN == s.CompanyPartnerN &&
                !db.Stores.Any(w => w.N == s.N), ct)
                ?? throw new Rejected("Изберете активна фирма или обект на доставчик.");
            reference = SupplierNumber(form.Number);
            if (reference != null) await CheckReferenceAsync(p.Company.N, partner.N, reference, ct);
        }
        else if (transfer)
        {
            if (form.DestinationStoreN is not int targetN || targetN == source.N)
                throw new Rejected("Изберете различни складове за прехвърлянето.");
            partner = await StoreAsync(targetN, p.Company.N, ct);
        }

        var productIds = form.Lines.Select(x => x.ProductN).Distinct().ToList();
        var products = await ProductsAsync(productIds, ct);
        var positions = await db.StoreStocks.Where(s => productIds.Contains(s.ProductN) &&
            (s.StoreN == source.N || (transfer && s.StoreN == form.DestinationStoreN)))
            .ToDictionaryAsync(s => (s.StoreN, s.ProductN, s.VariantN), ct);
        StoreStock Position(int storeN, WarehouseLineInput line)
        {
            var key = (storeN, line.ProductN, line.VariantN);
            if (!positions.TryGetValue(key, out var stock))
            {
                stock = new StoreStock { StoreN = storeN, ProductN = line.ProductN, VariantN = line.VariantN };
                positions.Add(key, stock);
                db.StoreStocks.Add(stock);
            }
            return stock;
        }

        var stocks = form.Lines.Select(x => Position(source.N, x)).ToList();
        var type = form.Operation switch
        {
            "opening" => DocumentType.Opening, "production" => DocumentType.Production, "delivery" => DocumentType.Receipt,
            "transfer" => DocumentType.Transfer, "scrap" => DocumentType.Scrap,
            _ => throw new Rejected("Изберете складова операция.")
        };
        if (type == DocumentType.Opening && (stocks.Distinct().Count() != stocks.Count || stocks.Any(s => s.N != 0)))
            throw new Rejected("Началното салдо се въвежда само веднъж за всеки артикул и вариант в склада.");

        var outgoing = type is DocumentType.Transfer or DocumentType.Scrap;
        var direction = outgoing ? DocumentDirection.Outgoing : DocumentDirection.Incoming;
        var document = Header(p, form, type, direction, source, partner, form.SubmissionId);
        document.IsSupplierNumber = reference != null;
        document.SourceDocumentN = form.SourceDocumentN;
        WarehouseWithdrawal? withdrawal = null;
        for (var i = 0; i < form.Lines.Count; i++)
        {
            var line = form.Lines[i];
            var stock = stocks[i];
            if (!products.TryGetValue(line.ProductN, out var product))
                throw new Rejected("Изберете активен артикул от каталога. Услуги не се завеждат в склад.");
            var name = ItemName(product, line.VariantN) ?? throw new Rejected("Изберете активен вариант на артикула.");
            if (!string.IsNullOrEmpty(line.Version) &&
                (stock.N == 0 || Convert.ToBase64String(stock.RowVersion) != line.Version))
                throw new Rejected(Stale);
            if (line.OrderItemN.HasValue && type is not (DocumentType.Production or DocumentType.Transfer))
                throw new Rejected("Ред от поръчка може да се посочи само при производство или прехвърляне.");
            if (line.Quantity is < 1 or > 9999)
                throw new Rejected("Проверете количеството. Допускат се цели бройки до 9999.");
            var quantity = line.Quantity;
            if (line.Discount is < 0 or > 100 || decimal.Round(line.Discount, 2) != line.Discount ||
                !delivery && line.Discount != 0)
                throw new Rejected("Проверете отстъпката. При доставка тя е между 0 и 100% с до два знака след запетаята.");
            var price = line.UnitPrice;
            var gross = delivery && (line.UnitPriceIncludesVat ?? form.PricesIncludeVat);
            if (price.HasValue && !ValidUnitPrice(price.Value, gross))
                throw new Rejected("Въведете положителна единична цена в допустимия диапазон.");
            if (outgoing)
            {
                if (quantity > (line.OrderItemN.HasValue ? stock.ReservedQuantity : stock.Quantity - stock.ReservedQuantity))
                    throw new Rejected("Няма достатъчно бройки. Проверете свободната наличност и резервациите в склада.");
                withdrawal = WarehouseValuation.Withdraw(stock, quantity, transfer ? price : null);
                if (withdrawal.Revaluation != 0 && string.IsNullOrWhiteSpace(form.Note))
                    throw new Rejected("Посочете основание за промяната на трансферната цена.");
                price = withdrawal.UnitPrice;
            }
            if (price == null) throw new Rejected("Въведете единична стойност за всяка постъпваща стока.");
            document.Items.Add(new DocumentItem
            {
                ProductN = line.ProductN, VariantN = line.VariantN, OrderItemN = line.OrderItemN,
                Quantity = outgoing ? -quantity : quantity, Name = name, Unit = "бр.", UnitPrice = price.Value,
                VatRate = delivery ? 20m : 0m, Discount = line.Discount,
                UnitPriceIncludesVat = gross
            });
        }

        var orderItems = document.Items.Where(i => i.OrderItemN.HasValue).Select(i => i.OrderItemN!.Value).Distinct().ToArray();
        if (orderItems.Length != 0)
        {
            var orders = await db.OrderItems.Where(i => orderItems.Contains(i.N)).Select(i => i.OrderN).Distinct().ToListAsync(ct);
            if (orders.Count == 1) document.OrderN = orders[0];
        }
        Document? mirror = null;
        if (transfer)
        {
            if (form.SourceDocumentN is int originalN) await CheckReversalAsync(p, document, originalN, ct);
            mirror = Header(p, form, DocumentType.Transfer, DocumentDirection.Incoming, partner!, source, Guid.NewGuid());
            mirror.OrderN = document.OrderN;
            mirror.SourceDocument = document;
            var sent = document.Items.Single();
            mirror.Items.Add(new DocumentItem
            {
                ProductN = sent.ProductN, VariantN = sent.VariantN, OrderItemN = sent.OrderItemN,
                Quantity = sent.Units, Name = sent.Name, Unit = sent.Unit, UnitPrice = sent.UnitPrice,
                SourceDocumentItem = sent
            });
        }

        await AssignNumbersAsync(document, mirror, reference, ct);
        Record(p, document, "Posted", new PostedDetails(request, document.Number, document.IsSupplierNumber));
        db.Documents.Add(document);
        if (mirror != null)
        {
            Record(p, mirror, "TransferReceived", new { mirror.Number, SourceStoreN = source.N, SourceNumber = document.Number });
            db.Documents.Add(mirror);
        }

        var amounts = WarehouseValuation.Calculate(document.Items);
        for (var i = 0; i < document.Items.Count; i++)
        {
            var item = document.Items[i];
            var stock = stocks[i];
            // The sender relinquishes the carrying value. Only the receiver takes the transfer price.
            Move(document.StoreN, stock, item, withdrawal == null ? amounts.NetByLine[i] : -withdrawal.CarryingValue);
            string? error = null;
            if (mirror != null)
            {
                var target = Position(mirror.StoreN, form.Lines[i]);
                Move(mirror.StoreN, target, mirror.Items[i], withdrawal!.TransferValue);
                if (item.OrderItemN.HasValue)
                    error = await WarehouseReservations.MoveAsync(db, stock, target, item.OrderItemN.Value,
                        item.Units, p.ActorId, p.Now, ct);
            }
            else if (item.OrderItemN.HasValue)
                error = await WarehouseReservations.ReserveAsync(db, stock, item.OrderItemN.Value,
                    item.Units, p.ActorId, p.Now, ct);
            if (error != null) throw new Rejected(error);
        }
        return document;
    }

    private sealed record PostedDetails(string Request, string Number, bool IsSupplierNumber);

    public static bool ValidUnitPrice(decimal price, bool gross) =>
        price >= 0.01m && price <= (gross ? 1199999.99m : 999999.99m) && decimal.Round(price, 6) == price;

    private static void Move(int storeN, StoreStock stock, DocumentItem item, decimal value)
    {
        if (item.Quantity == 0 || item.IsService || item.ValueOnly || item.OriginalItemN.HasValue ||
            storeN != stock.StoreN || item.ProductN != stock.ProductN || item.VariantN != stock.VariantN ||
            value != 0m && Math.Sign(value) != Math.Sign(item.Quantity))
            throw new Rejected(Stale);
        if ((long)stock.Quantity + item.Quantity > 1_000_000)
            throw new Rejected("Наличността на артикул в един склад не може да надвишава 1 000 000 броя.");
        if (stock.Quantity + item.Quantity < 0 || stock.StockValue + value < 0m)
            throw new Rejected(Stale);
        item.StockValue = value;
        item.CostPrice = decimal.Round(Math.Abs(value) / item.Units, 6, MidpointRounding.AwayFromZero);
        stock.Quantity += item.Quantity;
        stock.StockValue += value;
    }

    private Task<Dictionary<int, Product>> ProductsAsync(List<int> productIds, CancellationToken ct) =>
        db.Products.AsNoTracking().AsSplitQuery()
            .Include(x => x.Variants).ThenInclude(v => v.Color).ThenInclude(c => c.Fabric)
            .Include(x => x.FabricSurcharges)
            .Where(x => productIds.Contains(x.N) && x.IsActive && !x.IsService)
            .ToDictionaryAsync(x => x.N, ct);

    private static string? ItemName(Product product, int? variantN)
    {
        if (product.OptionKind == ProductOptionKind.None && variantN == null) return product.Name;
        var variant = product.Variants.SingleOrDefault(v => v.N == variantN);
        if (!product.IsSelectableVariant(variant)) return null;
        var color = variant!.Color;
        return string.Join(" · ", new[] { product.Name, color.Fabric?.Name, color.Name }.Where(n => !string.IsNullOrWhiteSpace(n)));
    }

    private async Task<Partner> StoreAsync(int storeN, int companyN, CancellationToken ct) =>
        await db.Stores.Where(s => s.N == storeN && s.N != companyN && s.Partner.IsActive &&
            s.Partner.CompanyPartnerN == companyN).Select(s => s.Partner).SingleOrDefaultAsync(ct)
        ?? throw new Rejected("Изберете активен склад на собствената фирма.");

    private async Task CheckReversalAsync(Posting p, Document reverse, int originalN, CancellationToken ct)
    {
        var original = await db.Documents.Include(d => d.Items).SingleOrDefaultAsync(d =>
            d.DocumentTypeN == DocumentType.Transfer && d.Direction == DocumentDirection.Outgoing &&
            d.N == originalN && d.SourceDocumentN == null &&
            d.StoreN == reverse.PartnerN && d.PartnerN == reverse.StoreN, ct);
        var line = reverse.Items.Single();
        if (original?.Items.Count != 1 ||
            !await db.Documents.AnyAsync(d => d.SourceDocumentN == originalN && d.DocumentTypeN == DocumentType.Transfer &&
                d.Direction == DocumentDirection.Incoming && d.StoreN == reverse.StoreN && d.PartnerN == reverse.PartnerN, ct) ||
            await db.Documents.AnyAsync(d => d.SourceDocumentN == originalN && d.DocumentTypeN == DocumentType.Transfer &&
                d.Direction == DocumentDirection.Outgoing, ct))
            throw new Rejected("Изберете завършено прехвърляне без вече записана обратна операция.");
        var sent = original.Items.Single();
        if (sent.ProductN != line.ProductN || sent.VariantN != line.VariantN || sent.OrderItemN != line.OrderItemN ||
            sent.Quantity != line.Quantity)
            throw new Rejected("Обратното прехвърляне трябва да съвпада с първоначалния ред.");
        line.SourceDocumentItemN = sent.N;
        Record(p, original, "TransferReversed", new { reverse.SubmissionId, reverse.Note });
    }

    private async Task AssignNumbersAsync(Document document, Document? mirror, string? reference, CancellationToken ct)
    {
        try
        {
            if (mirror == null)
                document.Number = await numbers.AllocateDocumentAsync(document.StoreN, document.DocumentTypeN, document.Direction, reference, ct);
            else (document.Number, mirror.Number) = await numbers.AllocateTransferAsync(document.StoreN, mirror.StoreN, ct);
        }
        catch (InvalidOperationException)
        {
            throw new Rejected("Не може да се вземе номер. Проверете вида на документа и складовите броячи.");
        }
    }

    private static Document Header(Posting p, WarehouseInput form, int type, DocumentDirection direction, Partner store, Partner? partner, Guid id)
    {
        var delivery = type == DocumentType.Receipt && direction == DocumentDirection.Incoming;
        var date = delivery || type == DocumentType.Opening ? form.DocumentDate!.Value : p.Today;
        return new Document
        {
            StoreN = store.N, PartnerN = partner?.N, DocumentTypeN = type, SubmissionId = id,
            Direction = direction,
            PostedOn = type == DocumentType.Opening ? date : p.Today, DocumentDate = date, DueOn = delivery ? form.DueOn : null,
            Note = form.Note?.Trim(), PricesIncludeVat = delivery && form.PricesIncludeVat,
            CreatedById = p.ActorId, CreatedByName = p.ActorName, CreatedAtUtc = p.Now,
            IssuerSnapshot = Snapshot(p.Company, store), PartnerSnapshot = partner == null ? null : Snapshot(partner.Company ?? partner, partner)
        };
    }

    internal static string Snapshot(Partner company, Partner site) => JsonSerializer.Serialize(new
    {
        company.N, company.SiteName, company.CountryCode, company.RegistrationType, company.RegistrationNumber,
        company.VatNumber, company.City, company.Address,
        Site = new { site.N, site.Code, site.SiteName, site.City, site.Address }
    });
}
