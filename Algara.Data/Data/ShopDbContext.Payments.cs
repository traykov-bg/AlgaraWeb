using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
namespace Algara.Data.Data;
public partial class ShopDbContext
{
 private const string RequiredPaymentMethod = "([PayType] IS NOT NULL AND " +
  "NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)";
 public DbSet<OrderPayment> OrderPayments => Set<OrderPayment>();
 public DbSet<OrderPaymentDocument> OrderPaymentDocuments => Set<OrderPaymentDocument>();
 public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();
 public DbSet<PaymentPolicy> PaymentPolicies => Set<PaymentPolicy>();
 public override int SaveChanges(bool acceptAllChangesOnSuccess)
 {
  ProtectPaymentLedger();
  if (!writingOrderMetadata) Algara.Utils.DatabaseAuditClock.Stamp(this);
  var affected = OrdersAffectedByLineChanges();
  using var transaction = affected.Count > 0 && Database.IsRelational() && Database.CurrentTransaction == null
   ? Database.BeginTransaction() : null;
  var outer = affected.Count > 0 ? Database.CurrentTransaction : null;
  var savepoint = transaction == null && outer?.SupportsSavepoints == true ? "AlgaraOrderLines" + Guid.NewGuid().ToString("N")[..12] : null;
  if (savepoint != null) outer!.CreateSavepoint(savepoint);
  try
  {
  using var writer = OrderMetadataWriter(affected, out var pending);
  var result = 0;
  if (writer != null)
  {
   writer.Database.UseTransaction(Database.CurrentTransaction!.GetDbTransaction());
   result += writer.SaveChanges();
   AcceptOrderMetadata(pending);
  }
  result += base.SaveChanges(acceptAllChangesOnSuccess);
  foreach (var entry in affected)
  {
   var values = entry.GetDatabaseValues();
   if (values != null) RefreshGeneratedOrderValues(entry, values);
  }
  transaction?.Commit();
  if (savepoint != null) outer!.ReleaseSavepoint(savepoint);
  if (!acceptAllChangesOnSuccess) RestoreUnacceptedOrderMetadata(pending);
  return result;
  }
  catch
  {
   try { if (savepoint != null) outer!.RollbackToSavepoint(savepoint); else outer?.Rollback(); }
   catch { try { outer?.Rollback(); } catch { /* Preserve the original write failure if SQL already aborted the transaction. */ } }
   finally { if (affected.Count > 0) ChangeTracker.Clear(); }
   throw;
  }
 }
 public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken=default)
 {
  ProtectPaymentLedger();
  if (!writingOrderMetadata) await Algara.Utils.DatabaseAuditClock.StampAsync(this, cancellationToken);
  var affected = OrdersAffectedByLineChanges();
  await using var transaction = affected.Count > 0 && Database.IsRelational() && Database.CurrentTransaction == null
   ? await Database.BeginTransactionAsync(cancellationToken) : null;
  var outer = affected.Count > 0 ? Database.CurrentTransaction : null;
  var savepoint = transaction == null && outer?.SupportsSavepoints == true ? "AlgaraOrderLines" + Guid.NewGuid().ToString("N")[..12] : null;
  if (savepoint != null) await outer!.CreateSavepointAsync(savepoint, cancellationToken);
  try
  {
  await using var writer = OrderMetadataWriter(affected, out var pending);
  var result = 0;
  if (writer != null)
  {
   await writer.Database.UseTransactionAsync(Database.CurrentTransaction!.GetDbTransaction(), cancellationToken);
   result += await writer.SaveChangesAsync(cancellationToken);
   AcceptOrderMetadata(pending);
  }
  result += await base.SaveChangesAsync(acceptAllChangesOnSuccess,cancellationToken);
  foreach (var entry in affected)
  {
   var values = await entry.GetDatabaseValuesAsync(cancellationToken);
   if (values != null) RefreshGeneratedOrderValues(entry, values);
  }
  if (transaction != null) await transaction.CommitAsync(cancellationToken);
  if (savepoint != null) await outer!.ReleaseSavepointAsync(savepoint, cancellationToken);
  if (!acceptAllChangesOnSuccess) RestoreUnacceptedOrderMetadata(pending);
  return result;
  }
  catch
  {
   try { if (savepoint != null) await outer!.RollbackToSavepointAsync(savepoint, CancellationToken.None); else if (outer != null) await outer.RollbackAsync(CancellationToken.None); }
   catch { try { if (outer != null) await outer.RollbackAsync(CancellationToken.None); } catch { /* SQL may already have aborted the transaction. */ } }
   finally { if (affected.Count > 0) ChangeTracker.Clear(); }
   throw;
  }
 }
 private void ProtectPaymentLedger()
 {
  if(ChangeTracker.Entries().Any(e=>e.State is EntityState.Modified or EntityState.Deleted &&
      (e.Entity is SalesReport or SalesReportSource or DepositReview ||
       e.Entity is Invoice invoice && (invoice.InvoiceTypeN == InvoiceType.SalesReport ||
         e.OriginalValues.GetValue<int>(nameof(Invoice.InvoiceTypeN)) == InvoiceType.SalesReport))))
   throw new InvalidOperationException("Closed sales reports and their sources are immutable.");
  ProtectInvoiceItems();
  if(ChangeTracker.Entries<StandalonePayment>().Any(e=>e.State is EntityState.Modified or EntityState.Deleted) ||
     ChangeTracker.Entries<StandaloneInvoice>().Any(e=>e.State == EntityState.Deleted ||
      e.State == EntityState.Modified && e.Properties.Any(p=>p.IsModified && p.Metadata.Name != nameof(StandaloneInvoice.DebitedAmount))))
   throw new InvalidOperationException("Standalone invoice recipients and posted payments are immutable.");
  if(ChangeTracker.Entries<OrderPayment>().Any(e=>e.State is EntityState.Modified or EntityState.Deleted))
   throw new InvalidOperationException("Posted payments are immutable. Add a reversal instead.");
  if(ChangeTracker.Entries<OrderRevision>().Any(e=>e.State is EntityState.Modified or EntityState.Deleted))
   throw new InvalidOperationException("Agreed order revisions are immutable. Record a new revision instead.");
  if(ChangeTracker.Entries<HandoverReview>().Any(e=>e.State is EntityState.Modified or EntityState.Deleted))
   throw new InvalidOperationException("Handover reviews are immutable. Record a new decision instead.");
  if(ChangeTracker.Entries<ScheduleVisitEvent>().Any(e=>e.State is EntityState.Modified or EntityState.Deleted))
   throw new InvalidOperationException("Visit history is immutable. Record a new event instead.");
 }
 private static void ConfigurePayments(ModelBuilder model)
 {
  model.Entity<Partner>().ToTable("Partners", t => t.HasCheckConstraint("CK_Partners_PaymentDays", "[DeferredPaymentDays] BETWEEN 0 AND 3650"));
  model.Entity<Order>().Property(o => o.DepositPercent).HasPrecision(5,2);
  model.Entity<Order>().ToTable("Orders", t => {
   t.HasCheckConstraint("CK_Orders_DepositPercent", "[DepositPercent] IS NULL OR [DepositPercent] BETWEEN 0 AND 100");
   t.HasCheckConstraint("CK_Orders_PaymentDays", "[DeferredPaymentDays] IS NULL OR [DeferredPaymentDays] BETWEEN 0 AND 3650");
  });
  model.Entity<PaymentPolicy>(b => {
   b.HasKey(p => p.N); b.Property(p => p.N).ValueGeneratedNever(); b.Property(p => p.DepositPercent).HasPrecision(5,2); b.Property(p => p.RowVersion).IsRowVersion();
   b.ToTable("PaymentPolicies", t => t.HasCheckConstraint("CK_PaymentPolicies_Valid", "[N] = 1 AND [DepositPercent] > 0 AND [DepositPercent] <= 100"));
   b.HasData(new { N=1, DepositPercent=50m });
  });
  model.Entity<PaymentMethod>(b => {
   b.HasKey(p => p.N); b.Property(p => p.Name).HasMaxLength(100); b.Property(p => p.EnglishName).HasMaxLength(100);
   b.HasIndex(p => p.Name).IsUnique(); b.Property(p => p.RowVersion).IsRowVersion();
   b.HasData(new { N=1, Name="В брой", EnglishName="Cash", IsActive=true },new { N=2, Name="Банков превод", EnglishName="Bank transfer", IsActive=true },new { N=3, Name="ПОС", EnglishName="POS card", IsActive=true },new { N=4, Name="Наложен платеж", EnglishName="Cash on delivery", IsActive=true });
  });
  model.Entity<OrderPayment>(b => {
   b.HasKey(p => p.N); b.Property(p => p.Amount).HasPrecision(18,2);
   b.Property(p => p.MethodName).HasMaxLength(100); b.Property(p => p.Location).HasMaxLength(200); b.Property(p => p.ActorId).HasMaxLength(450); b.Property(p => p.ActorName).HasMaxLength(256); b.Property(p => p.Note).HasMaxLength(1000);
   b.HasIndex(p => p.SubmissionId).IsUnique(); b.HasIndex(p => new { p.OrderN,p.N });
   b.HasOne(p => p.Order).WithMany(o => o.Payments).HasForeignKey(p => p.OrderN).OnDelete(DeleteBehavior.Restrict);
   b.HasOne<PaymentMethod>().WithMany().HasForeignKey(p => p.MethodN).OnDelete(DeleteBehavior.Restrict);
   b.HasOne<OrderPayment>().WithMany().HasForeignKey(p => p.ReversesN).OnDelete(DeleteBehavior.Restrict);
   b.HasOne<Document>().WithMany().HasForeignKey(p => p.SettlementDocumentN).OnDelete(DeleteBehavior.Restrict);
   b.HasIndex(p => p.SettlementDocumentN);
   b.HasOne<Order>().WithMany().HasForeignKey(p => p.RelatedOrderN).OnDelete(DeleteBehavior.Restrict);
   b.HasOne<Invoice>().WithMany().HasForeignKey(p => p.CombinedInvoiceN).OnDelete(DeleteBehavior.Restrict);
   b.HasOne(p => p.AllocatedFrom).WithMany().HasForeignKey(p => p.AllocatedFromN).OnDelete(DeleteBehavior.Restrict);
   b.HasIndex(p => new { p.AllocatedFromN, p.OrderN, p.RelatedOrderN }).IsUnique()
       .HasFilter("[AllocatedFromN] IS NOT NULL");
   b.ToTable("OrderPayments", t => t.HasCheckConstraint("CK_OrderPayments_CombinedInvoice",
       "([CombinedInvoiceN] IS NULL AND [AllocatedFromN] IS NULL) OR " +
       "([CombinedInvoiceN] IS NOT NULL AND [ReversesN] IS NULL AND [MethodN] IS NOT NULL AND " +
       "(([Kind] = 0 AND [AllocatedFromN] IS NULL AND [RelatedOrderN] IS NULL) OR " +
       "([Kind] = 3 AND [AllocatedFromN] IS NOT NULL AND [AllocatedFromN] <> [N] AND [RelatedOrderN] <> [OrderN])))"));
   b.ToTable("OrderPayments", t => t.HasCheckConstraint("CK_OrderPayments_Amount", "[Amount] <> 0 AND (([Kind] = 0 AND [Amount] > 0 AND [MethodN] IS NOT NULL AND [ReversesN] IS NULL) OR ([Kind] = 1 AND [ReversesN] IS NOT NULL) OR ([Kind] = 2 AND [Amount] < 0 AND [ReversesN] IS NOT NULL) OR ([Kind] = 3 AND [RelatedOrderN] IS NOT NULL))"));
  });
  model.Entity<OrderPaymentDocument>(b =>
  {
   b.HasKey(d => d.OrderPaymentN);
   b.Property(d => d.OrderPaymentN).ValueGeneratedNever();
   b.Property(d => d.FileName).HasMaxLength(120);
   b.Property(d => d.UploadedById).HasMaxLength(450);
   b.HasOne(d => d.OrderPayment).WithOne().HasForeignKey<OrderPaymentDocument>(d => d.OrderPaymentN)
    .OnDelete(DeleteBehavior.Restrict);
   b.ToTable("OrderPaymentDocuments", t => t.HasCheckConstraint("CK_OrderPaymentDocuments_Size",
    "DATALENGTH([Contents]) BETWEEN 1 AND 5242880"));
  });
 }
}
