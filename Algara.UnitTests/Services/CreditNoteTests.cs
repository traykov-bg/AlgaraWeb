using System.Reflection;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Balance = Algara.Web.Services.Warehouse.CreditNoteRules.Balance;

namespace Algara.UnitTests.Services;

public sealed class CreditNoteTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static CreditNotePreview Example => new(1, 2,
        new("Доставчик", "EIK", "111111111", "BG111111111", "Варна", "Дунав 1"),
        new("Получател", "EIK", "222222222", null, "София", "Дунав 2"),
        1024, 33, "0000000105", Today.AddDays(-4), 104, "326", 101, null, Today, Today.AddDays(-1),
        "Върнат стол", "Стол", "Дъб", "бр.", 1, 20, -100, -20, -120, 1, "В брой");

    [Theory]
    [InlineData(nameof(AdminSalesController.CreditNote))]
    [InlineData(nameof(AdminSalesController.CreditFromInvoice))]
    [InlineData(nameof(AdminSalesController.IssueCreditNote))]
    [InlineData(nameof(AdminSalesController.ExternalCreditNote))]
    [InlineData(nameof(AdminSalesController.RegisterExternalCreditNote))]
    public void RequiresBothInvoicingAndCorrectionAccess(string action)
    {
        var method = typeof(AdminSalesController).GetMethod(action)!;
        var permissions = method.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions;
        Assert.Contains(PermissionCatalog.Payments.Correct, permissions);
        Assert.Contains(PermissionCatalog.Orders.ChangeStatus, permissions);
        if (action is nameof(AdminSalesController.IssueCreditNote) or nameof(AdminSalesController.RegisterExternalCreditNote))
        {
            Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }
    }

    [Fact]
    public void PartialReturnsPreserveTheExactIssuedLineIncludingTheLastCent()
    {
        var invoice = new Balance(500m, 100m, 600m);
        var line = new Balance(.05m, .01m, .06m);
        var first = CreditNoteRules.Calculate(.03m, line, invoice);
        Assert.Equal(new Balance(-.03m, 0m, -.03m), first);
        var last = CreditNoteRules.Calculate(.03m, new(.02m, .01m, .03m), invoice);
        Assert.Equal(new Balance(-.02m, -.01m, -.03m), last);
        Assert.Equal(-line.Net, first!.Net + last!.Net);
        Assert.Equal(-line.Vat, first.Vat + last.Vat);
        Assert.Equal(new Balance(0m, -.01m, -.01m), CreditNoteRules.Calculate(.01m, new(0, .02m, .02m), invoice));
    }

    [Fact]
    public void CreditsCannotExceedTheSpecificLineOrTheInvoiceAfterDeductions()
    {
        var original = new Balance(300, 60, 360);
        var reduced = new Balance(50, 10, 60);
        Assert.Equal(new Balance(-50, -10, -60), CreditNoteRules.Calculate(60, original, reduced));
        Assert.Null(CreditNoteRules.Calculate(60.01m, original, reduced));
        Assert.Null(CreditNoteRules.Calculate(60.01m, reduced, original));
        Assert.Null(CreditNoteRules.Calculate(60, reduced, new(50.01m, 9.99m, 60)));
        Assert.Null(CreditNoteRules.Calculate(1, original, new(0, 0, 0)));
        Assert.Null(CreditNoteRules.Calculate(1, original, new(5, -1, 4)));
        Assert.Null(CreditNoteRules.Calculate(0, original, original));
        Assert.Null(CreditNoteRules.Calculate(.011m, original, original));
    }

    [Fact]
    public void ReturnIncludesOnlyTheDebitsAssignedToTheLineAndKeepsTheirIssuedCents()
    {
        var item = new InvoiceItem { N = 10, NetAmount = 166.67m, VatAmount = 33.33m, TotalAmount = 200m };
        var source = new Invoice { NetAmount = 166.67m, VatAmount = 33.33m, TotalAmount = 200m, Items = [item] };
        var receipt = new InvoiceReceipt { DocumentN = 321 };
        CreditNoteRules.Increase[] increases =
        [
            new(321, 10, new(8.33m, 1.67m, 10m)),
            new(321, 10, new(8.33m, 1.67m, 10m)),
            new(321, 10, new(8.33m, 1.67m, 10m)),
            new(321, null, new(25m, 5m, 30m))
        ];
        Assert.Equal(new Balance(-191.66m, -38.34m, -230m),
            CreditNoteRules.CalculateForSource(230m, source, receipt, item, [], increases));
        Assert.Null(CreditNoteRules.CalculateForSource(230.01m, source, receipt, item, [], increases));
        (int? ItemN, Balance Amount)[] prior = [(10, new(-50m, -10m, -60m))];
        Assert.Equal(new Balance(-141.66m, -28.34m, -170m),
            CreditNoteRules.CalculateForSource(170m, source, receipt, item, prior, increases));
        Assert.Null(CreditNoteRules.CalculateForSource(170.01m, source, receipt, item, prior, increases));
        Assert.Equal(200m, item.TotalAmount);
        Assert.Equal(200m, source.TotalAmount);
    }

    [Fact]
    public void FullyDeductedInvoiceAllowsCreditOnlyUpToTheIssuedIncrease()
    {
        var item = new InvoiceItem { N = 10, NetAmount = 100m, VatAmount = 20m, TotalAmount = 120m };
        var source = new Invoice
        {
            Items = [item, new() { N = 11, LineType = InvoiceLineType.AdvanceDeduction, SourceInvoiceItemN = 9,
                Quantity = 1, IsService = true, NetAmount = -100m, VatAmount = -20m, TotalAmount = -120m }]
        };
        var receipt = new InvoiceReceipt { DocumentN = 321 };
        CreditNoteRules.Increase[] increases = [new(321, 10, new(.03m, 0m, .03m)), new(321, 10, new(.03m, 0m, .03m))];
        Assert.Null(CreditNoteRules.CalculateForSource(.06m, source, receipt, item, [], []));
        Assert.Equal(new Balance(-.06m, 0m, -.06m),
            CreditNoteRules.CalculateForSource(.06m, source, receipt, item, [], increases));
        Assert.Null(CreditNoteRules.CalculateForSource(.07m, source, receipt, item, [], increases));
        Assert.Null(CreditNoteRules.CalculateForSource(.06m, source, null, null, [], increases));
    }

    [Fact]
    public void CombinedInvoiceDebitsDoNotMoveBetweenReceiptsWithIdenticalGoods()
    {
        var one = new InvoiceItem { N = 1, ProductN = 7, ReceiptDocumentN = 321, NetAmount = 100m, VatAmount = 20m, TotalAmount = 120m };
        var two = new InvoiceItem { N = 2, ProductN = 7, ReceiptDocumentN = 322, NetAmount = 100m, VatAmount = 20m, TotalAmount = 120m };
        var source = new Invoice
        {
            NetAmount = 100m, VatAmount = 20m, TotalAmount = 120m,
            Items = [one, two, new() { N = 3, ReceiptDocumentN = 321, LineType = InvoiceLineType.AdvanceDeduction,
                SourceInvoiceItemN = 9, Quantity = 1, IsService = true, NetAmount = -100m, VatAmount = -20m, TotalAmount = -120m }]
        };
        var first = new InvoiceReceipt { DocumentN = 321, DocumentDate = Today };
        var second = new InvoiceReceipt { DocumentN = 322, DocumentDate = Today };
        CreditNoteRules.Increase[] increases = [new(321, 1, new(25, 5, 30)), new(322, 2, new(50, 10, 60))];
        Assert.Equal(new Balance(-25, -5, -30), CreditNoteRules.CalculateForSource(30, source, first, one, [], increases));
        Assert.Null(CreditNoteRules.CalculateForSource(30.01m, source, first, one, [], increases));
        Assert.Null(CreditNoteRules.CalculateForSource(30, source, first, two, [], increases));
        Assert.Equal(new Balance(-150, -30, -180),
            CreditNoteRules.CalculateForSource(180, source, second, two, [(1, new(-25, -5, -30))], increases));
        Assert.Null(CreditNoteRules.CalculateForSource(180.01m, source, second, two, [], increases));
    }

    [Fact]
    public void CombinedReceiptsRetainTheAllocatedCentAndTheirOwnSourceEvenForTheSameProduct()
    {
        var source = new Invoice
        {
            Items =
            [
                new() { N = 1, ProductN = 100, ReceiptDocumentN = 321, NetAmount = 373.34m, VatAmount = 74.66m, TotalAmount = 448m },
                new() { N = 2, ProductN = 100, ReceiptDocumentN = 324, NetAmount = 158.33m, VatAmount = 31.67m, TotalAmount = 190m }
            ]
        };
        (int? ItemN, Balance Amount)[] prior = [(1, new(-186.67m, -37.33m, -224m))];
        var shelf = CreditNoteRules.ReceiptBalance(source, 321, prior);
        var table = CreditNoteRules.ReceiptBalance(source, 324, prior);
        Assert.Equal(new Balance(186.67m, 37.33m, 224m), shelf);
        Assert.Equal(new Balance(158.33m, 31.67m, 190m), table);
        Assert.Equal(new Balance(-186.67m, -37.33m, -224m),
            CreditNoteRules.Calculate(224m, shelf, new(345m, 69m, 414m), shelf));
        Assert.Equal(new Balance(0m, 0m, 0m), CreditNoteRules.ReceiptBalance(source, 999, prior));
    }

    [Fact]
    public void CombinedCreditHonoursFrozenAdvanceRefundsOnlyOnTheChosenReceipt()
    {
        var source = new Invoice
        {
            Items =
            [
                new() { N = 1, ReceiptDocumentN = 330, NetAmount = 950m, VatAmount = 190m, TotalAmount = 1140m },
                new() { N = 2, ReceiptDocumentN = 331, NetAmount = 400m, VatAmount = 80m, TotalAmount = 480m },
                // The original 360 was reduced by 60 before deduction. The snapshot is for reprinting only.
                new() { N = 3, ReceiptDocumentN = 330, LineType = InvoiceLineType.AdvanceDeduction,
                    Quantity = 1, IsService = true, SourceInvoiceItemN = 12,
                    NetAmount = -250m, VatAmount = -50m, TotalAmount = -300m,
                    Details = new() { CreditNotes = System.Text.Json.JsonSerializer.Serialize(
                        new[] { new AdvanceCredit(37, "0000000037", Today, -50m, -10m, -60m) }) } },
                new() { N = 4, ReceiptDocumentN = 331, LineType = InvoiceLineType.AdvanceDeduction,
                    Quantity = 1, IsService = true, SourceInvoiceItemN = 13,
                    NetAmount = -100m, VatAmount = -20m, TotalAmount = -120m }
            ]
        };
        var first = CreditNoteRules.ReceiptBalance(source, 330, []);
        var second = CreditNoteRules.ReceiptBalance(source, 331, []);
        Assert.Equal(new Balance(700, 140, 840), first);
        Assert.Equal(new Balance(300, 60, 360), second);
        var whole = new Balance(1000, 200, 1200);
        var line = new Balance(950, 190, 1140);
        Assert.Equal(new Balance(-700, -140, -840), CreditNoteRules.Calculate(840, line, whole, first));
        Assert.Null(CreditNoteRules.Calculate(840.01m, line, whole, first));
        Assert.Null(CreditNoteRules.Calculate(840, line, whole, new(700m, 139.99m, 840)));
        Assert.Null(CreditNoteRules.Calculate(840, line, new(650, 130, 780), first));
        var after = CreditNoteRules.ReceiptBalance(source, 330, [(1, new(-700, -140, -840))]);
        Assert.Null(CreditNoteRules.Calculate(1, line, whole, after));
        Assert.Equal(second, CreditNoteRules.ReceiptBalance(source, 331, [(1, new(-700, -140, -840))]));
    }

    [Fact]
    public void FinalReceiptCreditKeepsTheAssignedCentAfterAnAdvanceWithoutBorrowingFromOtherLines()
    {
        var line = new Balance(373.34m, 74.66m, 448m);
        var remaining = new Balance(273.34m, 54.66m, 328m);
        var invoice = new Balance(431.67m, 86.33m, 518m);
        Assert.Equal(new Balance(-273.34m, -54.66m, -328m), CreditNoteRules.Calculate(328m, line, invoice, remaining));
        Assert.Null(CreditNoteRules.Calculate(328m, new(273.33m, 54.68m, 328.01m), invoice, remaining));
        Assert.Null(CreditNoteRules.Calculate(328m, new(273.33m, 54.67m, 328m), invoice, remaining));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReprintUsesOnlyTheFrozenNoteAndNeverChangesTheSource(bool advance)
    {
        var note = advance
            ? Example with { SourceInvoiceItemN = null, AdvanceItemN = 91, IsService = true, RefundN = 1010,
                DocumentN = null, DocumentNumber = null, Quantity = 0, Name = "Аванс",
                Specification = null, Reason = "Върнат аванс" }
            : Example with { ProductN = 14, VariantN = 2, Sku = "CHAIR-OAK" };
        var invoice = CreditNoteRules.Create(note, Guid.NewGuid(), "0000000106", "user", "Елена", DateTime.UtcNow);
        Assert.Equal(InvoiceType.Credit, invoice.InvoiceTypeN);
        Assert.Equal(InvoiceNumber.Issued, invoice.InvoiceNumberN);
        Assert.Single(invoice.History);
        Assert.Empty(invoice.Receipts);
        var details = Assert.IsType<InvoiceDetail>(invoice.Details);
        Assert.Equal(InvoiceType.Credit, details.InvoiceTypeN);
        Assert.Equal(note.SourceInvoiceN, details.SourceInvoiceN);
        Assert.Equal(note.OrderN, details.OrderN);
        Assert.Equal(note.RefundN, details.PaymentN);
        Assert.Equal(note.DocumentN, details.DocumentN);
        var line = Assert.Single(invoice.Items);
        Assert.Equal(InvoiceLineType.Credit, line.LineType);
        Assert.Equal(advance ? 91 : 101, line.SourceInvoiceItemN);
        Assert.Equal((-100m, -20m, -120m), (line.NetAmount, line.VatAmount, line.TotalAmount));
        Assert.Equal(-100m, line.UnitPrice);
        Assert.Equal((note.ProductN, note.VariantN, note.Sku), (line.ProductN, line.VariantN, line.Sku));
        Assert.Equal((note.Name, note.Specification, note.Quantity, note.IsService),
            (line.Name, line.Specification, line.Quantity, line.IsService));
        Assert.Equal(note with { Number = invoice.Number, IssuedBy = "Елена" }, CreditNoteRules.Read(invoice));
    }

    [Fact]
    public void PairedDraftHasNoReceiptNumberUntilBothNumbersAreAllocated()
    {
        var draft = Example with { DocumentN = null, DocumentNumber = null };
        var receipt = new Document { Number = "326" };
        var invoice = CreditNoteRules.Create(draft, Guid.NewGuid(), "0000000106", "user", "Елена", DateTime.UtcNow, receipt);
        Assert.Same(receipt, invoice.Details!.Document);
        Assert.Equal(receipt.Number, invoice.Details.DocumentNumber);
        Assert.Null(draft.DocumentNumber);
        Assert.NotEqual(CreditNoteRules.Fingerprint(draft), CreditNoteRules.Fingerprint(draft with { SourceInvoiceN = 34 }));
        Assert.NotEqual(CreditNoteRules.Fingerprint(draft), CreditNoteRules.Fingerprint(draft with { Reason = "Отстъпка" }));
    }
}
