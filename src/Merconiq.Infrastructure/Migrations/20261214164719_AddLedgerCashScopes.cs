using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261214164719_AddLedgerCashScopes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LedgerCashScopes",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                EffectiveThrough = table.Column<DateOnly>(type: "date", nullable: false),
                IsPublished = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LedgerCashScopes", x => x.Id);
                table.UniqueConstraint("AK_LedgerCashScopes_Id_CompanyId_TenantId", x => new { x.Id, x.CompanyId, x.TenantId });
                table.CheckConstraint("CK_LedgerCashScope_EffectiveDates", "\"EffectiveFrom\" <= \"EffectiveThrough\"");
                table.ForeignKey(
                    name: "FK_LedgerCashScopes_Companies_CompanyId_TenantId",
                    columns: x => new { x.CompanyId, x.TenantId },
                    principalTable: "Companies",
                    principalColumns: new[] { "Id", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "LedgerCashScopeAccounts",
            columns: table => new
            {
                LedgerCashScopeId = table.Column<int>(type: "integer", nullable: false),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                ChartOfAccountId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LedgerCashScopeAccounts", x => new { x.LedgerCashScopeId, x.CompanyId, x.TenantId, x.ChartOfAccountId });
                table.ForeignKey(
                    name: "FK_LedgerCashScopeAccounts_ChartOfAccounts_ChartOfAccountId_Co~",
                    columns: x => new { x.ChartOfAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LedgerCashScopeAccounts_LedgerCashScopes_LedgerCashScopeId_~",
                    columns: x => new { x.LedgerCashScopeId, x.CompanyId, x.TenantId },
                    principalTable: "LedgerCashScopes",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerCashScopeAccounts_ChartOfAccountId_CompanyId_TenantId",
            table: "LedgerCashScopeAccounts",
            columns: new[] { "ChartOfAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerCashScopes_CompanyId_TenantId",
            table: "LedgerCashScopes",
            columns: new[] { "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_LedgerCashScopes_TenantId_CompanyId_EffectiveFrom",
            table: "LedgerCashScopes",
            columns: new[] { "TenantId", "CompanyId", "EffectiveFrom" });

        migrationBuilder.Sql("""
            CREATE TABLE "LedgerCashScopePublicationLocks" (
                "CompanyId" integer NOT NULL,
                "TenantId" character varying(64) NOT NULL,
                PRIMARY KEY ("CompanyId", "TenantId"),
                FOREIGN KEY ("CompanyId", "TenantId") REFERENCES "Companies" ("Id", "TenantId")
            );

            CREATE FUNCTION merconiq_guard_cash_scope() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP = 'INSERT' THEN
                    IF NEW."IsPublished" THEN
                        RAISE EXCEPTION 'Insert cash scope as unpublished before adding its members' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END IF;
                IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'Cash scope revisions are append-only' USING ERRCODE = '55000';
                END IF;
                IF OLD."IsPublished" OR NOT NEW."IsPublished"
                    OR ROW(OLD."Id", OLD."CompanyId", OLD."TenantId", OLD."EffectiveFrom", OLD."EffectiveThrough")
                      IS DISTINCT FROM ROW(NEW."Id", NEW."CompanyId", NEW."TenantId", NEW."EffectiveFrom", NEW."EffectiveThrough") THEN
                    RAISE EXCEPTION 'Cash scope revision can only transition once to published' USING ERRCODE = '55000';
                END IF;
                -- Take a write lock scoped to this company. Concurrent snapshot transactions either
                -- observe the winner or receive a serialization failure; a stale writer cannot publish.
                INSERT INTO "LedgerCashScopePublicationLocks" ("CompanyId", "TenantId")
                    VALUES (NEW."CompanyId", NEW."TenantId")
                    ON CONFLICT ("CompanyId", "TenantId") DO UPDATE SET "CompanyId" = EXCLUDED."CompanyId";
                IF NOT EXISTS (
                    SELECT 1 FROM "LedgerCashScopeAccounts" a
                    WHERE a."LedgerCashScopeId" = NEW."Id" AND a."CompanyId" = NEW."CompanyId" AND a."TenantId" = NEW."TenantId"
                ) THEN
                    RAISE EXCEPTION 'Cash scope needs at least one account' USING ERRCODE = '23514';
                END IF;
                -- Stabilize eligibility until sealing; a concurrent chart edit cannot change the
                -- definition between the membership check and the published fact.
                PERFORM coa."Id" FROM "LedgerCashScopeAccounts" member
                    JOIN "ChartOfAccounts" coa
                      ON (coa."Id", coa."CompanyId", coa."TenantId")
                       = (member."ChartOfAccountId", member."CompanyId", member."TenantId")
                    WHERE member."LedgerCashScopeId" = NEW."Id"
                      AND member."CompanyId" = NEW."CompanyId" AND member."TenantId" = NEW."TenantId"
                    ORDER BY coa."Id" FOR SHARE OF coa;
                IF EXISTS (
                    SELECT 1 FROM "LedgerCashScopeAccounts" member
                    JOIN "ChartOfAccounts" coa
                      ON (coa."Id", coa."CompanyId", coa."TenantId")
                       = (member."ChartOfAccountId", member."CompanyId", member."TenantId")
                    WHERE member."LedgerCashScopeId" = NEW."Id"
                      AND member."CompanyId" = NEW."CompanyId" AND member."TenantId" = NEW."TenantId"
                      AND (coa."AccountClass" IS DISTINCT FROM 'Asset' OR coa."IsGroupAccount")
                ) THEN
                    RAISE EXCEPTION 'Cash scope membership requires a leaf asset account' USING ERRCODE = '23514';
                END IF;
                IF EXISTS (
                    SELECT 1 FROM "LedgerCashScopes" prior
                    WHERE prior."CompanyId" = NEW."CompanyId" AND prior."TenantId" = NEW."TenantId"
                      AND prior."Id" <> NEW."Id" AND prior."IsPublished"
                      AND prior."EffectiveFrom" <= NEW."EffectiveThrough" AND prior."EffectiveThrough" >= NEW."EffectiveFrom"
                ) THEN
                    RAISE EXCEPTION 'Published cash scopes cannot overlap' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER ledger_cash_scope_guard BEFORE INSERT OR UPDATE OR DELETE ON "LedgerCashScopes"
                FOR EACH ROW EXECUTE FUNCTION merconiq_guard_cash_scope();

            CREATE FUNCTION merconiq_require_published_cash_scope() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "LedgerCashScopes" scope WHERE scope."Id" = NEW."Id" AND NOT scope."IsPublished") THEN
                    RAISE EXCEPTION 'A cash scope must be published before its transaction commits' USING ERRCODE = '23514';
                END IF;
                RETURN NULL;
            END;
            $$;
            CREATE CONSTRAINT TRIGGER ledger_cash_scope_must_be_published
                AFTER INSERT ON "LedgerCashScopes" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION merconiq_require_published_cash_scope();

            CREATE FUNCTION merconiq_guard_cash_scope_account() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE published boolean;
            BEGIN
                IF TG_OP <> 'INSERT' THEN
                    RAISE EXCEPTION 'Cash scope membership is append-only' USING ERRCODE = '55000';
                END IF;
                SELECT scope."IsPublished" INTO published FROM "LedgerCashScopes" scope
                    WHERE scope."Id" = NEW."LedgerCashScopeId" AND scope."CompanyId" = NEW."CompanyId" AND scope."TenantId" = NEW."TenantId"
                    FOR UPDATE;
                IF published THEN
                    RAISE EXCEPTION 'Cannot add to a published cash scope' USING ERRCODE = '55000';
                END IF;
                -- Invalid scope or account keys are rejected by their composite foreign keys.
                IF EXISTS (
                    SELECT 1 FROM "ChartOfAccounts" a
                    WHERE a."Id" = NEW."ChartOfAccountId" AND a."CompanyId" = NEW."CompanyId" AND a."TenantId" = NEW."TenantId"
                      AND (a."AccountClass" IS DISTINCT FROM 'Asset' OR a."IsGroupAccount")
                ) THEN
                    RAISE EXCEPTION 'Cash scope membership requires a leaf asset account' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER ledger_cash_scope_account_guard BEFORE INSERT OR UPDATE OR DELETE ON "LedgerCashScopeAccounts"
                FOR EACH ROW EXECUTE FUNCTION merconiq_guard_cash_scope_account();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "LedgerCashScopes" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
              IF EXISTS (SELECT 1 FROM "LedgerCashScopes") THEN
                RAISE EXCEPTION 'Cannot downgrade while published cash scopes exist' USING ERRCODE = '55000';
              END IF;
            END;
            $$;
            DROP TRIGGER ledger_cash_scope_account_guard ON "LedgerCashScopeAccounts";
            DROP TRIGGER ledger_cash_scope_must_be_published ON "LedgerCashScopes";
            DROP TRIGGER ledger_cash_scope_guard ON "LedgerCashScopes";
            DROP FUNCTION merconiq_guard_cash_scope_account();
            DROP FUNCTION merconiq_require_published_cash_scope();
            DROP FUNCTION merconiq_guard_cash_scope();
            DROP TABLE "LedgerCashScopePublicationLocks";
            """);

        migrationBuilder.DropTable(
            name: "LedgerCashScopeAccounts");

        migrationBuilder.DropTable(
            name: "LedgerCashScopes");
    }
}
