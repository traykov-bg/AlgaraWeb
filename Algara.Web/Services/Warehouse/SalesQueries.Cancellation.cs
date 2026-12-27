using System.Globalization;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private static InvoiceParty Party(string json) => JsonSerializer.Deserialize<InvoiceParty>(json)!;

    private static CancellationDocument DescribeInvoice(Invoice i) =>
        new(i.N, i.InvoiceTypeN, i.Number, i.InvoiceDate, Party(i.PartnerSnapshot), i.NetAmount,
            i.VatAmount, i.TotalAmount, i.Details?.Reason, i.PaymentMethod, i.Items.OrderBy(l => l.N).ToArray())
        {
            OrderN = i.Details?.OrderN, PaymentN = i.Details?.PaymentN
        };

    public async Task<CancellationForm?> CancellationFormAsync(CancellationInput input, bool initial, CancellationToken ct,
        bool canReplace = true)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var source = await db.Invoices.AsNoTrackingWithIdentityResolution()
            .Include(i => i.Items).ThenInclude(l => l.Details)
            .Include(i => i.Receipts).Include(i => i.Details)
            .Include(i => i.Standalone).ThenInclude(s => s!.Receipt)
            .AsSplitQuery().SingleOrDefaultAsync(i => i.N == input.InvoiceN && i.CompanyN == company.N &&
                i.Direction == DocumentDirection.Outgoing && i.InvoiceNumberN == InvoiceNumber.Issued &&
                i.InvoiceTypeN >= InvoiceType.Sale && i.InvoiceTypeN <= InvoiceType.Advance && i.Status == "Issued", ct);
        if (source == null) return null;
        var today = PaymentRules.Today(clock);
        var note = source.InvoiceTypeN is InvoiceType.Credit or InvoiceType.Debit;
        var original = DescribeInvoice(source);
        var form = new CancellationForm
        {
            Input = input, Source = source, Original = original, Today = today, Issuer = Party(source.IssuerSnapshot),
            Standalone = source.Standalone != null,
            HasAdvance = source.Items.Any(l => l.LineType == InvoiceLineType.AdvanceDeduction),
            External = await db.ExternalSaleFiles.AnyAsync(x => x.InvoiceN == source.N, ct) ||
                await db.ExternalAdvanceFiles.AnyAsync(x => x.InvoiceN == source.N, ct) ||
                await db.ExternalCreditNoteFiles.AnyAsync(x => x.InvoiceN == source.N, ct)
        };
        var current = await RecipientAsync(company.N, source.PartnerN, ct);
        form.CurrentParty = current == null ? null : InvoiceParty.From(current.Company ?? current);
        if (initial)
        {
            input.SubmissionId = Guid.NewGuid();
            input.CompanyN = company.N;
            input.Kind = !canReplace ? "operator" : note ? "text" : form.HasAdvance || form.CurrentParty != null && form.CurrentParty != original.Party
                ? "data" : "client";
        }
        if (company.N != input.CompanyN) return null;
        if (form.External)
            form.Blocked = "Външният оригинал се анулира при издателя. Запазете файла и проверете документите със счетоводството.";
        else if (source.InvoiceDate > today || source.InvoiceDate.Year != today.Year || source.InvoiceDate.Month != today.Month)
            form.Blocked = "Документът е извън текущия месец. Необходима е проверка със счетоводството.";
        else if (source.Items.Count == 0 || source.Items.Any(l => l.IsCancelled) ||
                 source.Details?.IsCancelled == true || source.Receipts.Any(r => r.IsCancelled) ||
                 source.InvoiceTypeN == InvoiceType.Sale && !form.Standalone && source.Receipts.Count == 0 ||
                 source.InvoiceTypeN != InvoiceType.Sale && source.Details == null)
            form.Blocked = "Проверете редовете и връзките на документа.";
        else if (await db.SalesReports.AnyAsync(r => r.CompanyN == company.N && !r.IsSingle &&
            r.Period == new DateOnly(today.Year, today.Month, 1), ct))
            form.Blocked = "Периодът е приключен. Необходима е проверка със счетоводството.";

        await CancellationDependenciesAsync(form, ct);
        if (input.IssuesReplacement && await LastInvoiceNumberAsync(company.N, ct) is long last &&
            last is >= 0 and < InvoiceNumber.MaxIssuedNumber)
            form.NextNumber = (last + 1).ToString("D10", CultureInfo.InvariantCulture);
        if (input.Kind is "text" or "duplicate" or "operator")
        {
            form.Recipient = original.Party;
            form.BillingN = source.PartnerN;
        }
        else
        {
            var partner = input.Kind == "client" ? await RecipientAsync(company.N, input.RecipientN, ct)
                : await RecipientAsync(company.N, source.Standalone?.RecipientN ?? source.PartnerN, ct);
            if (partner != null)
            {
                var billing = partner.Company ?? partner;
                form.Recipient = InvoiceParty.From(billing);
                form.BillingN = billing.N;
                form.RecipientN = partner.N;
                form.RecipientSnapshot = WarehousePostingService.Snapshot(billing, partner);
                if (input.Kind == "client" && billing.N == source.PartnerN)
                    form.Error = "Изберете друга фирма.";
                if (input.Kind == "data" && billing.N != source.PartnerN)
                    form.Error = "Получателят вече е към друга фирма. Проверете контрагента.";
            }
        }

        if (source.InvoiceTypeN == InvoiceType.Sale)
        {
            await CancellationReceiptsAsync(form, ct);
            var parts = await DebitPartsAsync(source, ct);
            if (parts.Count == 0) form.Blocked ??= "Проверете поръчките и салдото по продажбата.";
            else
            {
                form.Paid = parts.Sum(p => p.Paid);
                form.Due = parts.Sum(p => p.Due);
            }
            if (form.Standalone && form.Sources.Count == 0 && form.Paid == 0 && form.Blocked == null)
            {
                var ledger = source.Standalone!.LedgerN ?? source.N;
                form.HasStandalonePayments = await db.StandalonePayments.AnyAsync(p =>
                    (p.StandaloneInvoice.LedgerN ?? p.InvoiceN) == ledger, ct);
                if (!form.HasStandalonePayments)
                    await CancellationDuplicatesAsync(form, ct);
            }
        }
        if (initial) return form;
        form.Error ??= CancellationRules.Check(form);
        if (form.Blocked != null || form.Error != null) return form;
        form.Fingerprint = CancellationRules.Hash(new
        {
            input, form.Today, form.NextNumber, form.Issuer, form.Recipient, form.BillingN, form.RecipientSnapshot,
            form.Paid, form.Due, form.Receipts, source.N, source.Number, source.InvoiceDate, source.TaxDate, source.DueOn,
            source.PartnerSnapshot, source.PaymentMethod, source.PartnerN, source.PayType, source.TotalAmount,
            Grounds = source.Details?.Reason, form.Original.OrderN, form.Original.PaymentN,
            Lines = CancellationRules.Lines(source),
            Versions = form.Sources.Select(d => new { d.N, d.RowVersion, d.PartnerSnapshot }),
            Valid = form.Duplicates.FirstOrDefault(x => x.N == input.RetainedN)
        });
        return form;
    }

    private async Task CancellationDependenciesAsync(CancellationForm form, CancellationToken ct)
    {
        var source = form.Source;
        var n = source.N;
        var children = await db.ActiveInvoices.Where(i => i.CompanyN == source.CompanyN &&
            i.Direction == DocumentDirection.Outgoing &&
            (i.Details != null && i.Details.SourceInvoiceN == n ||
             i.Items.Any(l => l.SourceInvoiceItem != null && l.SourceInvoiceItem.InvoiceN == n)))
            .OrderBy(i => i.N).Select(i => new { i.N, i.InvoiceDate, i.Number, i.InvoiceTypeN }).ToListAsync(ct);
        foreach (var child in children)
        {
            var type = child.InvoiceTypeN switch
            {
                InvoiceType.Credit => "Кредитно известие",
                InvoiceType.Debit => "Дебитно известие",
                _ => "Фактура"
            };
            form.Dependencies.Add(new(child.N, $"{type} №{child.Number} · {child.InvoiceDate:dd.MM.yyyy}"));
        }
        if (children.Count > 0) form.Blocked ??= "Има последващи документи. Проверете връзките със счетоводството.";
        if (source.InvoiceTypeN == InvoiceType.Advance && source.Details?.PaymentN is long payment &&
            await EffectiveOrderPayments().AnyAsync(p => p.ReversesN == payment, ct))
            form.Blocked ??= "По аванса има връщане. Проверете плащанията и известията.";
        if (source.InvoiceTypeN == InvoiceType.Credit && source.Details?.PaymentN != null &&
            await db.InvoiceAdvanceDeductions.AnyAsync(l => l.SourceInvoiceItem!.InvoiceN == source.Details.SourceInvoiceN, ct))
            form.Blocked ??= "Известието участва в приспадането на аванс по крайна фактура.";
    }

    private async Task CancellationDuplicatesAsync(CancellationForm form, CancellationToken ct)
    {
        var source = form.Source;
        var similar = await db.Invoices.AsNoTracking().Where(i => i.N != source.N && i.CompanyN == source.CompanyN &&
                i.PartnerN == source.PartnerN && i.Status == "Issued" && i.InvoiceTypeN == InvoiceType.Sale &&
                i.Direction == DocumentDirection.Outgoing && i.Standalone != null &&
                i.TotalAmount == source.TotalAmount && i.NetAmount == source.NetAmount &&
                i.Items.Count == source.Items.Count)
            .Include(i => i.Standalone).Include(i => i.Items).AsSplitQuery()
            .OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.N).ToListAsync(ct);
        foreach (var match in similar.Where(i => CancellationRules.SameSale(source, i)))
        {
            form.Duplicates.Add(new(match.N, $"№{match.Number} · {match.InvoiceDate:dd.MM.yyyy} · {match.TotalAmount:N2} €"));
            if (form.Input.Kind != "duplicate" || form.Input.RetainedN != match.N) continue;
            var part = (await DebitPartsAsync(match, ct)).Single();
            form.Paid = part.Paid;
            form.Due = part.Due;
        }
    }

    private async Task CancellationReceiptsAsync(CancellationForm form, CancellationToken ct)
    {
        var source = form.Source;
        var ids = source.Standalone?.Receipt is { } own ? new[] { own.N } :
            source.Receipts.Select(r => r.DocumentN).ToArray();
        if (ids.Length == 0) return;
        var docs = await Documents(source.CompanyN).Where(d => ids.Contains(d.N) && d.DocumentTypeN == DocumentType.Receipt)
            .Include(d => d.Items).Include(d => d.Partner).OrderBy(d => d.StoreN).ThenBy(d => d.N).ToListAsync(ct);
        form.Sources.AddRange(docs);
        if (docs.Count != ids.Length || await Reported(source.CompanyN).AnyAsync(d => ids.Contains(d.N), ct))
            form.Blocked ??= "Липсва действаща разписка или продажбата вече е включена в отчет.";
        var counters = new Dictionary<int, long>();
        foreach (var doc in docs)
        {
            string? number = null;
            var buyer = doc.Partner?.CompanyPartnerN ?? doc.PartnerN;
            if (doc.PartnerSnapshot is { } json)
            {
                using var snapshot = JsonDocument.Parse(json);
                if (snapshot.RootElement.TryGetProperty("N", out var key) && key.TryGetInt32(out int issuedTo))
                    buyer = issuedTo;
            }
            // Standalone handovers are keyed to the exact invoice and its item IDs.
            if (form.Input.IssuesReplacement && (form.Standalone ||
                form.Input.Kind == "client" && form.Recipient != null && buyer != form.BillingN))
            {
                if (await db.ActiveDocuments.AnyAsync(d => d.SourceDocumentN == doc.N &&
                    d.DocumentTypeN == DocumentType.Credit && d.Direction == DocumentDirection.Outgoing, ct))
                    form.Error ??= $"Към разписка №{doc.Number} има кредитна разписка. Необходима е проверка.";
                if (!counters.TryGetValue(doc.StoreN, out var last))
                    last = await db.DocumentNumbers.Where(c => c.StoreN == doc.StoreN)
                        .Select(c => (long?)c.OutNumber).SingleOrDefaultAsync(ct) ?? -1;
                if (last < 0 || last == long.MaxValue)
                    form.Error ??= $"Проверете брояча на магазина за разписка №{doc.Number}.";
                else
                {
                    counters[doc.StoreN] = last + 1;
                    number = (last + 1).ToString(CultureInfo.InvariantCulture);
                }
            }
            form.Receipts.Add(new(doc.N, doc.Number, doc.PostedOn, doc.OrderN, Party(doc.IssuerSnapshot, true),
                Party(doc.PartnerSnapshot, true), doc.TotalAmount, number));
        }
    }
}
