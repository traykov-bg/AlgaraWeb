using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class InvoiceIssuanceTests
{
    private static readonly DateOnly SaleDate = new(2026, 12, 21);

    private static InvoicePreview Draft(decimal deposit = 0, bool recipient = true, string? registration = "123456789",
        string? address = "ул. Пример 7", string? issuerVat = "BG111222333", long? lastNumber = 100,
        decimal reduction = 60, int days = 1, string? paymentMethod = "В брой")
    {
        static DocumentItem Line(int id, string name, decimal amount) => new()
        {
            N = id, ProductN = id + 50, Name = name, UnitPrice = amount, Quantity = -1,
            Unit = "бр.", VatRate = 20, UnitPriceIncludesVat = true, Sku = "A-" + id
        };
        var credit = Line(4, "Маса", reduction);
        credit.SourceDocumentItemN = 2;
        credit.ValueOnly = true;
        credit.Quantity = 1;
        return new InvoicePreview
        {
            CompanyN = 4, Issuer = new("Доставчик", "EIK", "111222333", issuerVat, "Варна", "ул. Изгрев 1"),
            RecipientN = recipient ? 12 : null, BillingPartnerN = recipient ? 9 : null,
            Recipient = recipient ? new("Клиент", "EIK", registration, null, "Пловдив", address) : null,
            Store = "Магазин", Receipt = new(40, 1024, "2", SaleDate, deposit), CreditNumbers = ["3"],
            InvoiceDate = SaleDate.AddDays(days), LastNumber = lastNumber, MethodN = 1, PaymentMethod = paymentMethod,
            Totals = InvoiceDraftTotals.Calculate([Line(1, "Лампа", 320), Line(2, "Маса", 650), Line(3, "Кресло", 199.49m)], [credit])
        };
    }

    [Fact]
    public void CapturesCreditedSaleOnceWithTheBillingCompanyAndTheSourceIds()
    {
        var draft = Draft();
        Assert.Null(InvoiceIssuance.BlockReason(draft));
        var requestId = Guid.NewGuid();
        var invoice = InvoiceIssuance.Create(draft, requestId, "0000000101", "staff", "Ива", DateTime.UnixEpoch);
        Assert.Equal((924.58m, 184.91m, 1109.49m), (invoice.NetAmount, invoice.VatAmount, invoice.TotalAmount));
        Assert.Equal(590m, invoice.Items.Single(l => l.DocumentItemN == 2).TotalAmount);
        Assert.All(invoice.Items, item => Assert.Equal(1, item.Quantity));
        Assert.Equal(9, invoice.PartnerN);
        Assert.Equal(InvoiceNumber.Issued, invoice.InvoiceNumberN);
        Assert.Equal(InvoiceType.Sale, invoice.InvoiceTypeN);
        Assert.Equal(requestId, invoice.SubmissionId);
        Assert.Equal(SaleDate, invoice.TaxDate);
        Assert.Equal(SaleDate.AddDays(1), invoice.InvoiceDate);
        var source = Assert.Single(invoice.Receipts);
        Assert.Equal((40, 1024, "2"), (source.DocumentN, source.OrderN, source.Number));
        Assert.Equal("Issued", Assert.Single(invoice.History).Action);
    }

    [Fact]
    public void JointDraftKeepsIdenticalUnsavedLinesSeparateUntilReceiptKeysAreAssigned()
    {
        DocumentItem NewLine(bool service = false) => new()
        {
            ProductN = service ? 22 : 14, Name = service ? "Доставка" : "Маса",
            IsService = service, UnitPrice = service ? 0 : 190.05m, Discount = service ? 0 : 10,
            UnitPriceIncludesVat = true, VatRate = 20, Quantity = service ? 1 : -1
        };
        var rows = new[] { NewLine(), NewLine(), NewLine(true) };
        var draft = Draft(days: 0) with
        {
            Receipt = new(0, 0, "", SaleDate, 0), CreditNumbers = [],
            Totals = InvoiceDraftTotals.Calculate(rows, [])
        };
        Assert.Null(InvoiceIssuance.BlockReason(draft));
        Assert.Equal(342.10m, draft.Totals.Total);
        Assert.Equal([171.05m, 171.05m, 0m], draft.Totals.Lines.Select(l => l.Total));
        Assert.Equal(WarehouseValuation.Calculate(rows.Select(l => new DocumentItem
        {
            UnitPrice = l.SaleLineTotal, Quantity = 1, UnitPriceIncludesVat = true, VatRate = 20
        }).ToList()).NetByLine, draft.Totals.Lines.Select(l => l.Net));
        var digest = InvoiceIssuance.Fingerprint(draft);
        Assert.NotEqual(digest, InvoiceIssuance.Fingerprint(draft with { RecipientN = 35 }));
        Assert.NotEqual(digest, InvoiceIssuance.Fingerprint(draft with { MethodN = 2 }));
        for (var i = 0; i < rows.Length; i++)
        {
            Assert.Same(rows[i], draft.Totals.Lines[i].Item);
            rows[i].N = 100 + i;
        }
        var bound = draft with { Receipt = new(35, 40, "325", SaleDate, 0) };
        var saved = InvoiceIssuance.Create(bound, Guid.NewGuid(), "0000000105", "user", "Ива", DateTime.UnixEpoch);
        Assert.Equal([100, 101, 102], saved.Items.Select(i => i.DocumentItemN));
        var copy = InvoiceIssuance.Read(saved);
        Assert.Equal(bound.Receipt, copy.Receipt);
        Assert.Equal(342.10m, copy.Totals.Total);
        Assert.True(copy.Totals.Lines.Last().Item.IsService);
    }

    [Fact]
    public void PreviewCanRequestAdvanceVerificationWithoutSkippingOtherIssueRules()
    {
        var draft = Draft(deposit: 360);
        Assert.True(draft.NeedsAdvanceCheck);
        Assert.Null(InvoiceIssuance.BlockReason(draft, reviewingAdvance: true));
        Assert.NotNull(InvoiceIssuance.BlockReason(draft));
        Assert.NotNull(InvoiceIssuance.BlockReason(draft with { Recipient = null }, reviewingAdvance: true));
        Assert.NotNull(InvoiceIssuance.BlockReason(draft with { Conflict = "Аванс" }, reviewingAdvance: true));
        Assert.Null(InvoiceIssuance.BlockReason(draft with { NoExternalAdvance = true }));
    }

    [Fact]
    public void ReprintUsesOnlyTheFrozenDocumentValues()
    {
        var draft = Draft();
        var invoice = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000101", "staff", "Ива", DateTime.UnixEpoch);
        draft.Totals.Lines[0].Item.Name = "Сменено име";
        draft.CreditNumbers[0] = "99";
        invoice.Items.Reverse();
        var copy = InvoiceIssuance.Read(invoice);
        Assert.Equal("0000000101", copy.Number);
        Assert.Equal("Ива", copy.IssuedBy);
        Assert.Equal("Лампа", copy.Totals.Lines[0].Item.Name);
        Assert.Equal("3", Assert.Single(copy.CreditNumbers));
        Assert.Equal("В брой", copy.PaymentMethod);
        Assert.Equal(draft.Totals.Lines[1].UnitNet, copy.Totals.Lines[1].UnitNet);
        Assert.Equal(draft.Receipt, copy.Receipt);
        Assert.Equal(draft.Recipient, copy.Recipient);
        Assert.Equal(draft.Issuer, copy.Issuer);
        Assert.Null(copy.IssueToken);
        Assert.NotNull(InvoiceIssuance.BlockReason(copy));
    }

    [Fact]
    public void PreviewBindsTheActualContentAndLeavesNumberAllocationToPosting()
    {
        var key = InvoiceIssuance.Fingerprint(Draft());
        Assert.Equal(key, InvoiceIssuance.Fingerprint(Draft(lastNumber: 101)));
        Assert.NotEqual(key, InvoiceIssuance.Fingerprint(Draft(address: "Друг адрес")));
        Assert.NotEqual(key, InvoiceIssuance.Fingerprint(Draft(reduction: 60.01m)));
        Assert.NotEqual(key, InvoiceIssuance.Fingerprint(Draft(days: 2)));
        Assert.NotEqual(key, InvoiceIssuance.Fingerprint(Draft(paymentMethod: "Карта")));
    }

    [Fact]
    public void EvenOneCentOfDepositRequiresAdvanceInvoicing()
    {
        Assert.Contains("капаро", InvoiceIssuance.BlockReason(Draft(deposit: .01m)));
    }

    [Fact]
    public void RetailAndIncompletePartyDetailsCannotBeIssued()
    {
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft(recipient: false)));
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft(registration: null)));
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft(address: " ")));
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft(issuerVat: null)));
    }

    [Fact]
    public void ANewSeriesIsAllowedButAFutureSaleOrUnavailableSeriesIsNot()
    {
        Assert.Null(InvoiceIssuance.BlockReason(Draft(lastNumber: 0)));
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft(lastNumber: null)));
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft(lastNumber: InvoiceNumber.MaxIssuedNumber)));
        Assert.NotNull(InvoiceIssuance.BlockReason(Draft(days: -1)));
    }

    [Fact]
    public void CancellingOnlyTheInvoiceFreesTheReceiptUntilItIsBilledAgain()
    {
        var receipt = new Document { N = 321, OrderN = 11, DocumentTypeN = DocumentType.Receipt,
            Direction = DocumentDirection.Outgoing };
        var documents = new[] { receipt }.AsQueryable();
        var orders = new[] { new Order { N = 11, Status = OrderStatus.Delivered, TotalAmount = 120m } }.AsQueryable();
        var links = new List<InvoiceReceipt> { new() { DocumentN = 321, InvoiceN = 15, IsCancelled = true } };
        Assert.Same(receipt, Assert.Single(SalesQueries.ReceiptsForInvoice(documents, orders, links.AsQueryable())));
        Assert.Same(receipt, Assert.Single(SalesQueries.ReceiptsForInvoice(documents, orders, links.AsQueryable(), true)));
        links.Add(new() { DocumentN = 321, InvoiceN = 18 });
        Assert.Empty(SalesQueries.ReceiptsForInvoice(documents, orders, links.AsQueryable()));
        links[1].IsCancelled = receipt.IsCancelled = true;
        Assert.Empty(SalesQueries.ReceiptsForInvoice(documents, orders, links.AsQueryable()));
    }

    [Fact]
    public void SourceSelectionExcludesAnAlreadyInvoicedReceiptEvenWhenPaidInFull()
    {
        var receipts = new[] { 8, 9, 10 }.Select(n => new Document { N = n, OrderN = n,
            DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing, PaidAtIssue = 100 }).AsQueryable();
        var orders = receipts.Select(r => new Order { N = r.N, Status = OrderStatus.Delivered,
            TotalAmount = 100, CreditedAmount = r.N == 10 ? 100 : 0 });
        var linked = new[] { new InvoiceReceipt { DocumentN = 8, InvoiceN = 14 } }.AsQueryable();
        Assert.Equal(9, Assert.Single(SalesQueries.ReceiptsForInvoice(receipts, orders, linked)).N);
    }
}
