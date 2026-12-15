namespace Merconiq.Web.Security;

/// <summary>Roles owned by the generic tenant user editor. Independent review roles are managed separately.</summary>
internal static class TenantUserRoleSelection
{
    internal static IReadOnlyList<string> EditableRoles { get; } = Array.AsReadOnly<string>(
        ["Admin", "Manager", "Staff", "Operator", "Buyer", "Accountant", "Cashier", "CompanyAdmin", "RestrictedAuditor"]);

    internal static bool IsEditable(string role) => EditableRoles.Contains(role, StringComparer.Ordinal);

    internal static string[] CurrentEditableRoles(IEnumerable<string> currentRoles) =>
        currentRoles.Where(IsEditable).ToArray();
}
