using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261215141653_RecordLedgerDepreciationReviews : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LedgerDepreciationReviews",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                LedgerCashScopeId = table.Column<int>(type: "integer", nullable: false),
                JournalLineId = table.Column<int>(type: "integer", nullable: false),
                JournalEntryId = table.Column<int>(type: "integer", nullable: false),
                SupersedesReviewId = table.Column<long>(type: "bigint", nullable: true),
                RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                ActorId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                Approved = table.Column<bool>(type: "boolean", nullable: false),
                RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "clock_timestamp()")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LedgerDepreciationReviews", x => x.Id);
                table.UniqueConstraint("AK_LedgerDepreciationReviews_Id_TenantId_CompanyId_LedgerCashS~", x => new { x.Id, x.TenantId, x.CompanyId, x.LedgerCashScopeId, x.JournalLineId });
                table.CheckConstraint("CK_LedgerDepReview_Attribution", "length(btrim(\"ActorId\")) > 0 AND length(btrim(\"Reason\")) > 0 AND \"RequestId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                table.ForeignKey(
                    name: "FK_LedgerDepreciationReviews_FixedAssetDepreciationReceipts_Jo~",
                    column: x => x.JournalEntryId,
                    principalTable: "FixedAssetDepreciationReceipts",
                    principalColumn: "JournalEntryId",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LedgerDepreciationReviews_JournalLines_JournalLineId_Compan~",
                    columns: x => new { x.JournalLineId, x.CompanyId, x.TenantId },
                    principalTable: "JournalLines",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LedgerDepreciationReviews_LedgerCashScopes_LedgerCashScopeI~",
                    columns: x => new { x.LedgerCashScopeId, x.CompanyId, x.TenantId },
                    principalTable: "LedgerCashScopes",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LedgerDepreciationReviews_LedgerDepreciationReviews_Superse~",
                    columns: x => new { x.SupersedesReviewId, x.TenantId, x.CompanyId, x.LedgerCashScopeId, x.JournalLineId },
                    principalTable: "LedgerDepreciationReviews",
                    principalColumns: new[] { "Id", "TenantId", "CompanyId", "LedgerCashScopeId", "JournalLineId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerDepreciationReviews_JournalEntryId",
            table: "LedgerDepreciationReviews",
            column: "JournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_LedgerDepreciationReviews_JournalLineId_CompanyId_TenantId",
            table: "LedgerDepreciationReviews",
            columns: new[] { "JournalLineId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerDepreciationReviews_LedgerCashScopeId_CompanyId_Tenan~",
            table: "LedgerDepreciationReviews",
            columns: new[] { "LedgerCashScopeId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerDepreciationReviews_SupersedesReviewId_TenantId_Compa~",
            table: "LedgerDepreciationReviews",
            columns: new[] { "SupersedesReviewId", "TenantId", "CompanyId", "LedgerCashScopeId", "JournalLineId" });

        migrationBuilder.CreateIndex(
            name: "UX_LedgerDepReview_Original",
            table: "LedgerDepreciationReviews",
            columns: new[] { "TenantId", "CompanyId", "LedgerCashScopeId", "JournalLineId" },
            unique: true,
            filter: "\"SupersedesReviewId\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "UX_LedgerDepReview_Request",
            table: "LedgerDepreciationReviews",
            columns: new[] { "TenantId", "CompanyId", "ActorId", "RequestId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_LedgerDepReview_Successor",
            table: "LedgerDepreciationReviews",
            column: "SupersedesReviewId",
            unique: true,
            filter: "\"SupersedesReviewId\" IS NOT NULL");

        migrationBuilder.Sql("""
            CREATE FUNCTION merconiq_guard_depreciation_review() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                previous_recorded_at timestamp with time zone;
            BEGIN
                PERFORM 1
                FROM "LedgerCashScopes" scope
                JOIN "FixedAssetDepreciationReceipts" origin
                  ON (origin."JournalEntryId", origin."CompanyId", origin."TenantId")
                   = (NEW."JournalEntryId", scope."CompanyId", scope."TenantId")
                JOIN "JournalEntries" journal
                  ON (journal."Id", journal."CompanyId", journal."TenantId")
                   = (origin."JournalEntryId", origin."CompanyId", origin."TenantId")
                JOIN "JournalLines" line
                  ON (line."JournalEntryId", line."CompanyId", line."TenantId")
                   = (journal."Id", journal."CompanyId", journal."TenantId")
                JOIN "ChartOfAccounts" account
                  ON (account."Id", account."CompanyId", account."TenantId")
                   = (line."ChartOfAccountId", line."CompanyId", line."TenantId")
                WHERE (scope."Id", scope."CompanyId", scope."TenantId")
                    = (NEW."LedgerCashScopeId", NEW."CompanyId", NEW."TenantId")
                  AND scope."IsPublished"
                  AND line."Id" = NEW."JournalLineId"
                  AND line."LineNumber" = 1 AND line."Debit" > 0 AND line."Credit" = 0
                  AND account."AccountClass" = 'Expense'
                  AND journal."ReversalOfJournalEntryId" IS NULL
                  AND journal."PostingDate" BETWEEN scope."EffectiveFrom" AND scope."EffectiveThrough"
                  AND NOT EXISTS (
                      SELECT 1 FROM "JournalLines" peer
                      JOIN "LedgerCashScopeAccounts" member
                        ON (member."LedgerCashScopeId", member."CompanyId", member."TenantId", member."ChartOfAccountId")
                         = (scope."Id", scope."CompanyId", scope."TenantId", peer."ChartOfAccountId")
                      WHERE (peer."JournalEntryId", peer."CompanyId", peer."TenantId")
                          = (journal."Id", journal."CompanyId", journal."TenantId")
                  )
                FOR SHARE OF account;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Depreciation review requires an eligible receipt-backed expense debit'
                        USING ERRCODE = '23514';
                END IF;

                NEW."RecordedAt" := clock_timestamp();
                IF NEW."SupersedesReviewId" IS NOT NULL THEN
                    SELECT parent."RecordedAt" INTO previous_recorded_at
                    FROM "LedgerDepreciationReviews" parent
                    WHERE (parent."Id", parent."TenantId", parent."CompanyId", parent."LedgerCashScopeId", parent."JournalLineId")
                        = (NEW."SupersedesReviewId", NEW."TenantId", NEW."CompanyId", NEW."LedgerCashScopeId", NEW."JournalLineId")
                      AND parent."JournalEntryId" = NEW."JournalEntryId";
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Depreciation review predecessor must bind to this exact evidence'
                            USING ERRCODE = '23503';
                    END IF;
                    IF NEW."RecordedAt" <= previous_recorded_at THEN
                        RAISE EXCEPTION 'Depreciation review time must follow its predecessor'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER merconiq_depreciation_review_insert_guard BEFORE INSERT ON "LedgerDepreciationReviews"
                FOR EACH ROW EXECUTE FUNCTION merconiq_guard_depreciation_review();
            CREATE FUNCTION merconiq_guard_depreciation_review_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Depreciation reviews are append-only' USING ERRCODE = '55000';
            END $$;
            CREATE TRIGGER merconiq_depreciation_review_append_only
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "LedgerDepreciationReviews"
                FOR EACH STATEMENT EXECUTE FUNCTION merconiq_guard_depreciation_review_immutable();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "LedgerDepreciationReviews" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "LedgerDepreciationReviews") THEN
                    RAISE EXCEPTION 'Cannot remove recorded depreciation reviews' USING ERRCODE = '55000';
                END IF;
            END $$;
            """);

        migrationBuilder.DropTable(
            name: "LedgerDepreciationReviews");

        migrationBuilder.Sql("""
            DROP FUNCTION merconiq_guard_depreciation_review();
            DROP FUNCTION merconiq_guard_depreciation_review_immutable();
            """);
    }
}
