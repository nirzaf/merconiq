using FluentAssertions;
using Merconiq.Core.Entities;
using Merconiq.Core.Exceptions;
using Merconiq.Core.Models;
using Merconiq.Infrastructure.Data;
using Merconiq.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Merconiq.Tests.Infrastructure;

public sealed class CommercialInvoiceScopeTests
{
    [Fact]
    public Task Commission_and_dunning_enforce_the_posted_invoice_scope()
    {
        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return VerifyAsync(tenantId => new InventoryDbContext(options, new TestTenantContext(tenantId)));
    }

    internal static async Task VerifyAsync(Func<string, InventoryDbContext> createContext)
    {
        const string actor = "commercial-scope-test";
        var suffix = Guid.NewGuid().ToString("N");
        var tenant = $"commercial-scope-{suffix}";
        await using var own = createContext(tenant);
        await using var foreign = createContext($"foreign-commercial-{suffix}");
        var authorized = await PostAsync(own, "OWN");
        var otherCompany = await PostAsync(own, "OTHER");
        var otherTenant = await PostAsync(foreign, "FOREIGN");

        // The same-tenant, different-company invoice is already tracked in own.
        var service = new CommercialLifecycleService(own, NullLogger<CommercialLifecycleService>.Instance);
        foreach (var invoiceId in new[] { otherCompany.Id, otherTenant.Id })
        {
            Func<Task> commission = () => service.AccrueCommissionAsync(
                new CalculateCommissionRequest(authorized.CompanyId, "Test partner", invoiceId, 5m), actor);
            Func<Task> notice = () => service.IssueDunningNoticeAsync(
                new IssueDunningNoticeRequest(authorized.CompanyId, invoiceId, DunningLevel.FirstReminder, 0m, 0m), actor);

            await commission.Should().ThrowAsync<FinancePostingValidationException>().WithMessage("SalesInvoice not found.");
            await notice.Should().ThrowAsync<FinancePostingValidationException>().WithMessage("SalesInvoice not found.");
        }

        Func<Task> excessive = () => service.AccrueCommissionAsync(
            new CalculateCommissionRequest(authorized.CompanyId, "Test partner", authorized.Id, 101m), actor);
        Func<Task> invalidFee = () => service.IssueDunningNoticeAsync(
            new IssueDunningNoticeRequest(authorized.CompanyId, authorized.Id, DunningLevel.FirstReminder, -1m, 0m), actor);
        await excessive.Should().ThrowAsync<FinancePostingValidationException>();
        await invalidFee.Should().ThrowAsync<FinancePostingValidationException>();

        var permitted = await service.AccrueCommissionAsync(
            new CalculateCommissionRequest(authorized.CompanyId, "Test partner", authorized.Id, 5m), actor);
        var reminder = await service.IssueDunningNoticeAsync(
            new IssueDunningNoticeRequest(authorized.CompanyId, authorized.Id, DunningLevel.FirstReminder, 0m, 0m), actor);

        permitted.CommissionAmount.Should().Be(5m);
        reminder.OutstandingAmount.Should().Be(100m);
        reminder.CustomerId.Should().Be(authorized.CustomerId);
        (await own.SalesPartnerCommissions.CountAsync(x => x.TenantId == tenant)).Should().Be(1);
        (await own.DunningNotices.CountAsync(x => x.TenantId == tenant)).Should().Be(1);

        async Task<SalesInvoice> PostAsync(InventoryDbContext db, string code)
        {
            var company = new Company { Code = code, LegalName = code, BaseCurrency = "USD", IsActive = true };
            var customer = new Customer { Company = company, CustomerCode = $"C-{code}", Name = code, IsActive = true };
            db.AddRange(company, customer);
            await db.SaveChangesAsAsync(actor);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var invoice = new SalesInvoice
            {
                CompanyId = company.Id,
                CustomerId = customer.Id,
                InvoiceNumber = $"INV-{code}",
                RequestKey = $"scope-{code}",
                RequestHash = new string('0', 64),
                InvoiceDate = today.AddDays(-10),
                PostingDate = today.AddDays(-10),
                DueDate = today.AddDays(-1),
                TotalValue = 100m,
                PostedAtUtc = DateTime.UtcNow,
                PostedBy = actor
            };
            db.SalesInvoices.Add(invoice);
            await db.SaveChangesAsAsync(actor);
            return invoice;
        }
    }
}
