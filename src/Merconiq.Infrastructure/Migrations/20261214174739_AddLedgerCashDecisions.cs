using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261214174739_AddLedgerCashDecisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LedgerCashDecisions",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                LedgerCashScopeId = table.Column<int>(type: "integer", nullable: false),
                JournalLineId = table.Column<int>(type: "integer", nullable: false),
                SupersedesDecisionId = table.Column<long>(type: "bigint", nullable: true),
                RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "clock_timestamp()"),
                Category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                ActorId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LedgerCashDecisions", x => x.Id);
                table.UniqueConstraint("AK_LedgerCashDecisions_Id_TenantId_CompanyId_LedgerCashScopeId~", x => new { x.Id, x.TenantId, x.CompanyId, x.LedgerCashScopeId, x.JournalLineId });
                table.CheckConstraint("CK_LedgerCashDecision_Attribution", "length(btrim(\"ActorId\")) > 0 AND length(btrim(\"Reason\")) > 0");
                table.CheckConstraint("CK_LedgerCashDecision_Category", "\"Category\" IN ('Operating', 'Investing', 'Financing')");
                table.CheckConstraint("CK_LedgerCashDecision_Original", "\"SupersedesDecisionId\" IS NOT NULL OR \"Category\" IS NOT NULL");
                table.ForeignKey(
                    name: "FK_LedgerCashDecisions_JournalLines_JournalLineId_CompanyId_Te~",
                    columns: x => new { x.JournalLineId, x.CompanyId, x.TenantId },
                    principalTable: "JournalLines",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LedgerCashDecisions_LedgerCashDecisions_SupersedesDecisionI~",
                    columns: x => new { x.SupersedesDecisionId, x.TenantId, x.CompanyId, x.LedgerCashScopeId, x.JournalLineId },
                    principalTable: "LedgerCashDecisions",
                    principalColumns: new[] { "Id", "TenantId", "CompanyId", "LedgerCashScopeId", "JournalLineId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LedgerCashDecisions_LedgerCashScopes_LedgerCashScopeId_Comp~",
                    columns: x => new { x.LedgerCashScopeId, x.CompanyId, x.TenantId },
                    principalTable: "LedgerCashScopes",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerCashDecisions_JournalLineId_CompanyId_TenantId",
            table: "LedgerCashDecisions",
            columns: new[] { "JournalLineId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerCashDecisions_LedgerCashScopeId_CompanyId_TenantId",
            table: "LedgerCashDecisions",
            columns: new[] { "LedgerCashScopeId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerCashDecisions_SupersedesDecisionId_TenantId_CompanyId~",
            table: "LedgerCashDecisions",
            columns: new[] { "SupersedesDecisionId", "TenantId", "CompanyId", "LedgerCashScopeId", "JournalLineId" });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerCashDecisions_TenantId_CompanyId_LedgerCashScopeId_Jo~",
            table: "LedgerCashDecisions",
            columns: new[] { "TenantId", "CompanyId", "LedgerCashScopeId", "JournalLineId", "RecordedAt" });

        migrationBuilder.CreateIndex(
            name: "UX_LedgerCashDecision_Original",
            table: "LedgerCashDecisions",
            columns: new[] { "TenantId", "CompanyId", "LedgerCashScopeId", "JournalLineId" },
            unique: true,
            filter: "\"SupersedesDecisionId\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "UX_LedgerCashDecision_Successor",
            table: "LedgerCashDecisions",
            column: "SupersedesDecisionId",
            unique: true,
            filter: "\"SupersedesDecisionId\" IS NOT NULL");

        migrationBuilder.Sql("""
            CREATE FUNCTION merconiq_guard_cash_decision() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                previous_recorded_at timestamp with time zone;
                previous_category character varying(16);
            BEGIN
                IF TG_OP <> 'INSERT' THEN
                    RAISE EXCEPTION 'Cash classification decisions are append-only' USING ERRCODE = '55000';
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM "LedgerCashScopes" scope
                    JOIN "JournalLines" line ON line."Id" = NEW."JournalLineId"
                      AND (line."CompanyId", line."TenantId") = (scope."CompanyId", scope."TenantId")
                    JOIN "JournalEntries" journal ON (journal."Id", journal."CompanyId", journal."TenantId")
                      = (line."JournalEntryId", line."CompanyId", line."TenantId")
                    JOIN "LedgerCashScopeAccounts" member
                      ON (member."LedgerCashScopeId", member."CompanyId", member."TenantId", member."ChartOfAccountId")
                       = (scope."Id", scope."CompanyId", scope."TenantId", line."ChartOfAccountId")
                    WHERE (scope."Id", scope."CompanyId", scope."TenantId")
                        = (NEW."LedgerCashScopeId", NEW."CompanyId", NEW."TenantId")
                      AND scope."IsPublished"
                      AND journal."PostingDate" BETWEEN scope."EffectiveFrom" AND scope."EffectiveThrough"
                      AND EXISTS (
                          SELECT 1 FROM "JournalLines" other
                          WHERE (other."JournalEntryId", other."CompanyId", other."TenantId")
                              = (journal."Id", journal."CompanyId", journal."TenantId")
                            AND NOT EXISTS (
                                SELECT 1 FROM "LedgerCashScopeAccounts" inside_scope
                                WHERE (inside_scope."LedgerCashScopeId", inside_scope."CompanyId", inside_scope."TenantId", inside_scope."ChartOfAccountId")
                                    = (scope."Id", scope."CompanyId", scope."TenantId", other."ChartOfAccountId")
                            )
                      )
                ) THEN
                    RAISE EXCEPTION 'Cash decision requires an in-period external cash line in the published scope' USING ERRCODE = '23514';
                END IF;

                -- Ignore supplied time; cutoff history reflects when the database recorded the decision.
                NEW."RecordedAt" := clock_timestamp();
                IF NEW."SupersedesDecisionId" IS NOT NULL THEN
                    SELECT parent."RecordedAt", parent."Category" INTO previous_recorded_at, previous_category
                    FROM "LedgerCashDecisions" parent
                    WHERE (parent."Id", parent."TenantId", parent."CompanyId", parent."LedgerCashScopeId", parent."JournalLineId")
                        = (NEW."SupersedesDecisionId", NEW."TenantId", NEW."CompanyId", NEW."LedgerCashScopeId", NEW."JournalLineId");
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'The predecessor is not in this cash line history' USING ERRCODE = '23503';
                    END IF;
                    IF NEW."RecordedAt" <= previous_recorded_at THEN
                        RAISE EXCEPTION 'Cash decision time must follow its predecessor' USING ERRCODE = '23514';
                    END IF;
                    IF NEW."Category" IS NULL AND previous_category IS NULL THEN
                        RAISE EXCEPTION 'An already withdrawn classification cannot be withdrawn again' USING ERRCODE = '23514';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER ledger_cash_decision_guard BEFORE INSERT OR UPDATE OR DELETE ON "LedgerCashDecisions"
                FOR EACH ROW EXECUTE FUNCTION merconiq_guard_cash_decision();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "LedgerCashDecisions" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
              IF EXISTS (SELECT 1 FROM "LedgerCashDecisions") THEN
                RAISE EXCEPTION 'Cannot downgrade while cash classification decisions exist' USING ERRCODE = '55000';
              END IF;
            END;
            $$;
            DROP TRIGGER ledger_cash_decision_guard ON "LedgerCashDecisions";
            DROP FUNCTION merconiq_guard_cash_decision();
            """);

        migrationBuilder.DropTable(
            name: "LedgerCashDecisions");
    }
}
