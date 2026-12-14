using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261214204731_BindCashDecisionRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "RequestId",
            table: "LedgerCashDecisions",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "UX_LedgerCashDecision_Request",
            table: "LedgerCashDecisions",
            columns: new[] { "TenantId", "CompanyId", "ActorId", "RequestId" },
            unique: true,
            filter: "\"RequestId\" IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Once a keyed decision is recorded, removing this column would allow a replay
        // to append a second decision. Guard the check and the schema change in one transaction.
        migrationBuilder.Sql("""
            LOCK TABLE "LedgerCashDecisions" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "LedgerCashDecisions" WHERE "RequestId" IS NOT NULL) THEN
                    RAISE EXCEPTION 'Cannot remove cash decision request identities after use'
                        USING ERRCODE = '55000';
                END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "UX_LedgerCashDecision_Request",
            table: "LedgerCashDecisions");

        migrationBuilder.DropColumn(
            name: "RequestId",
            table: "LedgerCashDecisions");
    }
}
