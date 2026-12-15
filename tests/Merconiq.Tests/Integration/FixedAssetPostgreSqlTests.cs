using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.Testing;
using Merconiq.Web.Security;
using Merconiq.Web.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using FluentAssertions;
using Merconiq.Core.Entities;
using Merconiq.Core.Exceptions;
using Merconiq.Core.Interfaces;
using Merconiq.Core.Models;
using Merconiq.Infrastructure.Data;
using Merconiq.Infrastructure.Services;
using Merconiq.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Merconiq.Tests.Integration;

/// <summary>
/// Relational acceptance for the fixed-asset lifecycle: capitalization against a payment account, monthly
/// straight-line depreciation that replays instead of double-charging, disposal that requires depreciation
/// through the disposal date and posts the exact gain or loss, and company isolation. Requires real
/// PostgreSQL semantics and is skipped unless RUN_POSTGRES_TESTS=true.
/// </summary>
[Collection(PostgreSqlIntegrationCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class FixedAssetPostgreSqlTests
{
    private const string Actor = "fixed-asset-tester";

    private readonly PostgreSqlIntegrationFixture _fixture;

    public FixedAssetPostgreSqlTests(PostgreSqlIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [PostgreSqlFact]
    public async Task Register_RejectsDuplicateCodesAndInvalidSchedules()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        await WithServiceAsync(tenantId, service => service.RegisterAsync(Van(setup.CompanyId), Actor));

        var duplicate = async () => await WithServiceAsync(tenantId, service => service.RegisterAsync(Van(setup.CompanyId), Actor));
        await duplicate.Should().ThrowAsync<FinancePostingConflictException>();

        var salvage = async () => await WithServiceAsync(tenantId, service => service.RegisterAsync(
            Van(setup.CompanyId) with { AssetCode = "FA-2", SalvageValue = 1200m }, Actor));
        await salvage.Should().ThrowAsync<FinancePostingValidationException>();

        var earlyStart = async () => await WithServiceAsync(tenantId, service => service.RegisterAsync(
            Van(setup.CompanyId) with { AssetCode = "FA-3", DepreciationStartDate = new DateOnly(Year() - 1, 12, 1) }, Actor));
        await earlyStart.Should().ThrowAsync<FinancePostingValidationException>();
    }

    [PostgreSqlFact]
    public async Task Capitalize_PostsCostAgainstThePaymentAccountExactlyOnce()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var asset = await WithServiceAsync(tenantId, service => service.RegisterAsync(Van(setup.CompanyId), Actor));

        var capitalized = await WithServiceAsync(tenantId, service =>
            service.CapitalizeAsync(setup.CompanyId, asset.Id, setup.Accounts["1000"], Actor));

        capitalized.Status.Should().Be(FixedAssetStatus.Capitalized);
        var lines = await JournalLinesAsync(tenantId, capitalized.CapitalizationJournalEntryId!.Value);
        lines.Should().HaveCount(2);
        lines.Single(line => line.ChartOfAccountId == setup.Accounts["1500"]).Debit.Should().Be(1200m);
        lines.Single(line => line.ChartOfAccountId == setup.Accounts["1000"]).Credit.Should().Be(1200m);

        var again = async () => await WithServiceAsync(tenantId, service =>
            service.CapitalizeAsync(setup.CompanyId, asset.Id, setup.Accounts["1000"], Actor));
        await again.Should().ThrowAsync<FinancePostingConflictException>();
    }

    [PostgreSqlFact]
    public async Task DepreciationRun_PostsEachDueMonth_AndRerunsReplayWithoutDoubleCharging()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var asset = await CapitalizedVanAsync(tenantId, setup);

        var first = await WithServiceAsync(tenantId, service =>
            service.RunDepreciationAsync(setup.CompanyId, MonthEnd(3), Actor));
        first.Postings.Should().HaveCount(3);
        first.Postings.Select(posting => posting.Amount).Should().AllBeEquivalentTo(100m);
        first.Postings.Should().OnlyContain(posting => !posting.Replayed);

        var rerun = await WithServiceAsync(tenantId, service =>
            service.RunDepreciationAsync(setup.CompanyId, MonthEnd(3), Actor));
        rerun.Postings.Should().HaveCount(3);
        rerun.Postings.Should().OnlyContain(posting => posting.Replayed);
        (await CountDepreciationJournalsAsync(tenantId, asset.Id)).Should().Be(3);

        await using (var context = _fixture.CreateContext(tenantId))
        {
            var receipts = await context.Set<FixedAssetDepreciationReceipt>()
                .OrderBy(receipt => receipt.PeriodIndex).ToArrayAsync(CancellationToken.None);
            receipts.Select(receipt => receipt.JournalEntryId)
                .Should().Equal(first.Postings.Select(posting => posting.JournalEntryId));
            receipts.Should().OnlyContain(receipt =>
                receipt.TenantId == tenantId && receipt.CompanyId == setup.CompanyId && receipt.FixedAssetId == asset.Id);
        }


        var position = await WithServiceAsync(tenantId, service => service.GetAsync(setup.CompanyId, asset.Id));
        position!.PostedDepreciationPeriods.Should().Be(3);
        position.AccumulatedDepreciation.Should().Be(300m);
        position.NetBookValue.Should().Be(900m);

        var yearEnd = await WithServiceAsync(tenantId, service =>
            service.RunDepreciationAsync(setup.CompanyId, MonthEnd(12), Actor));
        yearEnd.Postings.Where(posting => !posting.Replayed).Should().HaveCount(9);
        var closed = await WithServiceAsync(tenantId, service => service.GetAsync(setup.CompanyId, asset.Id));
        closed!.NetBookValue.Should().Be(0m);
    }

    [PostgreSqlFact]
    public async Task DepreciationRun_DoesNotGiveAnIdenticalGenericJournalAnOriginReceipt()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var asset = await CapitalizedVanAsync(tenantId, setup);
        var journal = await WithPostingAsync(tenantId, service => service.PostAsync(
            new JournalPostingRequest(setup.CompanyId, MonthEnd(1), "USD",
                $"Depreciation {asset.AssetCode} month 1", "FixedAsset",
                asset.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "Depreciate", 1,
                [new JournalLineInput(setup.Accounts["5300"], asset.Name, 100m, 0m),
                 new JournalLineInput(setup.Accounts["1590"], asset.Name, 0m, 100m)]), Actor));

        var run = await WithServiceAsync(tenantId, service =>
            service.RunDepreciationAsync(setup.CompanyId, MonthEnd(3), Actor));

        run.Postings[0].JournalEntryId.Should().Be(journal.JournalEntryId);
        run.Postings[0].Replayed.Should().BeTrue();
        await using var context = _fixture.CreateContext(tenantId);
        var receipt = await context.Set<FixedAssetDepreciationReceipt>().SingleAsync(row => row.PeriodIndex == 2, CancellationToken.None);
        receipt.PeriodIndex.Should().Be(2);
        receipt.JournalEntryId.Should().Be(run.Postings[1].JournalEntryId);

        var from = new DateOnly(Year(), 1, 1);
        var through = MonthEnd(3);
        int scopeId;
        await using (var tx = await context.Database.BeginTransactionAsync(CancellationToken.None))
        {
            var scope = new LedgerCashScope
            {
                TenantId = tenantId, CompanyId = setup.CompanyId, EffectiveFrom = from, EffectiveThrough = through
            };
            context.LedgerCashScopes.Add(scope);
            await context.SaveChangesAsync(CancellationToken.None);
            context.Add(new LedgerCashScopeAccount
            {
                LedgerCashScopeId = scope.Id, TenantId = tenantId, CompanyId = setup.CompanyId,
                ChartOfAccountId = setup.Accounts["1000"]
            });
            await context.SaveChangesAsync(CancellationToken.None);
            scope.IsPublished = true;
            await context.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
            scopeId = scope.Id;
        }

        var unverified = (await JournalLinesAsync(tenantId, journal.JournalEntryId)).Single(line => line.LineNumber == 1);
        var verified = await JournalLinesAsync(tenantId, receipt.JournalEntryId);
        var expense = verified.Single(line => line.LineNumber == 1);
        var counterLeg = verified.Single(line => line.LineNumber == 2);
        var cutoff = DateTimeOffset.UtcNow;
        var reader = new BankingFeedService(context, NullLogger<BankingFeedService>.Instance);
        var result = await reader.ReadReviewedCashBridgeEvidenceAsync(setup.CompanyId, from, through, cutoff,
            [unverified.Id, expense.Id], CancellationToken.None);
        result.CandidateLines.Single(line => line.JournalLineId == unverified.Id).DepreciationOrigin.Should().BeNull();
        result.CandidateLines.Single(line => line.JournalLineId == expense.Id).DepreciationOrigin
            .Should().Be(new CashBridgeDepreciationOrigin(asset.Id, 2));
        CashBridgePreview.Calculate(result, []).Adjustments.Should().BeEmpty();

        var page = await reader.ListDepreciationCandidatesAsync(setup.CompanyId, scopeId, from, through, 0, 1,
            CancellationToken.None);
        page!.Items.Should().ContainSingle().Which.LineId.Should().Be(expense.Id);
        page.NextAfterLineId.Should().Be(expense.Id);
        var next = await reader.ListDepreciationCandidatesAsync(setup.CompanyId, scopeId, from, through, expense.Id, 1,
            CancellationToken.None);
        next!.Items.Should().ContainSingle().Which.PeriodIndex.Should().Be(3);
        next.NextAfterLineId.Should().BeNull();
        (await reader.ListDepreciationCandidatesAsync(setup.CompanyId, scopeId, from, MonthEnd(1), 0, 5,
            CancellationToken.None))!.Items.Should().BeEmpty();
        (await reader.ListDepreciationCandidatesAsync(setup.CompanyId, scopeId, from, through.AddDays(1), 0, 5,
            CancellationToken.None)).Should().BeNull();
        var otherCompany = await CreateBareCompanyAsync(tenantId, "OTHER-ORIGIN");
        (await reader.ListDepreciationCandidatesAsync(otherCompany, scopeId, from, through, 0, 5,
            CancellationToken.None)).Should().BeNull();
        await using var foreign = _fixture.CreateContext($"fa-{Guid.NewGuid():N}");
        var foreignReader = new BankingFeedService(foreign, NullLogger<BankingFeedService>.Instance);
        (await foreignReader.ListDepreciationCandidatesAsync(setup.CompanyId, scopeId, from, through, 0, 5,
            CancellationToken.None)).Should().BeNull();
        (await reader.FindDepreciationCandidateAsync(setup.CompanyId, scopeId, from, through, expense.Id,
            CancellationToken.None)).Should().Be(page.Items.Single());
        foreach (var ineligible in new[] { unverified.Id, counterLeg.Id })
            (await reader.FindDepreciationCandidateAsync(setup.CompanyId, scopeId, from, through, ineligible,
                CancellationToken.None)).Should().BeNull();
        (await reader.FindDepreciationCandidateAsync(setup.CompanyId, scopeId, from, MonthEnd(1), expense.Id,
            CancellationToken.None)).Should().BeNull();
        (await reader.FindDepreciationCandidateAsync(otherCompany, scopeId, from, through, expense.Id,
            CancellationToken.None)).Should().BeNull();
        (await foreignReader.FindDepreciationCandidateAsync(setup.CompanyId, scopeId, from, through, expense.Id,
            CancellationToken.None)).Should().BeNull();
        var oversizedPage = async () => await reader.ListDepreciationCandidatesAsync(
            setup.CompanyId, scopeId, from, through, 0, 51, CancellationToken.None);
        await oversizedPage.Should().ThrowAsync<ArgumentException>();


        var requestId = Guid.NewGuid();
        var approved = await WriteReviewAsync(expense.Id, receipt.JournalEntryId, requestId: requestId);
        approved.RecordedAt.Should().BeAfter(cutoff);
        var revision = await WriteReviewAsync(expense.Id, receipt.JournalEntryId, previous: approved.Id);
        revision.RecordedAt.Should().BeAfter(approved.RecordedAt);
        revision.Approved.Should().BeFalse();

        var before = await ReadBridgeAsync(cutoff);
        before.Reviews.Should().BeEmpty();
        before.Preview.Adjustments.Should().BeEmpty();
        before.Preview.UnselectedCandidateLineIds.Should().BeEquivalentTo([unverified.Id, expense.Id]);

        var asApproved = await ReadBridgeAsync(approved.RecordedAt);
        asApproved.Reviews.Should().ContainSingle().Which.Should().Be(
            new DepreciationBridgeReview(expense.Id, approved.Id, true));
        asApproved.Preview.Adjustments.Should().ContainSingle().Which.Should().Be(
            new CashBridgePreviewAdjustment(expense.Id, expense.Debit));
        asApproved.Preview.UnselectedCandidateLineIds.Should().Equal(unverified.Id);
        asApproved.Preview.AdjustedAccrualSubtotal.Should().Be(asApproved.Preview.NetProfit + expense.Debit);

        var asRejected = await ReadBridgeAsync(revision.RecordedAt);
        asRejected.Reviews.Should().ContainSingle().Which.Should().Be(
            new DepreciationBridgeReview(expense.Id, revision.Id, false));
        asRejected.Preview.Adjustments.Should().BeEmpty();
        asRejected.Preview.NetProfit.Should().Be(asApproved.Preview.NetProfit);
        asRejected.Preview.ClassifiedOperatingCash.Should().Be(asApproved.Preview.ClassifiedOperatingCash);

        var periodBefore = await reader.ReadReviewedDepreciationPeriodAsync(setup.CompanyId, from, through, cutoff);
        var periodApproved = await reader.ReadReviewedDepreciationPeriodAsync(setup.CompanyId, from, through, approved.RecordedAt);
        var periodDeclined = await reader.ReadReviewedDepreciationPeriodAsync(setup.CompanyId, from, through, revision.RecordedAt);
        Assert.Equal((0L, 0L, 2L, 0m), (periodBefore.ApprovedLines, periodBefore.DeclinedLines,
            periodBefore.UnreviewedLines, periodBefore.ApprovedAddBack));
        Assert.Equal((1L, 0L, 1L, expense.Debit), (periodApproved.ApprovedLines, periodApproved.DeclinedLines,
            periodApproved.UnreviewedLines, periodApproved.ApprovedAddBack));
        Assert.Equal((0L, 1L, 1L, 0m), (periodDeclined.ApprovedLines, periodDeclined.DeclinedLines,
            periodDeclined.UnreviewedLines, periodDeclined.ApprovedAddBack));
        Assert.Equal(asApproved.Preview.AdjustedAccrualSubtotal, periodApproved.AdjustedAccrualSubtotal);
        Assert.Equal(asApproved.Preview.DifferenceToClassifiedOperatingCash, periodApproved.DifferenceToClassifiedOperatingCash);
        Assert.Equal(periodBefore.Reviewed.Classifications.Reconciliation.ClosingBalance,
            periodDeclined.Reviewed.Classifications.Reconciliation.ClosingBalance);
        Assert.Equal(0L, periodApproved.ReversedOriginalLines);
        Assert.Equal(0L, periodApproved.ReversalJournals);
        var january = await reader.ReadReviewedDepreciationPeriodAsync(setup.CompanyId, from, MonthEnd(1), revision.RecordedAt);
        Assert.Equal((0L, 0L, 0L, 0m), (january.ApprovedLines, january.DeclinedLines,
            january.UnreviewedLines, january.ApprovedAddBack));
        await Assert.ThrowsAsync<ReviewedCashScopeUnavailableException>(() =>
            foreignReader.ReadReviewedDepreciationPeriodAsync(setup.CompanyId, from, through, revision.RecordedAt));
        await Assert.ThrowsAsync<ReviewedCashScopeUnavailableException>(() =>
            reader.ReadReviewedDepreciationPeriodAsync(otherCompany, from, through, revision.RecordedAt));

        Task<RecordedDepreciationBridgePreview> ReadBridgeAsync(DateTimeOffset at) =>
            reader.ReadRecordedDepreciationBridgePreviewAsync(setup.CompanyId, from, through, at,
                [unverified.Id, expense.Id], CancellationToken.None);

        await AssertRefusedAsync(expense.Id, receipt.JournalEntryId, "23505");
        await AssertRefusedAsync(expense.Id, receipt.JournalEntryId, "23505", approved.Id);
        await AssertRefusedAsync(expense.Id, receipt.JournalEntryId, "23505", revision.Id, requestId);
        await AssertRefusedAsync(counterLeg.Id, receipt.JournalEntryId, "23514");
        await AssertRefusedAsync(unverified.Id, journal.JournalEntryId, "23514");
        await AssertRefusedAsync(unverified.Id, receipt.JournalEntryId, "23514");
        (await foreign.LedgerDepreciationReviews.AnyAsync(CancellationToken.None)).Should().BeFalse();

        var history = context.LedgerDepreciationReviews.Where(row => row.JournalLineId == expense.Id);
        (await history.CountAsync(CancellationToken.None)).Should().Be(2);
        var removeReviews = async () => await history.ExecuteDeleteAsync(CancellationToken.None);
        (await removeReviews.Should().ThrowAsync<Npgsql.PostgresException>()).Which.SqlState.Should().Be("55000");

        async Task<LedgerDepreciationReview> WriteReviewAsync(int line, int journalId,
            long? previous = null, Guid? requestId = null)
        {
            await using var writer = _fixture.CreateContext(tenantId);
            var review = new LedgerDepreciationReview
            {
                TenantId = tenantId, CompanyId = setup.CompanyId, LedgerCashScopeId = scopeId,
                JournalLineId = line, JournalEntryId = journalId, SupersedesReviewId = previous,
                RequestId = requestId ?? Guid.NewGuid(), ActorId = Actor,
                Reason = "Checked the exact depreciation debit", Approved = previous is null
            };
            writer.LedgerDepreciationReviews.Add(review);
            await writer.SaveChangesAsync(CancellationToken.None);
            return review;
        }

        async Task AssertRefusedAsync(int line, int journalId, string state,
            long? previous = null, Guid? requestId = null)
        {
            var write = async () => await WriteReviewAsync(line, journalId, previous, requestId);
            (await write.Should().ThrowAsync<DbUpdateException>()).Which.InnerException
                .Should().BeOfType<Npgsql.PostgresException>().Which.SqlState.Should().Be(state);
        }

        // Even if a current chart reclassifies the counter-leg, it is not the posted expense leg.
        var contra = await context.ChartOfAccounts.SingleAsync(account => account.Id == counterLeg.ChartOfAccountId,
            CancellationToken.None);
        contra.AccountClass = AccountClass.Income;
        await context.SaveChangesAsync(CancellationToken.None);
        var otherLegResult = await reader.ReadReviewedCashBridgeEvidenceAsync(setup.CompanyId, from, through, cutoff,
            [counterLeg.Id], CancellationToken.None);
        otherLegResult.CandidateLines.Single().DepreciationOrigin.Should().BeNull();

        var expenseAccount = await context.ChartOfAccounts.SingleAsync(account => account.Id == expense.ChartOfAccountId,
            CancellationToken.None);
        expenseAccount.AccountClass = AccountClass.Income;
        await context.SaveChangesAsync(CancellationToken.None);
        Func<Task> staleApproval = () => ReadBridgeAsync(approved.RecordedAt);
        await staleApproval.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Recorded depreciation review no longer matches eligible evidence.");
    }

    [PostgreSqlFact]
    public async Task DepreciationReviewWriterRequiresSeparateAuthorityRechecksEvidenceAndAuditsExactlyOnce()
    {
        var tenant = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenant, "MAIN", mapAllRoles: true);
        await CapitalizedVanAsync(tenant, setup);
        var run = await WithServiceAsync(tenant, service => service.RunDepreciationAsync(setup.CompanyId, MonthEnd(1), Actor));
        var journal = run.Postings.Single().JournalEntryId;
        var line = (await JournalLinesAsync(tenant, journal)).Single(item => item.LineNumber == 1);
        var options = Options.Create(new IdentityOptions());
        var claims = options.Value.ClaimsIdentity;
        var id = Guid.NewGuid().ToString("N");
        var stamp = Guid.NewGuid().ToString("N");
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(claims.UserIdClaimType, id), new Claim(claims.SecurityStampClaimType, stamp),
            new Claim(claims.RoleClaimType, DepreciationReviewService.ReviewerRole), new Claim("tenant_id", tenant)
        ], IdentityConstants.ApplicationScheme));

        await using var db = _fixture.CreateContext(tenant);
        var scope = new LedgerCashScope
        {
            TenantId = tenant, CompanyId = setup.CompanyId,
            EffectiveFrom = new DateOnly(Year(), 1, 1), EffectiveThrough = MonthEnd(1)
        };
        await using (var tx = await db.Database.BeginTransactionAsync(CancellationToken.None))
        {
            db.LedgerCashScopes.Add(scope);
            await db.SaveChangesAsync(CancellationToken.None);
            db.Add(new LedgerCashScopeAccount
            {
                LedgerCashScopeId = scope.Id, TenantId = tenant, CompanyId = setup.CompanyId,
                ChartOfAccountId = setup.Accounts["1000"]
            });
            await db.SaveChangesAsync(CancellationToken.None);
            scope.IsPublished = true;
            await db.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }

        db.Users.Add(new ApplicationUser { TenantId = tenant, Id = id, UserName = id, SecurityStamp = stamp });
        await db.SaveChangesAsAsync(Actor, CancellationToken.None);
        var membership = new CompanyMembership
        {
            CompanyId = setup.CompanyId, UserId = id, Capabilities = CompanyCapability.Approve, IsActive = true
        };
        db.CompanyMemberships.Add(membership);
        await AddStoredRoleAsync(CashDecisionService.ClassifierRole);
        var tenantContext = new TenantContext();
        tenantContext.SetTenant(tenant);
        await using var provider = Provider();
        var writer = new DepreciationReviewService(provider.GetRequiredService<IServiceScopeFactory>(), tenantContext, options);
        var key = Guid.NewGuid();
        Task<long> Submit(Guid? request = null, long? previous = null, bool approved = true,
            int? journalId = null, string reason = "Matched posted evidence") =>
            writer.RecordAsync(principal, setup.CompanyId, scope.Id, line.Id, journalId ?? journal,
                request ?? key, previous, approved, reason, CancellationToken.None);

        Task<DepreciationCandidatePage?> List(int companyId, int pageSize = 25) =>
            writer.ListCandidatesAsync(principal, companyId, scope.Id, scope.EffectiveFrom,
                scope.EffectiveThrough, pageSize: pageSize, cancellationToken: CancellationToken.None);
        Task<RecordedDepreciationBridgePreview> Preview(int companyId, DateTimeOffset cutoff) =>
            writer.PreviewAsync(principal, companyId, scope.EffectiveFrom, scope.EffectiveThrough,
                cutoff, [line.Id], CancellationToken.None);

        Task<int?> FindScope(int companyId, DateOnly? through = null) =>
            writer.FindPublishedScopeAsync(principal, companyId, scope.EffectiveFrom,
                through ?? scope.EffectiveThrough, CancellationToken.None);

        Task<CashDecisionService.CompanyChoicePage> Companies(int after = 0) =>
            writer.ListReviewCompaniesAsync(principal, after, 1, CancellationToken.None);

        Task<DepreciationReviewContext?> Current(int companyId, int? journalId = null) =>
            writer.GetCurrentReviewAsync(principal, companyId, scope.Id, line.Id, journalId ?? journal,
                CancellationToken.None);

        Task<ReviewedDepreciationPeriod> Period(int companyId, DateTimeOffset cutoff) =>
            writer.ReadPeriodAsync(principal, companyId, scope.EffectiveFrom, scope.EffectiveThrough,
                cutoff, CancellationToken.None);

        // An approval grant, a stored cash role and an untrusted depreciation role claim do not suffice.
        Assert.Empty((await Companies()).Items);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => FindScope(setup.CompanyId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Current(setup.CompanyId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => List(setup.CompanyId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Preview(setup.CompanyId, DateTimeOffset.UtcNow));
        await AddStoredRoleAsync(DepreciationReviewService.ReviewerRole);
        // The stored role and ordinary approval alone cannot authorize depreciation review.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => List(setup.CompanyId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Preview(setup.CompanyId, DateTimeOffset.UtcNow));
        membership.Capabilities = CompanyCapability.ReviewDepreciation;
        await db.SaveChangesAsAsync(Actor, CancellationToken.None);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit());
        membership.Capabilities = CompanyCapability.Approve | CompanyCapability.ReviewDepreciation;
        await db.SaveChangesAsAsync(Actor, CancellationToken.None);
        Assert.Equal(setup.CompanyId, Assert.Single((await Companies()).Items).Id);
        Assert.Empty((await Companies(setup.CompanyId)).Items);
        Assert.Equal(scope.Id, await FindScope(setup.CompanyId));
        Assert.Null(await FindScope(setup.CompanyId, scope.EffectiveThrough.AddDays(1)));
        Assert.Equal(line.Id, Assert.Single((await List(setup.CompanyId))!.Items).LineId);
        await Assert.ThrowsAsync<ArgumentException>(() => List(setup.CompanyId, 51));
        var otherCompany = await CreateBareCompanyAsync(tenant, "REVIEW-OTHER");
        db.CompanyMemberships.Add(new CompanyMembership
        {
            CompanyId = otherCompany, UserId = id, Capabilities = CompanyCapability.Approve, IsActive = true
        });
        await db.SaveChangesAsAsync(Actor, CancellationToken.None);
        Assert.Null((await Companies()).NextAfterCompanyId);
        Assert.Equal(setup.CompanyId, Assert.Single((await Companies()).Items).Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => FindScope(otherCompany));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Period(otherCompany, DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Current(otherCompany));
        Assert.Null(await Current(setup.CompanyId, journal + 1000));
        var initial = Assert.IsType<DepreciationReviewContext>(await Current(setup.CompanyId));
        Assert.Equal(setup.CompanyId, initial.CompanyId);
        Assert.Equal(scope.Id, initial.ScopeId);
        Assert.Equal(line.Id, initial.Evidence.LineId);
        Assert.Equal(journal, initial.Evidence.JournalEntryId);
        Assert.Null(initial.Current);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => List(otherCompany));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Preview(otherCompany, DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(journalId: journal + 1000));

        await using (var failing = Provider(new FailDepreciationReviewAudit()))
        {
            var failedWriter = new DepreciationReviewService(
                failing.GetRequiredService<IServiceScopeFactory>(), tenantContext, options);
            await Assert.ThrowsAsync<InvalidOperationException>(() => failedWriter.RecordAsync(
                principal, setup.CompanyId, scope.Id, line.Id, journal, key, null, true, "Matched posted evidence",
                CancellationToken.None));
            Assert.False(await db.LedgerDepreciationReviews.AnyAsync(CancellationToken.None));
        }

        var first = await Task.WhenAll(Submit(), Submit(reason: " Matched posted evidence "));
        Assert.Equal(first[0], first[1]);
        var second = await Submit(Guid.NewGuid(), first[0], approved: false);
        Assert.NotEqual(first[0], second);
        var current = Assert.IsType<DepreciationLatestReview>((await Current(setup.CompanyId))!.Current);
        Assert.Equal(second, current.ReviewId);
        Assert.False(current.Approved);
        Assert.Equal(first[0], await Submit());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(approved: false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(Guid.NewGuid(), first[0]));
        Assert.Equal(2, await db.LedgerDepreciationReviews.CountAsync(CancellationToken.None));
        var audit = await db.AuditLogs.Where(row => row.Action == DepreciationReviewService.AuditAction)
            .ToArrayAsync(CancellationToken.None);
        Assert.Equal(2, audit.Length);
        Assert.All(audit, row => Assert.Equal(id, row.Username));

        var at = await db.LedgerDepreciationReviews.Where(row => row.Id == first[0])
            .Select(row => row.RecordedAt).SingleAsync(CancellationToken.None);
        var historicalPreview = await Preview(setup.CompanyId, at);
        Assert.Equal(first[0], Assert.Single(historicalPreview.Reviews).ReviewId);
        Assert.Single(historicalPreview.Preview.Adjustments);
        Assert.Equal(line.Debit, (await Period(setup.CompanyId, at)).ApprovedAddBack);

        membership.Capabilities = CompanyCapability.Approve;
        await db.SaveChangesAsAsync(Actor, CancellationToken.None);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => List(setup.CompanyId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Preview(setup.CompanyId, at));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Period(setup.CompanyId, at));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Current(setup.CompanyId));

        async Task AddStoredRoleAsync(string name)
        {
            var role = await db.Roles.SingleOrDefaultAsync(row => row.Name == name, CancellationToken.None);
            if (role is null)
            {
                role = new IdentityRole(name);
                db.Roles.Add(role);
            }
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = role.Id });
            await db.SaveChangesAsAsync(Actor, CancellationToken.None);
        }

        ServiceProvider Provider(params IInterceptor[] interceptors) => new ServiceCollection()
            .AddLogging().AddScoped<ITenantContext, TenantContext>()
            .AddScoped(services => _fixture.CreateContext(
                services.GetRequiredService<ITenantContext>().TenantId, null, interceptors))
            .BuildServiceProvider();
    }

    [PostgreSqlFact]
    public async Task ReviewerRoleAdministrationIsTenantScopedAuditedAndInvalidatesPriorSessions()
    {
        string tenant = $"fa-{Guid.NewGuid():N}";
        string foreignTenant = $"fa-{Guid.NewGuid():N}";
        string adminId = Guid.NewGuid().ToString("N");
        string targetId = Guid.NewGuid().ToString("N");
        string outsiderId = Guid.NewGuid().ToString("N");
        string stamp = Guid.NewGuid().ToString("N");
        const string originalTargetStamp = "test-stamp-before-role-change";
        await using var db = _fixture.CreateContext(tenant);
        await using var foreign = _fixture.CreateContext(foreignTenant);
        db.Users.AddRange(
            new ApplicationUser { Id = adminId, TenantId = tenant, UserName = adminId, SecurityStamp = stamp },
            new ApplicationUser { Id = targetId, TenantId = tenant, UserName = targetId, SecurityStamp = originalTargetStamp });
        foreign.Users.Add(new ApplicationUser { Id = outsiderId, TenantId = foreignTenant, UserName = outsiderId });
        await db.SaveChangesAsync(CancellationToken.None);
        await foreign.SaveChangesAsync(CancellationToken.None);

        await using var provider = RoleProvider();
        using var identityScope = provider.CreateScope();
        identityScope.ServiceProvider.GetRequiredService<ITenantContext>().SetTenant(tenant);
        var roles = identityScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        if (!await roles.RoleExistsAsync(AdminBootstrapService.AdministratorRole))
            Assert.True((await roles.CreateAsync(new IdentityRole(AdminBootstrapService.AdministratorRole))).Succeeded);
        var users = identityScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var administrator = await users.FindByIdAsync(adminId);
        var tenantContext = new TenantContext();
        tenantContext.SetTenant(tenant);
        var options = Options.Create(new IdentityOptions());
        var service = new DepreciationReviewerRoleService(provider.GetRequiredService<IServiceScopeFactory>(),
            tenantContext, options);
        ClaimsPrincipal Principal(string presentedStamp) => new(new ClaimsIdentity([
            new Claim(options.Value.ClaimsIdentity.UserIdClaimType, adminId),
            new Claim(options.Value.ClaimsIdentity.SecurityStampClaimType, presentedStamp),
            new Claim(options.Value.ClaimsIdentity.RoleClaimType, AdminBootstrapService.AdministratorRole),
            new Claim("tenant_id", tenant)
        ], IdentityConstants.ApplicationScheme));
        // A claimed admin role without the current stored role cannot grant access.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetAsync(Principal(stamp), targetId, true));
        Assert.True((await users.AddToRoleAsync(administrator!, AdminBootstrapService.AdministratorRole)).Succeeded);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetAsync(Principal("stale"), targetId, true));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetAsync(Principal(stamp), adminId, true));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.SetAsync(Principal(stamp), outsiderId, true));
        await using (var failing = RoleProvider(new FailDepreciationReviewAudit(
            DepreciationReviewerRoleService.AuditAction)))
        {
            var failedWriter = new DepreciationReviewerRoleService(
                failing.GetRequiredService<IServiceScopeFactory>(), tenantContext, options);
            await Assert.ThrowsAsync<InvalidOperationException>(() => failedWriter.SetAsync(Principal(stamp), targetId, true));
            Assert.False(await HasStoredRoleAsync());
            Assert.Equal(originalTargetStamp, await TargetStampAsync());
        }

        Assert.True(await service.SetAsync(Principal(stamp), targetId, true));
        Assert.False(await service.SetAsync(Principal(stamp), targetId, true));
        Assert.True(await HasStoredRoleAsync());
        var afterGrant = await TargetStampAsync();
        Assert.NotEqual(originalTargetStamp, afterGrant);
        Assert.False(await db.CompanyMemberships.AnyAsync(row => row.UserId == targetId, CancellationToken.None));
        Assert.True(await service.SetAsync(Principal(stamp), targetId, false));
        Assert.False(await service.SetAsync(Principal(stamp), targetId, false));
        Assert.False(await HasStoredRoleAsync());
        Assert.NotEqual(afterGrant, await TargetStampAsync());
        var audits = await db.AuditLogs.Where(row => row.Action == DepreciationReviewerRoleService.AuditAction)
            .ToArrayAsync(CancellationToken.None);
        Assert.Equal(2, audits.Length);
        Assert.All(audits, row => Assert.Equal(adminId, row.Username));

        ServiceProvider RoleProvider(params IInterceptor[] interceptors)
        {
            var services = new ServiceCollection().AddLogging().AddScoped<ITenantContext, TenantContext>()
                .AddScoped(sp => _fixture.CreateContext(sp.GetRequiredService<ITenantContext>().TenantId, null, interceptors));
            services.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<InventoryDbContext>();
            return services.BuildServiceProvider();
        }

        Task<string?> TargetStampAsync() => db.Users.AsNoTracking().Where(row => row.Id == targetId)
            .Select(row => row.SecurityStamp).SingleAsync(CancellationToken.None);

        Task<bool> HasStoredRoleAsync() => db.UserRoles.AsNoTracking().Where(row => row.UserId == targetId)
            .Join(db.Roles.AsNoTracking(), row => row.RoleId, role => role.Id, (_, role) => role.Name)
            .AnyAsync(name => name == DepreciationReviewService.ReviewerRole, CancellationToken.None);
    }

    [PostgreSqlFact]
    public async Task DepreciationCandidateApiRequiresBearerRoleAndBothExactCompanyGrants()
    {
        const string tenant = "test-tenant";
        string companyCode = $"RC{Guid.NewGuid():N}"[..10];
        var setup = await CreateCompanyAsync(tenant, companyCode, mapAllRoles: true);
        var foreign = await CreateBareCompanyAsync($"fa-{Guid.NewGuid():N}", "FOREIGN");
        await CapitalizedVanAsync(tenant, setup);
        var run = await WithServiceAsync(tenant, s => s.RunDepreciationAsync(setup.CompanyId, MonthEnd(1), Actor));
        var journal = run.Postings.Single().JournalEntryId;
        var line = (await JournalLinesAsync(tenant, journal)).Single(item => item.LineNumber == 1);

        await using var db = _fixture.CreateContext(tenant);
        var scope = new LedgerCashScope
        {
            TenantId = tenant, CompanyId = setup.CompanyId,
            EffectiveFrom = new DateOnly(Year(), 1, 1), EffectiveThrough = MonthEnd(1)
        };
        await using (var tx = await db.Database.BeginTransactionAsync(CancellationToken.None))
        {
            db.LedgerCashScopes.Add(scope);
            await db.SaveChangesAsync(CancellationToken.None);
            db.Add(new LedgerCashScopeAccount
            {
                LedgerCashScopeId = scope.Id, TenantId = tenant, CompanyId = setup.CompanyId,
                ChartOfAccountId = setup.Accounts["1000"]
            });
            await db.SaveChangesAsync(CancellationToken.None);
            scope.IsPublished = true;
            await db.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }

        string id = Guid.NewGuid().ToString("N");
        var user = new ApplicationUser
        {
            TenantId = tenant, Id = id, UserName = id, SecurityStamp = Guid.NewGuid().ToString("N")
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(CancellationToken.None);
        var grant = new CompanyMembership
        {
            CompanyId = setup.CompanyId, UserId = id, Capabilities = CompanyCapability.Approve, IsActive = true
        };
        db.CompanyMemberships.Add(grant);
        await db.SaveChangesAsync(CancellationToken.None);
        using var app = new PostgreSqlOrganizationApiFactory(_fixture);
        using var anonymous = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var authenticated = app.CreateClientForUser(user, DepreciationReviewService.ReviewerRole);
        string Route(int company, int scopeId, int size = 25, int after = 0) =>
            FormattableString.Invariant($"/api/v1/companies/{company}/depreciation-review/scopes/{scopeId}/candidates?fromDate={scope.EffectiveFrom:yyyy-MM-dd}&throughDate={scope.EffectiveThrough:yyyy-MM-dd}&pageSize={size}&afterLineId={after}");
        string path = Route(setup.CompanyId, scope.Id);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(path)).StatusCode);
        var stored = await db.Roles.SingleOrDefaultAsync(row => row.Name == DepreciationReviewService.ReviewerRole,
            CancellationToken.None);
        if (stored is null)
        {
            stored = new IdentityRole(DepreciationReviewService.ReviewerRole)
            {
                NormalizedName = DepreciationReviewService.ReviewerRole.ToUpperInvariant()
            };
            db.Roles.Add(stored);
        }
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = stored.Id });
        await db.SaveChangesAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(path)).StatusCode);

        grant.Capabilities |= CompanyCapability.ReviewDepreciation;
        await db.SaveChangesAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(Route(foreign, scope.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await authenticated.GetAsync(Route(setup.CompanyId, scope.Id, 51))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await authenticated.GetAsync(Route(setup.CompanyId, int.MaxValue))).StatusCode);
        using var response = await authenticated.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var payload = await response.Content.ReadFromJsonAsync<ApiResponse<DepreciationCandidatePage>>();
        Assert.NotNull(payload?.Data);
        Assert.Equal(line.Id, Assert.Single(payload.Data.Items).LineId);
        Assert.Null(payload.Data.NextAfterLineId);
        using var endPage = await authenticated.GetAsync(Route(setup.CompanyId, scope.Id, after: line.Id));
        Assert.Equal(HttpStatusCode.OK, endPage.StatusCode);
        Assert.Empty((await endPage.Content.ReadFromJsonAsync<ApiResponse<DepreciationCandidatePage>>())!.Data!.Items);
        Assert.False(await db.LedgerDepreciationReviews.AnyAsync(CancellationToken.None));

        string PreviewRoute(int company, int scopeId, DateTimeOffset cutoff, int lineId) =>
            FormattableString.Invariant($"/api/v1/companies/{company}/depreciation-review/scopes/{scopeId}/preview?fromDate={scope.EffectiveFrom:yyyy-MM-dd}&throughDate={scope.EffectiveThrough:yyyy-MM-dd}&cutoff={cutoff.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'}&lineIds={lineId}");

        var before = DateTimeOffset.UtcNow.AddMinutes(-1);
        string previewPath = PreviewRoute(setup.CompanyId, scope.Id, before, line.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(previewPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await authenticated.GetAsync(PreviewRoute(foreign, scope.Id, before, line.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await authenticated.GetAsync(previewPath + $"&lineIds={line.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await authenticated.GetAsync(previewPath.Replace("Z&lineIds", "&lineIds"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await authenticated.GetAsync(PreviewRoute(setup.CompanyId, int.MaxValue, before, line.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await authenticated.GetAsync(PreviewRoute(setup.CompanyId, scope.Id, before, int.MaxValue))).StatusCode);

        using var unread = await authenticated.GetAsync(previewPath);
        Assert.Equal(HttpStatusCode.OK, unread.StatusCode);
        Assert.True(unread.Headers.CacheControl?.NoStore);
        var unreviewed = (await unread.Content.ReadFromJsonAsync<ApiResponse<RecordedDepreciationBridgePreview>>())!.Data!;
        Assert.Empty(unreviewed.Reviews);
        Assert.Empty(unreviewed.Preview.Adjustments);
        Assert.Equal(line.Id, Assert.Single(unreviewed.Preview.UnselectedCandidateLineIds));
        Assert.False(await db.LedgerDepreciationReviews.AnyAsync(CancellationToken.None));

        var retained = new LedgerDepreciationReview
        {
            TenantId = tenant, CompanyId = setup.CompanyId, LedgerCashScopeId = scope.Id,
            JournalLineId = line.Id, JournalEntryId = journal, ActorId = id,
            RequestId = Guid.NewGuid(), Approved = true, Reason = "Synthetic private review note"
        };
        db.LedgerDepreciationReviews.Add(retained);
        await db.SaveChangesAsync(CancellationToken.None);
        using var accepted = await authenticated.GetAsync(
            PreviewRoute(setup.CompanyId, scope.Id, DateTimeOffset.UtcNow.AddMinutes(1), line.Id));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var json = await accepted.Content.ReadAsStringAsync();
        Assert.DoesNotContain(retained.Reason, json, StringComparison.Ordinal);
        Assert.DoesNotContain(id, json, StringComparison.Ordinal);
        var applied = (await accepted.Content.ReadFromJsonAsync<ApiResponse<RecordedDepreciationBridgePreview>>())!.Data!;
        Assert.True(Assert.Single(applied.Reviews).Approved);
        Assert.Equal(line.Id, Assert.Single(applied.Preview.Adjustments).JournalLineId);
        using var historical = await authenticated.GetAsync(previewPath);
        Assert.Equal(HttpStatusCode.OK, historical.StatusCode);
        Assert.Empty((await historical.Content.ReadFromJsonAsync<ApiResponse<RecordedDepreciationBridgePreview>>())!.Data!.Reviews);
        Assert.Equal(1, await db.LedgerDepreciationReviews.CountAsync(CancellationToken.None));

        grant.Capabilities = CompanyCapability.Approve;
        await db.SaveChangesAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await authenticated.GetAsync(previewPath)).StatusCode);
    }

    private sealed class FailDepreciationReviewAudit(string action = DepreciationReviewService.AuditAction)
        : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AuditLog>().Any(entry =>
                entry.State == EntityState.Added && entry.Entity.Action == action))
                throw new InvalidOperationException("Synthetic depreciation receipt failure.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [PostgreSqlFact]
    public async Task DepreciationOrigin_CannotBeDeletedOrLinkToAnotherCompany()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var other = await CreateCompanyAsync(tenantId, "OTHER", mapAllRoles: true);
        var asset = await CapitalizedVanAsync(tenantId, setup);
        var otherAsset = await CapitalizedVanAsync(tenantId, other);
        await WithServiceAsync(tenantId, service => service.RunDepreciationAsync(setup.CompanyId, MonthEnd(1), Actor));

        await using var context = _fixture.CreateContext(tenantId);
        var receipts = context.Set<FixedAssetDepreciationReceipt>();
        var remove = async () => await receipts.ExecuteDeleteAsync(CancellationToken.None);
        (await remove.Should().ThrowAsync<Npgsql.PostgresException>()).Which.SqlState.Should().Be("55000");

        // A different company's valid, unclaimed journal cannot be linked to this asset.
        receipts.Add(new FixedAssetDepreciationReceipt
        {
            JournalEntryId = otherAsset.CapitalizationJournalEntryId!.Value,
            CompanyId = setup.CompanyId,
            TenantId = tenantId,
            FixedAssetId = asset.Id,
            PeriodIndex = 2
        });
        var insert = async () => await context.SaveChangesAsync(CancellationToken.None);
        (await insert.Should().ThrowAsync<DbUpdateException>()).Which.InnerException
            .Should().BeOfType<Npgsql.PostgresException>().Which.SqlState.Should().Be("23503");

        await using var otherTenant = _fixture.CreateContext($"fa-{Guid.NewGuid():N}");
        (await otherTenant.Set<FixedAssetDepreciationReceipt>().AnyAsync(CancellationToken.None)).Should().BeFalse();
    }

    [PostgreSqlFact]
    public async Task DepreciationRun_WhenLaterMonthFails_RollsBackNewJournalAndReceipt()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        await CapitalizedVanAsync(tenantId, setup);
        await using (var context = _fixture.CreateContext(tenantId))
        {
            var day = MonthEnd(2);
            var period = await context.FiscalPeriods.SingleAsync(row =>
                row.CompanyId == setup.CompanyId && row.StartDate <= day && row.EndDate >= day, CancellationToken.None);
            await new FiscalCalendarService(context, new UnitOfWork(context), NullLogger<FiscalCalendarService>.Instance)
                .ClosePeriodAsync(setup.CompanyId, period.Id, Actor);
        }

        var run = async () => await WithServiceAsync(tenantId, service =>
            service.RunDepreciationAsync(setup.CompanyId, MonthEnd(2), Actor));
        await run.Should().ThrowAsync<FinancePostingValidationException>();

        (await CountAllDepreciationJournalsAsync(tenantId)).Should().Be(0);
        await using var read = _fixture.CreateContext(tenantId);
        (await read.Set<FixedAssetDepreciationReceipt>().AnyAsync(CancellationToken.None)).Should().BeFalse();
    }

    [PostgreSqlFact]
    public async Task Disposal_RequiresDepreciationThroughTheDisposalDate()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var asset = await CapitalizedVanAsync(tenantId, setup);

        var early = async () => await WithServiceAsync(tenantId, service => service.DisposeAsync(
            setup.CompanyId, asset.Id, MonthEnd(3), 1000m, setup.Accounts["1000"], "Sold to a dealer", Actor));

        (await early.Should().ThrowAsync<FinancePostingConflictException>())
            .WithMessage("*posted for 0 of 3 months*");
    }

    [PostgreSqlFact]
    public async Task Disposal_WithProceedsAboveNetBookValue_PostsTheGainAndStaysBalanced()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var asset = await CapitalizedVanAsync(tenantId, setup);
        await WithServiceAsync(tenantId, service => service.RunDepreciationAsync(setup.CompanyId, MonthEnd(3), Actor));

        var disposed = await WithServiceAsync(tenantId, service => service.DisposeAsync(
            setup.CompanyId, asset.Id, MonthEnd(3), 1000m, setup.Accounts["1000"], "Sold to a dealer", Actor));

        disposed.Status.Should().Be(FixedAssetStatus.Disposed);
        disposed.DisposalProceeds.Should().Be(1000m);
        var lines = await JournalLinesAsync(tenantId, disposed.DisposalJournalEntryId!.Value);
        lines.Single(line => line.ChartOfAccountId == setup.Accounts["1000"]).Debit.Should().Be(1000m);
        lines.Single(line => line.ChartOfAccountId == setup.Accounts["1590"]).Debit.Should().Be(300m);
        lines.Single(line => line.ChartOfAccountId == setup.Accounts["1500"]).Credit.Should().Be(1200m);
        lines.Single(line => line.ChartOfAccountId == setup.Accounts["4900"]).Credit.Should().Be(100m);
        lines.Sum(line => line.Debit).Should().Be(lines.Sum(line => line.Credit));

        var trialBalance = await WithPostingAsync(tenantId, service => service.GetTrialBalanceAsync(setup.CompanyId, null, null));
        trialBalance.TotalDebit.Should().Be(trialBalance.TotalCredit);
    }

    [PostgreSqlFact]
    public async Task Disposal_WithProceedsBelowNetBookValue_PostsTheLoss()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var asset = await CapitalizedVanAsync(tenantId, setup);
        await WithServiceAsync(tenantId, service => service.RunDepreciationAsync(setup.CompanyId, MonthEnd(3), Actor));

        var disposed = await WithServiceAsync(tenantId, service => service.DisposeAsync(
            setup.CompanyId, asset.Id, MonthEnd(3), 500m, setup.Accounts["1000"], "Scrapped after damage", Actor));

        var lines = await JournalLinesAsync(tenantId, disposed.DisposalJournalEntryId!.Value);
        lines.Single(line => line.ChartOfAccountId == setup.Accounts["5900"]).Debit.Should().Be(400m);
        lines.Should().NotContain(line => line.ChartOfAccountId == setup.Accounts["4900"]);
        lines.Sum(line => line.Debit).Should().Be(lines.Sum(line => line.Credit));
    }

    [PostgreSqlFact]
    public async Task DisposedAsset_IsNeverDepreciatedAgain()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var asset = await CapitalizedVanAsync(tenantId, setup);
        await WithServiceAsync(tenantId, service => service.RunDepreciationAsync(setup.CompanyId, MonthEnd(3), Actor));
        await WithServiceAsync(tenantId, service => service.DisposeAsync(
            setup.CompanyId, asset.Id, MonthEnd(3), 1000m, setup.Accounts["1000"], "Sold", Actor));

        var later = await WithServiceAsync(tenantId, service =>
            service.RunDepreciationAsync(setup.CompanyId, MonthEnd(12), Actor));

        later.Postings.Should().NotContain(posting => posting.FixedAssetId == asset.Id);
        (await CountDepreciationJournalsAsync(tenantId, asset.Id)).Should().Be(3);
    }

    [PostgreSqlFact]
    public async Task DepreciationJournal_CannotBeReversedGenerically()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        await CapitalizedVanAsync(tenantId, setup);
        var run = await WithServiceAsync(tenantId, service =>
            service.RunDepreciationAsync(setup.CompanyId, MonthEnd(1), Actor));
        var journalId = run.Postings.Single().JournalEntryId;

        var reverse = async () => await WithPostingAsync(tenantId, service => service.ReverseAsync(
            new ReverseJournalRequest(setup.CompanyId, journalId, "Wrong month", MonthEnd(1)), Actor));

        (await reverse.Should().ThrowAsync<FinancePostingConflictException>())
            .WithMessage("*fixed-asset workflow*");
    }

    [PostgreSqlFact]
    public async Task DepreciationRun_WithAnUnmappedRole_FailsAndPostsNothing()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: false);
        await CapitalizedVanAsync(tenantId, setup);

        var run = async () => await WithServiceAsync(tenantId, service =>
            service.RunDepreciationAsync(setup.CompanyId, MonthEnd(3), Actor));

        (await run.Should().ThrowAsync<FinancePostingValidationException>())
            .WithMessage("*DepreciationExpense*");
        (await CountAllDepreciationJournalsAsync(tenantId)).Should().Be(0);
    }

    [PostgreSqlFact]
    public async Task Assets_AreInvisibleToOtherCompanies()
    {
        var tenantId = $"fa-{Guid.NewGuid():N}";
        var setup = await CreateCompanyAsync(tenantId, "MAIN", mapAllRoles: true);
        var asset = await WithServiceAsync(tenantId, service => service.RegisterAsync(Van(setup.CompanyId), Actor));
        var otherCompanyId = await CreateBareCompanyAsync(tenantId, "OTHER");

        var position = await WithServiceAsync(tenantId, service => service.GetAsync(otherCompanyId, asset.Id));
        position.Should().BeNull();

        var capitalize = async () => await WithServiceAsync(tenantId, service =>
            service.CapitalizeAsync(otherCompanyId, asset.Id, setup.Accounts["1000"], Actor));
        (await capitalize.Should().ThrowAsync<FinancePostingValidationException>()).WithMessage("*not found in this company*");
    }

    private static int Year() => DateTime.UtcNow.Year;

    private static DateOnly MonthEnd(int month) =>
        new(Year(), month, DateTime.DaysInMonth(Year(), month));

    private static RegisterFixedAssetRequest Van(int companyId) => new(
        companyId,
        "FA-001",
        "Delivery van",
        new DateOnly(Year(), 1, 1),
        new DateOnly(Year(), 1, 1),
        1200m,
        0m,
        12);

    private async Task<FixedAsset> CapitalizedVanAsync(string tenantId, CompanySetup setup)
    {
        var asset = await WithServiceAsync(tenantId, service => service.RegisterAsync(Van(setup.CompanyId), Actor));
        return await WithServiceAsync(tenantId, service =>
            service.CapitalizeAsync(setup.CompanyId, asset.Id, setup.Accounts["1000"], Actor));
    }

    private sealed record CompanySetup(int CompanyId, Dictionary<string, int> Accounts);

    private async Task<CompanySetup> CreateCompanyAsync(string tenantId, string code, bool mapAllRoles)
    {
        var companyId = await CreateBareCompanyAsync(tenantId, code);
        var accounts = new Dictionary<string, int>();
        await using (var context = _fixture.CreateContext(tenantId))
        {
            var definitions = new[]
            {
                ("1000", "Bank", "Asset", AccountClass.Asset),
                ("1500", "Fixed Assets", "Asset", AccountClass.Asset),
                ("1590", "Accumulated Depreciation", "Asset", AccountClass.Asset),
                ("4900", "Gain on Disposal", "Income", AccountClass.Income),
                ("5300", "Depreciation Expense", "Expense", AccountClass.Expense),
                ("5900", "Loss on Disposal", "Expense", AccountClass.Expense),
                ("9000", "Summary", "Summary", (AccountClass?)null)
            };
            foreach (var (accountCode, name, type, accountClass) in definitions)
            {
                var account = new ChartOfAccount
                {
                    CompanyId = companyId,
                    AccountCode = accountCode,
                    Name = name,
                    AccountType = type,
                    IsGroupAccount = accountClass is null,
                    AccountClass = accountClass,
                    IsActive = true
                };
                context.ChartOfAccounts.Add(account);
                await context.SaveChangesAsAsync(Actor);
                accounts[accountCode] = account.Id;
            }

            // Capitalization always needs the cost role; depreciation and disposal roles are optional so a
            // test can prove that a missing role fails the whole operation.
            var roles = new[]
            {
                (AccountPostingRole.FixedAssets, "1500"),
                (AccountPostingRole.AccumulatedDepreciation, "1590"),
                (AccountPostingRole.DepreciationExpense, "5300"),
                (AccountPostingRole.GainOnDisposal, "4900"),
                (AccountPostingRole.LossOnDisposal, "5900")
            };
            foreach (var (role, accountCode) in mapAllRoles ? roles : roles.Take(1))
            {
                context.CompanyAccountMappings.Add(new CompanyAccountMapping
                {
                    CompanyId = companyId,
                    Role = role,
                    ChartOfAccountId = accounts[accountCode],
                    IsActive = true
                });
            }
            await context.SaveChangesAsAsync(Actor);
        }

        await using (var context = _fixture.CreateContext(tenantId))
        {
            var unitOfWork = new UnitOfWork(context);
            await new FiscalCalendarService(context, unitOfWork, NullLogger<FiscalCalendarService>.Instance)
                .CreateFiscalYearAsync(
                    new CreateFiscalYearRequest(companyId, $"FY{Year()}", new DateOnly(Year(), 1, 1), new DateOnly(Year(), 12, 31)),
                    Actor);
        }

        return new CompanySetup(companyId, accounts);
    }

    private async Task<int> CreateBareCompanyAsync(string tenantId, string code)
    {
        await using var context = _fixture.CreateContext(tenantId);
        var company = new Company { Code = code, LegalName = $"{code} Legal Name", BaseCurrency = "USD", IsActive = true };
        context.Companies.Add(company);
        await context.SaveChangesAsAsync(Actor);
        return company.Id;
    }

    private async Task<List<JournalLine>> JournalLinesAsync(string tenantId, int journalEntryId)
    {
        await using var context = _fixture.CreateContext(tenantId);
        return await context.JournalLines
            .Where(line => line.JournalEntryId == journalEntryId)
            .ToListAsync(CancellationToken.None);
    }

    private async Task<int> CountDepreciationJournalsAsync(string tenantId, int fixedAssetId)
    {
        await using var context = _fixture.CreateContext(tenantId);
        var key = fixedAssetId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return await context.JournalEntries.CountAsync(entry =>
            entry.SourceDocumentType == "FixedAsset" &&
            entry.SourceDocumentId == key &&
            entry.SourceAction == "Depreciate",
            CancellationToken.None);
    }

    private async Task<int> CountAllDepreciationJournalsAsync(string tenantId)
    {
        await using var context = _fixture.CreateContext(tenantId);
        return await context.JournalEntries.CountAsync(entry => entry.SourceAction == "Depreciate", CancellationToken.None);
    }

    private async Task<T> WithServiceAsync<T>(string tenantId, Func<FixedAssetService, Task<T>> action)
    {
        await using var context = _fixture.CreateContext(tenantId);
        var unitOfWork = new UnitOfWork(context);
        var journal = BuildJournal(context, unitOfWork);
        var service = new FixedAssetService(
            context,
            unitOfWork,
            journal,
            new AccountPostingPolicyService(context),
            NullLogger<FixedAssetService>.Instance);
        return await action(service);
    }

    private async Task<T> WithPostingAsync<T>(string tenantId, Func<JournalPostingService, Task<T>> action)
    {
        await using var context = _fixture.CreateContext(tenantId);
        var unitOfWork = new UnitOfWork(context);
        return await action(BuildJournal(context, unitOfWork));
    }

    private static JournalPostingService BuildJournal(InventoryDbContext context, UnitOfWork unitOfWork) =>
        new(
            context,
            unitOfWork,
            new FiscalCalendarService(context, unitOfWork, NullLogger<FiscalCalendarService>.Instance),
            new DocumentNumberService(context, unitOfWork),
            NullLogger<JournalPostingService>.Instance);
}
