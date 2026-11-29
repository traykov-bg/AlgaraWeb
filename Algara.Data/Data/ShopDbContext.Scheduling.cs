using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<ScheduleVisit> ScheduleVisits => Set<ScheduleVisit>();
    public DbSet<ScheduleVisitMember> ScheduleVisitMembers => Set<ScheduleVisitMember>();
    public DbSet<ScheduleVisitEvent> ScheduleVisitEvents => Set<ScheduleVisitEvent>();
    public DbSet<ScheduleTeam> ScheduleTeams => Set<ScheduleTeam>();
    public DbSet<SchedulePerson> SchedulePeople => Set<SchedulePerson>();
    public DbSet<ScheduleTeamMember> ScheduleTeamMembers => Set<ScheduleTeamMember>();

    private static void ConfigureScheduling(ModelBuilder model)
    {
        model.Entity<SchedulePerson>(b =>
        {
            b.HasKey(p => p.N);
            b.Property(p => p.Name).HasMaxLength(120);
            b.HasIndex(p => p.Name).IsUnique();
            b.Property(p => p.RowVersion).IsRowVersion();
        });
        model.Entity<ScheduleTeam>(b =>
        {
            b.HasKey(t => t.N);
            b.Property(t => t.Name).HasMaxLength(120);
            b.HasIndex(t => t.Name).IsUnique();
            b.Property(t => t.RowVersion).IsRowVersion();
        });
        model.Entity<ScheduleTeamMember>(b =>
        {
            b.HasKey(m => new { m.TeamN, m.PersonN });
            b.HasOne(m => m.Team).WithMany(t => t.Members).HasForeignKey(m => m.TeamN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(m => m.Person).WithMany().HasForeignKey(m => m.PersonN).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ScheduleVisit>(b =>
        {
            b.HasKey(v => v.N);
            b.Property(v => v.RowVersion).IsRowVersion();
            b.Property(v => v.TeamName).HasMaxLength(120);
            b.Property(v => v.Note).HasMaxLength(1000);
            b.Property(v => v.ArrivalFrom).HasPrecision(0);
            b.Property(v => v.ArrivalTo).HasPrecision(0);
            b.HasOne(v => v.Order).WithMany().HasForeignKey(v => v.OrderN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(v => v.Team).WithMany().HasForeignKey(v => v.TeamN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(v => v.SubmissionId).IsUnique();
            b.HasIndex(v => new { v.Date, v.Status });
            b.HasIndex(v => v.OrderN);
            b.HasIndex(v => v.OrderN, "IX_ScheduleVisits_OrderDelivery").IsUnique().HasFilter("[Delivery] = 1 AND [Status] <> 3");
            b.HasIndex(v => v.OrderN, "IX_ScheduleVisits_OrderAssembly").IsUnique().HasFilter("[Assembly] = 1 AND [Status] <> 3");
            b.ToTable("ScheduleVisits", t =>
            {
                t.HasCheckConstraint("CK_ScheduleVisits_Scope", "[Delivery] = 1 OR [Assembly] = 1");
                t.HasCheckConstraint("CK_ScheduleVisits_Status", "[Status] BETWEEN 0 AND 3");
                t.HasCheckConstraint("CK_ScheduleVisits_Arrival", "([ArrivalFrom] IS NULL AND [ArrivalTo] IS NULL) OR ([ArrivalFrom] IS NOT NULL AND [ArrivalTo] IS NOT NULL AND [ArrivalFrom] < [ArrivalTo])");
                t.HasCheckConstraint("CK_ScheduleVisits_Agreed", "[Status] NOT IN (1, 2) OR ([TeamN] IS NOT NULL AND [ArrivalFrom] IS NOT NULL)");
            });
        });
        model.Entity<ScheduleVisitMember>(b =>
        {
            b.HasKey(m => new { m.VisitN, m.PersonN });
            b.Property(m => m.PersonName).HasMaxLength(120);
            b.HasOne(m => m.Visit).WithMany(v => v.Members).HasForeignKey(m => m.VisitN).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(m => m.Person).WithMany().HasForeignKey(m => m.PersonN).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ScheduleVisitEvent>(b =>
        {
            b.HasKey(e => e.N);
            b.Property(e => e.Action).HasMaxLength(48);
            b.Property(e => e.ActorId).HasMaxLength(450);
            b.Property(e => e.Reason).HasMaxLength(1000);
            b.HasIndex(e => new { e.VisitN, e.AtUtc });
            b.HasOne(e => e.Visit).WithMany(v => v.Events).HasForeignKey(e => e.VisitN).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
