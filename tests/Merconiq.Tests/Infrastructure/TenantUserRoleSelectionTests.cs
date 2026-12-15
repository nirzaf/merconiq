using Merconiq.Web.Security;
using Xunit;

namespace Merconiq.Tests.Infrastructure;

public sealed class TenantUserRoleSelectionTests
{
    [Fact]
    public void StandardRoleReplacementDoesNotSelectIndependentOrCustomRolesForRemoval()
    {
        var isolated = new[]
        {
            DepreciationReviewService.ReviewerRole, CashScopePublicationService.PublisherRole,
            CashDecisionService.ClassifierRole, "CustomFinanceReviewer"
        };
        var current = isolated.Concat(["Staff", "Accountant"]);

        Assert.All(isolated, role => Assert.False(TenantUserRoleSelection.IsEditable(role)));
        Assert.Equal(new[] { "Staff", "Accountant" }, TenantUserRoleSelection.CurrentEditableRoles(current));
        Assert.Empty(TenantUserRoleSelection.CurrentEditableRoles(isolated));
    }
}
