namespace Merconiq.Core.Entities;

/// <summary>Effective account scope. Only sealed revisions represent published facts.</summary>
public sealed class LedgerCashScope
{
    public int Id { get; set; }
    public required string TenantId { get; init; }
    public int CompanyId { get; init; }
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly EffectiveThrough { get; init; }
    public bool IsPublished { get; set; }
}

public sealed class LedgerCashScopeAccount
{
    public int LedgerCashScopeId { get; init; }
    public required string TenantId { get; init; }
    public int CompanyId { get; init; }
    public int ChartOfAccountId { get; init; }
}
