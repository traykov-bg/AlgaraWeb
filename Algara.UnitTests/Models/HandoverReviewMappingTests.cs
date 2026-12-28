using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public sealed class HandoverReviewMappingTests
{
    private static ShopDbContext Context() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    [Fact]
    public void DecisionsRetainCompanyOrderAndActorWithoutBindingTheReceipt()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(HandoverReview))!;
        Assert.Equal("HandoverReviews", type.GetTableName());
        Assert.Equal(nameof(HandoverReview.N), Assert.Single(type.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(ValueGenerated.OnAdd, type.FindProperty(nameof(HandoverReview.N))!.ValueGenerated);
        Assert.Equal("SYSDATETIMEOFFSET()", type.FindProperty(nameof(HandoverReview.Created))!.GetDefaultValueSql());
        Assert.Equal(450, type.FindProperty(nameof(HandoverReview.ActorId))!.GetMaxLength());
        Assert.Equal(256, type.FindProperty(nameof(HandoverReview.ActorName))!.GetMaxLength());
        var parents = type.GetForeignKeys().ToDictionary(f => Assert.Single(f.Properties).Name);
        Assert.Equal(2, parents.Count);
        Assert.Equal(typeof(Partner), parents[nameof(HandoverReview.CompanyN)].PrincipalEntityType.ClrType);
        Assert.Equal(typeof(Order), parents[nameof(HandoverReview.OrderN)].PrincipalEntityType.ClrType);
        Assert.All(parents.Values, f => Assert.Equal(DeleteBehavior.Restrict, f.DeleteBehavior));
        var reason = type.FindProperty(nameof(HandoverReview.Reason))!;
        Assert.False(reason.IsNullable);
        Assert.Equal(400, reason.GetMaxLength());
        var checks = type.GetCheckConstraints().ToDictionary(c => c.Name!);
        Assert.Contains("[Reason]", checks["CK_HandoverReviews_Reason"].Sql);
        var action = checks["CK_HandoverReviews_Action"].Sql;
        foreach (var allowed in new[] { "Defer", "Leave", "Reopen" })
            Assert.Contains($"N'{allowed}'", action);
    }

    [Fact]
    public void OnlyTheSubmissionIsUniqueAndTheNewestDecisionComesFirstPerOrder()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(HandoverReview))!;
        var unique = Assert.Single(type.GetIndexes(), index => index.IsUnique);
        Assert.Equal(nameof(HandoverReview.SubmissionId), Assert.Single(unique.Properties).Name);
        var history = Assert.Single(type.GetIndexes(), index => index.Properties.Count == 3);
        Assert.Equal(new[] { "CompanyN", "OrderN", "N" }, history.Properties.Select(p => p.Name));
        Assert.Equal(new[] { false, false, true }, history.IsDescending);
    }

    [Fact]
    public async Task ReopeningIsANewDecisionAndCannotRewriteOrDeleteThePriorReason()
    {
        using var db = Context();
        var review = new HandoverReview { N = 9, CompanyN = 1, OrderN = 16, Action = "Leave", Reason = "Проверено" };
        db.Attach(review);
        review.Action = "Reopen";
        Assert.Contains("immutable", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
        db.Remove(review);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Contains("immutable", error.Message);
    }
}
