using Merconiq.Core.Exceptions;
using FluentAssertions;
using Merconiq.Core.Entities;
using Merconiq.Core.Interfaces;
using Merconiq.Core.Models;
using Merconiq.Core.Services;
using Merconiq.Infrastructure.Data;
using Merconiq.Infrastructure.Services;
using Merconiq.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Merconiq.Tests.Integration;

/// <summary>
/// Relational acceptance for account-hierarchy rollups in the income statement and balance sheet.
/// Group subtotals must sum the posted, same-class leaves beneath them at every depth, stay scoped
/// to one company, and never change the statement totals they summarize. Requires real PostgreSQL
/// semantics and is skipped unless RUN_POSTGRES_TESTS=true.
/// </summary>
[Collection(PostgreSqlIntegrationCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class FinanceStatementRollupsPostgreSqlTests
{
    private const string Actor = "statement-rollup-tester";

    private readonly PostgreSqlIntegrationFixture _fixture;

    public FinanceStatementRollupsPostgreSqlTests(PostgreSqlIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [PostgreSqlFact]
    public async Task ProfitAndLoss_RollsNestedGroupsIntoEveryAncestorWithDepth()
    {
        var tenantId = $"rollup-{Guid.NewGuid():N}";
        var companyId = await CreateCompanyAsync(tenantId, "MAIN");
        var accounts = await CreateChartAsync(tenantId, companyId);
        await CreateFiscalYearAsync(tenantId, companyId);
        var today = Today();

        await PostAsync(tenantId, companyId, today, "Opening equity", "OPEN",
            Line(accounts["1000"], 500m, 0m), Line(accounts["3000"], 0m, 500m));
        await PostAsync(tenantId, companyId, today, "Product sale", "SALE-1",
            Line(accounts["1000"], 300m, 0m), Line(accounts["4100"], 0m, 300m));
        await PostAsync(tenantId, companyId, today, "Consulting sale", "SALE-2",
            Line(accounts["1000"], 200m, 0m), Line(accounts["4210"], 0m, 200m));
        await PostAsync(tenantId, companyId, today, "Rent", "RENT-1",
            Line(accounts["5100"], 80m, 0m), Line(accounts["1000"], 0m, 80m));

        var statement = await WithStatementsAsync(tenantId, service => service.GetProfitAndLossAsync(companyId, today, today));

        statement.TotalIncome.Should().Be(500m);
        statement.TotalExpenses.Should().Be(80m);
        statement.NetProfit.Should().Be(420m);
        statement.Rollups.Select(line => (line.AccountCode, line.Depth, line.Amount)).Should().Equal(
            ("4000", 0, 500m),
            ("4200", 1, 200m),
            ("5000", 0, 80m));
        statement.Rollups.Single(line => line.AccountCode == "4200").ParentChartOfAccountId
            .Should().Be(accounts["4000"]);
    }

    [PostgreSqlFact]
    public async Task BalanceSheet_RollsAssetGroupsAndBalancesWithRetainedProfit()
    {
        var tenantId = $"rollup-{Guid.NewGuid():N}";
        var companyId = await CreateCompanyAsync(tenantId, "MAIN");
        var accounts = await CreateChartAsync(tenantId, companyId);
        await CreateFiscalYearAsync(tenantId, companyId);
        var today = Today();

        await PostAsync(tenantId, companyId, today, "Opening equity", "OPEN",
            Line(accounts["1000"], 500m, 0m), Line(accounts["3000"], 0m, 500m));
        await PostAsync(tenantId, companyId, today, "Product sale", "SALE-1",
            Line(accounts["1000"], 300m, 0m), Line(accounts["4100"], 0m, 300m));
        await PostAsync(tenantId, companyId, today, "Rent", "RENT-1",
            Line(accounts["5100"], 80m, 0m), Line(accounts["1000"], 0m, 80m));

        var statement = await WithStatementsAsync(tenantId, service => service.GetBalanceSheetAsync(companyId, today));

        statement.Balances.Should().BeTrue();
        statement.TotalAssets.Should().Be(720m);
        statement.TotalEquity.Should().Be(500m);
        statement.NetProfit.Should().Be(220m);
        statement.Rollups.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new StatementRollupLine(
                accounts["1900"], "1900", "Current Assets", AccountClass.Asset, null, 0, 720m));
    }

    [PostgreSqlFact]
    public async Task Rollups_NeverIncludeAnotherCompanysPostingsOrAccounts()
    {
        var tenantId = $"rollup-{Guid.NewGuid():N}";
        var companyA = await CreateCompanyAsync(tenantId, "ALPHA");
        var companyB = await CreateCompanyAsync(tenantId, "BETA");
        var chartA = await CreateChartAsync(tenantId, companyA);
        var chartB = await CreateChartAsync(tenantId, companyB);
        await CreateFiscalYearAsync(tenantId, companyA);
        await CreateFiscalYearAsync(tenantId, companyB);
        var today = Today();

        await PostAsync(tenantId, companyA, today, "Sale A", "SALE-A",
            Line(chartA["1000"], 100m, 0m), Line(chartA["4100"], 0m, 100m));
        await PostAsync(tenantId, companyB, today, "Sale B", "SALE-B",
            Line(chartB["1000"], 999m, 0m), Line(chartB["4100"], 0m, 999m));

        var statementA = await WithStatementsAsync(tenantId, service => service.GetProfitAndLossAsync(companyA, today, today));

        statementA.Rollups.Single(line => line.AccountCode == "4000").Amount.Should().Be(100m);
        statementA.Rollups.Should().OnlyContain(line => line.ChartOfAccountId != chartB["4000"]);
    }

    [PostgreSqlFact]
    public async Task CashReconciliation_UsesExplicitAccountsAndExcludesInternalAndNoncashTransfers()
    {
        var tenantId = $"cash-flow-{Guid.NewGuid():N}";
        var companyId = await CreateCompanyAsync(tenantId, "CASH-FLOW");
        var accounts = await CreateChartAsync(tenantId, companyId);
        await CreateFiscalYearAsync(tenantId, companyId);
        var day = new DateOnly(Today().Year, 10, 15);

        await using var setup = _fixture.CreateContext(tenantId);
        ChartOfAccount Account(string code, string name, AccountClass accountClass) => new()
        {
            CompanyId = companyId, AccountCode = code, Name = name, AccountType = "Ledger", AccountClass = accountClass
        };
        var till = Account("1010", "Petty cash", AccountClass.Asset);
        var equipment = Account("1500", "Equipment", AccountClass.Asset);
        var borrowing = Account("2200", "Notes payable", AccountClass.Liability);
        setup.ChartOfAccounts.AddRange(till, equipment, borrowing);
        await setup.SaveChangesAsAsync(Actor);
        setup.CompanyAccountMappings.AddRange(
            new CompanyAccountMapping { CompanyId = companyId, Role = AccountPostingRole.Bank, ChartOfAccountId = accounts["1000"] },
            new CompanyAccountMapping { CompanyId = companyId, Role = AccountPostingRole.CashOnHand, ChartOfAccountId = till.Id });
        await setup.SaveChangesAsAsync(Actor);

        await PostAsync(tenantId, companyId, day.AddDays(-1), "Opening cash", "CF-OPEN",
            Line(accounts["1000"], 500m, 0m), Line(accounts["3000"], 0m, 500m));
        await PostAsync(tenantId, companyId, day, "Cash sale", "CF-SALE",
            Line(accounts["1000"], 120m, 0m), Line(accounts["4100"], 0m, 120m));
        await PostAsync(tenantId, companyId, day, "Borrowing proceeds", "CF-DEBT",
            Line(accounts["1000"], 1000m, 0m), Line(borrowing.Id, 0m, 1000m));
        await PostAsync(tenantId, companyId, day, "Transfer bank to petty cash", "CF-TRANSFER",
            Line(till.Id, 75m, 0m), Line(accounts["1000"], 0m, 75m));
        await PostAsync(tenantId, companyId, day, "Equipment financed without cash", "CF-ASSET",
            Line(equipment.Id, 300m, 0m), Line(borrowing.Id, 0m, 300m));
        await PostAsync(tenantId, companyId, day, "Cash equipment purchase and debt proceeds in one journal", "CF-MIXED",
            Line(equipment.Id, 40m, 0m), Line(accounts["1000"], 0m, 40m),
            Line(till.Id, 40m, 0m), Line(borrowing.Id, 0m, 40m));

        await using var context = _fixture.CreateContext(tenantId);
        var service = new BankingFeedService(context, NullLogger<BankingFeedService>.Instance);
        await PostAsync(tenantId, companyId, day.AddDays(1), "Later cash sale", "CF-LATER",
            Line(accounts["1000"], 20m, 0m), Line(accounts["4100"], 0m, 20m));

        var report = await service.ReconcileLedgerCashAsync(companyId, day, day,
            [till.Id, accounts["1000"], till.Id]);
        report.AccountIds.Should().BeEquivalentTo(new[] { till.Id, accounts["1000"] });
        report.OpeningBalance.Should().Be(500m);
        report.NetMovement.Should().Be(1120m);
        report.ClosingBalance.Should().Be(1620m);

        var later = await service.ReconcileLedgerCashAsync(companyId, day.AddDays(1), day.AddDays(1),
            [till.Id, accounts["1000"]]);
        later.OpeningBalance.Should().Be(1620m);
        later.ClosingBalance.Should().Be(1640m);

        var detailed = await service.ReadLedgerCashEvidenceAsync(companyId, day, day,
            [till.Id, accounts["1000"], till.Id]);
        detailed.TenantId.Should().Be(tenantId);
        detailed.Reconciliation.Should().BeEquivalentTo(report);
        detailed.JournalMovements.Select(entry => (entry.CashDebit, entry.CashCredit)).Should()
            .Equal((120m, 0m), (1000m, 0m), (75m, 75m), (40m, 40m));
        detailed.JournalMovements.Where(entry => entry.NetMovement == 0m)
            .Select(entry => (entry.CashDebit, entry.JournalDebit, entry.IsEntirelyWithinCashScope))
            .Should().Equal((75m, 75m, true), (40m, 80m, false));
        var compound = detailed.JournalMovements.Single(entry => entry.JournalDebit == 80m);
        compound.CashLines.Select(line => (line.LineNumber, line.ChartOfAccountId, line.Debit, line.Credit))
            .Should().Equal((2, accounts["1000"], 0m, 40m), (3, till.Id, 40m, 0m));
        var ledgerLineIds = detailed.JournalMovements.SelectMany(entry => entry.CashLines)
            .Select(line => line.JournalLineId).ToArray();
        ledgerLineIds.Should().OnlyContain(id => id > 0);
        ledgerLineIds.Should().OnlyHaveUniqueItems();

        // The fixture author assigns these known synthetic movements. The calculator
        // itself receives only immutable line IDs and never guesses from amounts.
        var sale = detailed.JournalMovements[0].CashLines.Single();
        var loan = detailed.JournalMovements[1].CashLines.Single();
        var assignments = new Dictionary<int, LedgerCashCategory>
        {
            [sale.JournalLineId] = LedgerCashCategory.Operating,
            [loan.JournalLineId] = LedgerCashCategory.Financing
        };
        var incomplete = LedgerCashClassification.Calculate(detailed, assignments);
        incomplete.IsFullyClassified.Should().BeFalse();
        incomplete.Unclassified.Should().Be(new LedgerCashGross(40m, 40m));
        assignments[compound.CashLines[0].JournalLineId] = LedgerCashCategory.Investing;
        assignments[compound.CashLines[1].JournalLineId] = LedgerCashCategory.Financing;
        var classified = LedgerCashClassification.Calculate(detailed, assignments);
        classified.IsFullyClassified.Should().BeTrue();
        classified.Operating.Net.Should().Be(120m);
        classified.Investing.Net.Should().Be(-40m);
        classified.Financing.Net.Should().Be(1040m);
        classified.InternalTransfers.Should().Be(new LedgerCashGross(75m, 75m));
        classified.Reconciliation.ClosingBalance.Should().Be(1620m);

        detailed.JournalMovements.Should().OnlyContain(entry => entry.PostingDate == day && entry.ReversalOfJournalEntryId == null);

        var otherCompany = await CreateCompanyAsync(tenantId, "CASH-OTHER");
        var otherAccounts = await CreateChartAsync(tenantId, otherCompany);
        var foreignCompany = () => service.ReconcileLedgerCashAsync(companyId, day, day,
            [accounts["1000"], otherAccounts["1000"]]);
        await foreignCompany.Should().ThrowAsync<FinancePostingValidationException>();
        var nonAsset = () => service.ReconcileLedgerCashAsync(companyId, day, day, [borrowing.Id]);
        await nonAsset.Should().ThrowAsync<FinancePostingValidationException>();

        await using var foreignContext = _fixture.CreateContext($"other-{tenantId}");
        var foreignService = new BankingFeedService(foreignContext, NullLogger<BankingFeedService>.Instance);
        var foreignTenant = () => foreignService.ReconcileLedgerCashAsync(companyId, day, day, [till.Id]);
        await foreignTenant.Should().ThrowAsync<FinancePostingValidationException>();
        var foreignEvidence = () => foreignService.ReadLedgerCashEvidenceAsync(companyId, day, day, [till.Id]);
        await foreignEvidence.Should().ThrowAsync<FinancePostingValidationException>();
        var invalidEmptyWindow = () => service.ReadLedgerCashEvidenceAsync(companyId, day.AddDays(2), day.AddDays(2),
            [accounts["1000"], otherAccounts["1000"]]);
        await invalidEmptyWindow.Should().ThrowAsync<FinancePostingValidationException>();
    }

    [PostgreSqlFact]
    public async Task CashReconciliation_UsesReversalPostingDateWithoutRewritingOriginalPeriod()
    {
        var tenantId = $"cash-reversal-{Guid.NewGuid():N}";
        var companyId = await CreateCompanyAsync(tenantId, "CASH-REVERSAL");
        var accounts = await CreateChartAsync(tenantId, companyId);
        await CreateFiscalYearAsync(tenantId, companyId);
        var saleDate = new DateOnly(Today().Year, 10, 15);
        var reversalDate = saleDate.AddDays(1);
        var cashAccount = accounts["1000"];

        var posted = await WithPostingAsync(tenantId, service => service.PostAsync(
            new JournalPostingRequest(companyId, saleDate, "USD", "Cash receipt", "Manual",
                "CF-REVERSE-ORIGINAL", "Post", 1,
                [Line(cashAccount, 60m, 0m), Line(cashAccount, 60m, 0m),
                    Line(accounts["4100"], 0m, 120m)]), Actor));
        var request = new ReverseJournalRequest(companyId, posted.JournalEntryId, "Duplicate receipt", reversalDate);
        var reversal = await WithPostingAsync(tenantId, service => service.ReverseAsync(request, Actor));
        var replay = await WithPostingAsync(tenantId, service => service.ReverseAsync(request, Actor));
        replay.Replayed.Should().BeTrue();
        replay.JournalEntryId.Should().Be(reversal.JournalEntryId);

        await using var context = _fixture.CreateContext(tenantId);
        var service = new BankingFeedService(context, NullLogger<BankingFeedService>.Instance);
        var originalPeriod = await service.ReconcileLedgerCashAsync(companyId, saleDate, saleDate, [cashAccount]);
        var reversalPeriod = await service.ReconcileLedgerCashAsync(companyId, reversalDate, reversalDate, [cashAccount]);
        var combined = await service.ReconcileLedgerCashAsync(companyId, saleDate, reversalDate, [cashAccount]);

        (originalPeriod.OpeningBalance, originalPeriod.NetMovement, originalPeriod.ClosingBalance)
            .Should().Be((0m, 120m, 120m));
        (reversalPeriod.OpeningBalance, reversalPeriod.NetMovement, reversalPeriod.ClosingBalance)
            .Should().Be((120m, -120m, 0m));
        (combined.OpeningBalance, combined.NetMovement, combined.ClosingBalance)
            .Should().Be((0m, 0m, 0m));

        var detailed = await service.ReadLedgerCashEvidenceAsync(companyId, saleDate, reversalDate, [cashAccount]);
        detailed.Reconciliation.Should().BeEquivalentTo(combined);
        detailed.JournalMovements
            .Select(entry => (entry.JournalEntryId, entry.PostingDate, entry.ReversalOfJournalEntryId,
                entry.CashDebit, entry.CashCredit, entry.JournalDebit, entry.JournalCredit))
            .Should().Equal(
                (posted.JournalEntryId, saleDate, null, 120m, 0m, 120m, 120m),
                (reversal.JournalEntryId, reversalDate, posted.JournalEntryId, 0m, 120m, 120m, 120m));
        var originalLines = detailed.JournalMovements[0].CashLines;
        var reversalLines = detailed.JournalMovements[1].CashLines;
        originalLines.Should().HaveCount(2).And.OnlyContain(line => line.ReversalOfJournalLineId == null);
        reversalLines.Should().HaveCount(2);
        for (var index = 0; index < originalLines.Count; index++)
        {
            var originalLine = originalLines[index];
            var reversalLine = reversalLines[index];
            reversalLine.JournalLineId.Should().NotBe(originalLine.JournalLineId);
            reversalLine.ReversalOfJournalLineId.Should().Be(originalLine.JournalLineId);
            reversalLine.LineNumber.Should().Be(originalLine.LineNumber);
            reversalLine.ChartOfAccountId.Should().Be(originalLine.ChartOfAccountId);
            (reversalLine.Debit, reversalLine.Credit).Should().Be((originalLine.Credit, originalLine.Debit));
        }

        var reversalOnly = await service.ReadLedgerCashEvidenceAsync(companyId, reversalDate, reversalDate, [cashAccount]);
        reversalOnly.Reconciliation.Should().BeEquivalentTo(reversalPeriod);
        reversalOnly.JournalMovements.Should().ContainSingle().Which.CashLines
            .Select(line => line.ReversalOfJournalLineId)
            .Should().Equal(originalLines.Select(line => (int?)line.JournalLineId));

        var scope = new LedgerCashScopeRevision(1, tenantId, companyId, saleDate, reversalDate, [cashAccount]);
        var firstReview = new DateTimeOffset(reversalDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)).AddDays(1);
        var secondReview = firstReview.AddHours(1);
        LedgerCashReviewDecision[] history =
        [
            new(1, tenantId, companyId, scope.RevisionId, originalLines[0].JournalLineId, null, firstReview,
                LedgerCashCategory.Operating),
            new(2, tenantId, companyId, scope.RevisionId, originalLines[0].JournalLineId, 1, secondReview,
                LedgerCashCategory.Financing)
        ];
        var earlier = LedgerCashClassification.CalculateReviewedAsOf(detailed, scope, firstReview, history);
        var later = LedgerCashClassification.CalculateReviewedAsOf(detailed, scope, secondReview, history);
        earlier.Operating.Should().Be(new LedgerCashGross(60m, 0m));
        earlier.Financing.Should().Be(default(LedgerCashGross));
        later.Operating.Should().Be(default(LedgerCashGross));
        later.Financing.Should().Be(new LedgerCashGross(60m, 0m));
        later.Unclassified.Should().Be(new LedgerCashGross(60m, 120m));
        later.IsFullyClassified.Should().BeFalse();
        later.Reconciliation.Should().BeEquivalentTo(earlier.Reconciliation);

        // Even withdrawn decisions can't mask the fact that their underlying line is outside this report.
        LedgerCashReviewDecision[] withdrawn =
        [
            history[0],
            history[1] with { Category = null }
        ];
        var outsideWindow = () =>
            LedgerCashClassification.CalculateReviewedAsOf(reversalOnly, scope, secondReview, withdrawn);
        outsideWindow.Should().Throw<ArgumentException>().Where(e => e.ParamName == "reviewHistory");
        var onlyReversal = LedgerCashClassification.CalculateReviewedAsOf(reversalOnly, scope, secondReview, []);
        onlyReversal.Unclassified.Should().Be(new LedgerCashGross(0m, 120m));
    }

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow);

    private static JournalLineInput Line(int accountId, decimal debit, decimal credit) =>
        new(accountId, null, debit, credit);

    private async Task PostAsync(
        string tenantId,
        int companyId,
        DateOnly postingDate,
        string description,
        string sourceDocumentId,
        params JournalLineInput[] lines)
    {
        var request = new JournalPostingRequest(
            companyId, postingDate, "USD", description, "Manual", sourceDocumentId, "Post", 1, lines);
        await WithPostingAsync(tenantId, service => service.PostAsync(request, Actor));
    }

    /// <summary>
    /// Builds a classified chart with one nested income group, one nested expense group, a bank
    /// group, and leaves. Parents are attached through navigation properties so EF orders the inserts.
    /// </summary>
    private async Task<Dictionary<string, int>> CreateChartAsync(string tenantId, int companyId)
    {
        await using var context = _fixture.CreateContext(tenantId);
        var entities = new Dictionary<string, ChartOfAccount>();

        ChartOfAccount Add(string code, string name, AccountClass accountClass, bool isGroup, string? parentCode)
        {
            var account = new ChartOfAccount
            {
                CompanyId = companyId,
                AccountCode = code,
                Name = name,
                AccountType = isGroup ? "Summary" : "Ledger",
                IsGroupAccount = isGroup,
                AccountClass = accountClass,
                IsActive = true,
                ParentAccount = parentCode is null ? null : entities[parentCode]
            };
            entities[code] = account;
            context.ChartOfAccounts.Add(account);
            return account;
        }

        Add("1900", "Current Assets", AccountClass.Asset, isGroup: true, parentCode: null);
        Add("1000", "Bank", AccountClass.Asset, isGroup: false, parentCode: "1900");
        Add("3000", "Opening Equity", AccountClass.Equity, isGroup: false, parentCode: null);
        Add("4000", "Revenue", AccountClass.Income, isGroup: true, parentCode: null);
        Add("4100", "Product Sales", AccountClass.Income, isGroup: false, parentCode: "4000");
        Add("4200", "Service Sales", AccountClass.Income, isGroup: true, parentCode: "4000");
        Add("4210", "Consulting", AccountClass.Income, isGroup: false, parentCode: "4200");
        Add("5000", "Operating Expenses", AccountClass.Expense, isGroup: true, parentCode: null);
        Add("5100", "Rent", AccountClass.Expense, isGroup: false, parentCode: "5000");

        await context.SaveChangesAsAsync(Actor);
        return entities.ToDictionary(pair => pair.Key, pair => pair.Value.Id);
    }

    private async Task<int> CreateCompanyAsync(string tenantId, string code)
    {
        await using var context = _fixture.CreateContext(tenantId);
        var company = new Company
        {
            Code = code,
            LegalName = $"{code} Legal Name",
            BaseCurrency = "USD",
            IsActive = true
        };
        context.Companies.Add(company);
        await context.SaveChangesAsAsync(Actor);
        return company.Id;
    }

    private async Task CreateFiscalYearAsync(string tenantId, int companyId)
    {
        var year = Today().Year;
        await WithFiscalCalendarAsync(tenantId, calendar => calendar.CreateFiscalYearAsync(
            new CreateFiscalYearRequest(companyId, $"FY{year}", new DateOnly(year, 1, 1), new DateOnly(year, 12, 31)),
            Actor));
    }

    private async Task<T> WithPostingAsync<T>(string tenantId, Func<JournalPostingService, Task<T>> action)
    {
        var context = _fixture.CreateContext(tenantId);
        try
        {
            var unitOfWork = new UnitOfWork(context);
            var service = new JournalPostingService(
                context,
                unitOfWork,
                new FiscalCalendarService(context, unitOfWork, NullLogger<FiscalCalendarService>.Instance),
                new DocumentNumberService(context, unitOfWork),
                NullLogger<JournalPostingService>.Instance);
            return await action(service);
        }
        finally
        {
            await context.DisposeAsync();
        }
    }

    private async Task<T> WithFiscalCalendarAsync<T>(string tenantId, Func<FiscalCalendarService, Task<T>> action)
    {
        var context = _fixture.CreateContext(tenantId);
        try
        {
            var unitOfWork = new UnitOfWork(context);
            return await action(new FiscalCalendarService(context, unitOfWork, NullLogger<FiscalCalendarService>.Instance));
        }
        finally
        {
            await context.DisposeAsync();
        }
    }

    private async Task<T> WithStatementsAsync<T>(string tenantId, Func<FinanceStatementService, Task<T>> action)
    {
        var context = _fixture.CreateContext(tenantId);
        try
        {
            return await action(new FinanceStatementService(context));
        }
        finally
        {
            await context.DisposeAsync();
        }
    }
}
