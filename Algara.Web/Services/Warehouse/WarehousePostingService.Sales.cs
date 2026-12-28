using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    private sealed record Draft(Document Document, Order Order, PaymentMethod? Method = null, Document? Source = null)
    {
        public LateReceiptPlan? Late { get; init; }
        public List<HandoverStock> Stock { get; } = [];
        public List<long>? PaymentIds { get; init; }
        public InvoicePreview? PairedInvoice { get; init; }
        public SalesReportData? SingleReport { get; init; }
        public CreditNotePreview? PairedNote { get; init; }
        public decimal Credited => Order.CreditedAmount + (Source == null ? 0 : Document.TotalAmount);
        public string Fingerprint(SaleInput input) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            input, Late, PaymentIds, Stock, Order.RowVersion, OrderPartner = Order.PartnerSnapshot, Document.IssuerSnapshot, Document.PartnerSnapshot,
            Document.DocumentDate, Document.TotalAmount, Document.PaidAtIssue, Document.DueAtIssue,
            Document.DepositAtIssue, Document.DueOn, Document.PayType, Document.PaymentMethod,
            Document.PartnerN, Method = Method?.Name, Source = Source?.Number, PairedNote,
            Invoice = PairedInvoice == null ? null : InvoiceIssuance.Fingerprint(PairedInvoice),
            Report = SingleReport?.Version,
            Lines = Document.Items.Select(i => new { i.Name, i.Specification, i.Sku, i.ProductN, i.VariantN,
                i.Quantity, i.UnitPrice, i.Discount, i.IsService, i.OrderItemN, i.SourceDocumentItemN })
        })));
    }

    public static string SalePermission(SaleInput input) => input.SourceDocumentN.HasValue
        ? PermissionCatalog.Sales.Correct : PermissionCatalog.Sales.Handover;

    public static string[] SalePermissions(SaleInput input)
    {
        var required = new List<string> { SalePermission(input) };
        if (input.SourceDocumentN == null && input.OrderN == null) required.Add(PermissionCatalog.Orders.Create);
        if (input.IssueInvoice) required.Add(PermissionCatalog.Sales.Issue);
        if (RecordsPayment(input)) required.Add(PermissionCatalog.Payments.Record);
        return required.ToArray();
    }

    public static bool RecordsPayment(SaleInput input) =>
        input.SourceDocumentN == null && input.OrderN == null && input.Payment != "none";

    public async Task<(SalesDocumentPage? Page, string? Fingerprint, string? Error)> PreviewAsync(
        SaleInput input, CancellationToken ct)
    {
        try
        {
            var company = await new SalesQueries(db, clock).CompanyAsync(ct);
            if (company == null || company.N != input.CompanyN) throw new Rejected(Stale);
            var draft = await PrepareSaleAsync(input, company, clock.GetUtcNow().UtcDateTime, ct);
            var d = draft.Document;
            var page = SalesQueries.Describe(d, d.PaidAtIssue, d.DueAtIssue, draft.Credited, draft.Source?.Number, draft.Order.DebitedAmount);
            page.Stock = draft.Stock;
            page.PairedNote = draft.PairedNote;
            page.PairedInvoice = draft.PairedInvoice;
            page.SingleReport = draft.SingleReport;
            return (page, draft.Fingerprint(input), null);
        }
        catch (Rejected e) { return (null, null, e.Message); }
    }

    public Task<(int DocumentN, string? Error)> IssueAsync(SaleInput input, string fingerprint,
        ClaimsPrincipal actor, CancellationToken ct, bool noExternalAdvance = false, bool confirmZero = false) =>
        WriteAsync(input.CompanyN, actor, ct, async p =>
        {
            var existing = await db.Documents.Include(d => d.History)
                .SingleOrDefaultAsync(d => d.SubmissionId == input.SubmissionId, ct);
            if (existing != null)
            {
                if (existing.IsCancelled || existing.Direction != DocumentDirection.Outgoing || existing.CreatedById != p.ActorId || existing.StoreN != input.StoreN ||
                    !existing.History.Any(h => h.Action == "Issued" &&
                        JsonSerializer.Deserialize<PostedDetails>(h.Details!)?.Request == fingerprint))
                    throw new Rejected(Reused);
                return existing;
            }
            var draft = await PrepareSaleAsync(input, p.Company, p.Now, ct);
            if (draft.Document.DocumentDate != p.Today || draft.Fingerprint(input) != fingerprint) throw new Rejected(Stale);
            if (draft.PairedInvoice is { } invoice)
            {
                invoice = invoice with { NoExternalAdvance = invoice.NeedsAdvanceCheck && noExternalAdvance };
                if (InvoiceIssuance.BlockReason(invoice) is { } reason) throw new Rejected(reason);
                if (invoice.Totals.Total == 0 && !confirmZero)
                    throw new Rejected("Потвърдете издаването на крайна фактура с нулева стойност.");
                draft = draft with { PairedInvoice = invoice };
            }
            var (d, order, method, source) = draft;
            d.CreatedAtUtc = p.Now;
            d.CreatedById = p.ActorId;
            d.CreatedByName = p.ActorName;
            if (draft.Late is { } late)
            {
                if (!await p.Access.HasPermissionAsync(actor, PermissionCatalog.Orders.View, ct))
                    throw new Authorization.StaffPermissionRevokedException();
                if (late.Kind == LateIssue.Reserved)
                {
                    var current = await db.Orders.Include(o => o.OrderItems).SingleAsync(o => o.N == order.N, ct);
                    await WarehouseReservations.ReleaseOrderAsync(db, current, p.ActorId, p.Now, ct);
                    current.RecordUpdate(p.ActorId, p.Now);
                    WithdrawSale(d);
                }
            }
            else if (source != null)
            {
                await ApplyCreditAsync(draft, p, ct);
            }
            else
            {
                if (input.OrderN == null)
                {
                    order.CreateById = p.ActorId;
                    order.CreatedByStaffId = p.ActorId;
                    order.CreatedAt = p.Now;
                    order.ConfirmedAtUtc = p.Now;
                    db.Orders.Add(order);
                    // The order trigger generates the totals and the line keys. Nothing commits here.
                    await db.SaveChangesAsync(ct);
                    if (order.TotalAmount != d.TotalAmount) throw new Rejected(Stale);
                    d.OrderN = order.N;
                    foreach (var (line, row) in d.Items.Zip(order.OrderItems)) line.OrderItemN = row.N;
                }
                else if (lifecycle == null || !await lifecycle.ApplyAsync(p.Identity, true, order.N, input.Status,
                    input.Version, actor, ct, input.Waybill, paymentException: input.PaymentException,
                    deliveredOn: input.Status == OrderStatus.Delivered ? p.Today : null))
                    throw new Rejected("Проверете готовността, плащанията и условията за предаване на поръчката.");
                WithdrawSale(d);
            }
            await AssignNumbersAsync(d, null, null, ct);
            Record(p, d, "Issued", new PostedDetails(fingerprint, d.Number, false));
            db.Documents.Add(d);
            if (draft.PairedNote is { } note)
                await AddCreditNoteAsync(note, input.SubmissionId, p, ct, d);
            if (input.IssueInvoice)
                await AddSaleCompanionAsync(draft, p, ct);
            if (source == null && input.OrderN == null && method != null)
            {
                // The receipt key and payment are created under the same posting lock and transaction.
                if (!input.IssueInvoice) await SaveAndVerifyDocumentsAsync(ct);
                db.OrderPayments.Add(new OrderPayment
                {
                    OrderN = order.N, SettlementDocumentN = d.N,
                    SubmissionId = input.SubmissionId, Kind = PaymentEntryKind.Receipt, Amount = d.PaidAtIssue,
                    MethodN = method.N, MethodName = method.Name, PaidOn = p.Today, RecordedAtUtc = p.Now,
                    ActorId = p.ActorId, ActorName = p.ActorName, Location = "Магазин"
                });
            }
            db.Set<OrderEvent>().Add(new OrderEvent
            {
                OrderN = order.N, OccurredAtUtc = p.Now, ActorId = p.ActorId,
                Status = input.OrderN.HasValue ? input.Status : order.Status,
                Action = draft.Late != null ? "LateReceiptIssued" : source != null ? "CreditIssued" : input.OrderN == null ? "DirectSale" : "ReceiptIssued",
                Details = JsonSerializer.Serialize(new { d.StoreN, d.Number, d.TotalAmount, d.SubmissionId, d.PaidAtIssue,
                    Method = method?.Name, Source = source?.Number, input.ValueOnly, d.HandoverOn,
                    Stock = draft.Late?.Kind.ToString(), draft.PaymentIds })
            });
            return d;
        }, SalePermissions(input));

    private async Task<Draft> PrepareSaleAsync(SaleInput input, Partner company, DateTime now, CancellationToken ct)
    {
        if (input.IssueInvoice && input.SourceDocumentN.HasValue ||
            input.SourceInvoiceN.HasValue && !input.IssueCreditNote ||
            input.IssueCreditNote && !input.SourceDocumentN.HasValue ||
            input.SubmissionId == Guid.Empty || input.CompanyN != company.N || input.Note?.Length > 1000 ||
            input.PaymentException?.Length > 1000 || input.Lines.Count > 100 || input.Waybill?.Length > 100 ||
            input.Waybill?.Any(char.IsControl) == true || input.OrderN.HasValue && input.SourceDocumentN.HasValue)
            throw new Rejected("Проверете данните за разписката.");
        if (await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N)
            throw new Rejected("Преди издаване завършете сверяването и включете складовите наличности.");
        var mode = await OrderDocumentModes.GetAsync(db, ct);
        if (mode == OrderDocumentMode.OrdersOnly) throw new Rejected(OrderDocumentModes.StockDisabled);
        if ((input.IssueInvoice || input.IssueCreditNote) && mode != OrderDocumentMode.Accounting)
            throw new Rejected(OrderDocumentModes.AccountingDisabled);
        var site = await StoreAsync(input.StoreN, company.N, ct);
        var today = PaymentRules.Today(clock);
        var doc = new Document
        {
            DocumentTypeN = input.SourceDocumentN == null ? DocumentType.Receipt : DocumentType.Credit,
            StoreN = input.StoreN, Direction = DocumentDirection.Outgoing, PricesIncludeVat = true, Note = input.Note?.Trim(),
            CreatedAtUtc = now, DocumentDate = today, PostedOn = today, SubmissionId = input.SubmissionId,
            IssuerSnapshot = Snapshot(company, site), SourceDocumentN = input.SourceDocumentN, OrderN = input.OrderN
        };
        if (doc.DocumentTypeN == DocumentType.Receipt)
        {
            var expected = await db.PaymentMethods.Where(m => m.N == input.PayType && m.IsActive)
                .Select(m => new { m.N, m.Name }).SingleOrDefaultAsync(ct)
                ?? throw new Rejected("Изберете активен очакван начин на плащане за стоковата разписка.");
            doc.PayType = expected.N;
            doc.PaymentMethod = expected.Name;
        }
        Draft draft;
        if (input.SourceDocumentN != null) draft = await CreditAsync(input, doc, ct);
        else if (input.OrderN != null) draft = await FromOrderAsync(input, doc, ct);
        else draft = await DirectAsync(input, doc, now, ct);
        var order = draft.Order;
        foreach (var item in doc.Items) item.Document = doc;
        var amounts = WarehouseValuation.Calculate(doc.Items);
        doc.TotalAmount = amounts.Total;
        doc.NetAmount = amounts.Net;
        doc.VatAmount = amounts.Vat;
        if (doc.Items.Count == 0 || draft.Source == null && doc.TotalAmount != order.TotalAmount ||
            doc.Items.Any(i => i.Name.Length > 800 ||
                (draft.Source == null && !i.IsService ? i.Quantity >= 0 : i.Quantity <= 0)))
            throw new Rejected("Стойността или редовете не съвпадат с поръчката. Проверете и услугите.");
        if (order.N > 0) doc.PaidAtIssue = await db.OrderPayments.Where(p => p.OrderN == order.N).SumAsync(p => p.Amount, ct);
        doc.DepositAtIssue = SaleRules.DepositPaid(order, doc.PaidAtIssue);
        doc.DueAtIssue = order.TotalAmount + order.DebitedAmount - draft.Credited - doc.PaidAtIssue;
        if (draft.Source == null)
        {
            if (draft.Late == null || draft.Late.Kind == LateIssue.Reserved)
                await CheckStockCoreAsync(db, doc, company.N, now, ct, preview: input.OrderN.HasValue ? draft.Stock : null);
            if (input.IssueInvoice)
                draft = await PrepareCompanionAsync(draft, company, input.InvoiceMethodN, ct);
        }
        else if (input.IssueCreditNote)
        {
            var queries = new SalesQueries(db, clock);
            if (input.SourceInvoiceN is int invoiceN)
            {
                var source = await queries.CreditInvoiceSourceAsync(false, invoiceN, ct, input.SourceDocumentN);
                if (source == null || source.ReceiptN != doc.SourceDocumentN || doc.TotalAmount > source.Available)
                    throw new Rejected("Проверете фактурата и оставащата сума за кредитиране.");
            }
            var (note, error) = await queries.CreditNoteAsync(null, null, ct, doc);
            if (note != null && input.SourceInvoiceN.HasValue && note.SourceInvoiceN != input.SourceInvoiceN)
                throw new Rejected(Stale);
            draft = draft with { PairedNote = note ?? throw new Rejected(error ?? Stale) };
        }
        return draft;
    }

    private async Task<Draft> FromOrderAsync(SaleInput input, Document doc, CancellationToken ct)
    {
        // A legacy order may not yet have frozen payment terms. Prepare a detached copy
        // so the lifecycle still records the actual terms and status change at issuance.
        var order = await db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == input.OrderN, ct);
        if (order == null || order.Status is not (OrderStatus.Confirmed or OrderStatus.Delivered or OrderStatus.Shipped) ||
            Convert.ToBase64String(order.RowVersion) != input.Version ||
            input.Status is not (OrderStatus.Delivered or OrderStatus.Shipped) ||
            await db.ActiveDocuments.AnyAsync(d => d.OrderN == order.N &&
                d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing, ct))
            throw new Rejected("Проверете статуса, версията и издадените разписки по поръчката.");
        LateReceiptPlan? late = null;
        if (order.Status != OrderStatus.Confirmed)
        {
            if (input.Status != order.Status || input.IssueInvoice || !string.IsNullOrWhiteSpace(input.PaymentException) ||
                !string.IsNullOrWhiteSpace(input.Waybill) && input.Waybill != order.WaybillNumber)
                throw new Rejected("Последващата разписка запазва статуса и условията на предаване. Издайте я отделно.");
            var proof = await LateReceiptPlan.ReadAsync(db, order, input.CompanyN, doc.DocumentDate, ct);
            late = proof.Plan ?? throw new Rejected(proof.Error!);
            if (late.StoreN.HasValue && late.StoreN != input.StoreN)
                throw new Rejected("Изберете склада на първоначалното изписване или резервиране.");
        }
        else if (await db.ActiveDocuments.AnyAsync(d => d.OrderN == order.N && d.DocumentTypeN == DocumentType.OrderIssue, ct))
            throw new Rejected(LateReceiptPlan.Unclear);
        if (OrderLifecycleService.WaitingForManufacture(order))
            throw new Rejected("Първо отбележете готовността на индивидуалните изделия.");
        var queries = new SalesQueries(db, clock);
        var canChoose = await queries.CanChooseBuyerAsync(order, ct);
        if (!canChoose && input.PartnerN.HasValue && input.PartnerN != order.PartnerN)
            throw new Rejected("Получателят трябва да съвпада с фирмата или обекта по поръчката.");
        await SetSaleBuyerAsync(doc, input.CompanyN, canChoose ? input.PartnerN : order.PartnerN, ct);
        doc.Items.AddRange(order.OrderItems.OrderBy(i => i.N).Select(AgreedItem));
        if (late != null)
        {
            late.Apply(doc);
            doc.DueOn = order.PaymentDueOn;
            return new(doc, order)
            {
                Late = late,
                PaymentIds = await db.OrderPayments.Where(p => p.OrderN == order.N).OrderBy(p => p.N).Select(p => p.N).ToListAsync(ct)
            };
        }
        if (input.Status == OrderStatus.Delivered)
        {
            if (order.DepositPercent == null) await PaymentRules.InitializeAsync(db, order, ct);
            if (!order.DeferredPaymentDays.HasValue)
            {
                var terms = await PaymentRules.PartnerAsync(db, order, ct);
                order.DeferredPaymentDays = terms?.DeferredPaymentDays ?? 0;
                order.DepositExempt = terms?.DepositExempt ?? false;
            }
            doc.DueOn = doc.DocumentDate.AddDays(order.DeferredPaymentDays.Value);
        }
        return new(doc, order);
    }

    internal static DocumentItem AgreedItem(OrderItem row)
    {
        var item = ReceiptItem(row);
        // Retain an exact discount only if it reproduces the agreed unit price.
        if (row.CatalogUnitPrice is decimal gross && gross > row.UnitPrice && row.UnitPrice >= 0)
        {
            var discount = decimal.Round(100m * (gross - row.UnitPrice) / gross, 2, MidpointRounding.AwayFromZero);
            if (decimal.Round(gross * (100m - discount) / 100m, 2, MidpointRounding.AwayFromZero) == row.UnitPrice)
            {
                item.UnitPrice = gross;
                item.Discount = discount;
            }
        }
        return item;
    }

    private static DocumentItem ReceiptItem(OrderItem row) => new()
    {
        OrderItemN = row.N == 0 ? null : row.N, ProductN = row.ProductN, VariantN = row.VariantN,
        IsService = row.IsService, Quantity = row.IsService ? row.Quantity : -row.Quantity, Unit = "бр.", UnitPrice = row.UnitPrice,
        Sku = row.Sku, Specification = row.ExecutionComment, UnitPriceIncludesVat = true, VatRate = 20,
        Name = string.Join(" · ", new[] { row.ProductName ?? $"Артикул №{row.ProductN}", row.VariantName }
            .Where(s => !string.IsNullOrWhiteSpace(s)))
    };

    private Task CheckStockAsync(Document doc, int companyN, DateTime now, CancellationToken ct,
        Dictionary<(int Product, int? Variant), int>? availability = null) =>
        CheckStockCoreAsync(db, doc, companyN, now, ct, availability);

    internal static async Task CheckStockCoreAsync(ShopDbContext db, Document doc, int companyN, DateTime now, CancellationToken ct,
        Dictionary<(int Product, int? Variant), int>? availability = null, List<HandoverStock>? preview = null)
    {
        var goods = doc.Items.Where(i => !i.IsService).ToList();
        var ids = goods.Select(i => i.ProductN).Distinct().ToArray();
        var positions = await db.StoreStocks.Where(s => s.StoreN == doc.StoreN && ids.Contains(s.ProductN))
            .ToDictionaryAsync(s => (s.ProductN, s.VariantN), ct);
        var holds = doc.OrderN == null ? [] : await db.StoreReservations.Include(r => r.StoreStock)
            .Where(r => r.OrderItem.OrderN == doc.OrderN).ToListAsync(ct);
        if (holds.Any(r => r.StoreStock.StoreN != doc.StoreN || !goods.Any(i => i.OrderItemN == r.OrderItemN &&
            i.ProductN == r.StoreStock.ProductN && i.VariantN == r.StoreStock.VariantN && i.Units >= r.Quantity)))
            throw new Rejected("Първо прехвърлете всички запазени бройки в склада на предаване.");
        var included = await db.Stores.AnyAsync(s => s.N == doc.StoreN && s.IncludeInAvailability, ct);
        var free = included ? await WarehouseAvailability.FreeAsync(db, companyN, ids, now, ct) : null;
        if (availability != null)
            foreach (var (key, stock) in positions)
                availability[key] = Math.Max(0, Math.Min(stock.Quantity - stock.ReservedQuantity,
                    free?.GetValueOrDefault(key) ?? int.MaxValue));
        foreach (var group in goods.GroupBy(i => (i.ProductN, i.VariantN)))
        {
            if (!positions.TryGetValue(group.Key, out var stock) ||
                !SaleRules.CanSell(stock.Quantity, stock.ReservedQuantity,
                    holds.Where(r => r.StoreStockN == stock.N).Sum(r => r.Quantity),
                    free?.GetValueOrDefault(group.Key) ?? int.MaxValue, group.Sum(i => (long)i.Units)))
                throw new Rejected($"Няма достатъчна наличност в избрания склад за „{group.First().Name}“. Проверете резервациите.");
            preview?.Add(new(group.First().Name, stock.Quantity, stock.ReservedQuantity,
                holds.Where(r => r.StoreStockN == stock.N).Sum(r => r.Quantity), group.Sum(i => i.Units)));
        }
    }

    private void WithdrawSale(Document doc) => WithdrawSale(db, doc);

    internal static void WithdrawSale(ShopDbContext db, Document doc)
    {
        // CheckStockAsync tracked these exact rows under the posting transaction. By now
        // the lifecycle has released only this order's holds, including transferred units.
        var positions = db.StoreStocks.Local.ToDictionary(s => (s.StoreN, s.ProductN, s.VariantN));
        foreach (var item in doc.Items.Where(i => !i.IsService))
        {
            var stock = positions[(doc.StoreN, item.ProductN, item.VariantN)];
            if (item.Quantity >= 0 || stock.Quantity - stock.ReservedQuantity < item.Units) throw new Rejected(Stale);
            var basis = WarehouseValuation.Withdraw(stock, item.Units, null);
            Move(doc.StoreN, stock, item, -basis.CarryingValue);
        }
    }
}
