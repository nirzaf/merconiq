using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261216044559_RecordPaymentSettlementOrigin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_PaymentEntries_Id_CompanyId_TenantId",
            table: "PaymentEntries",
            columns: new[] { "Id", "CompanyId", "TenantId" });

        migrationBuilder.CreateTable(
            name: "PaymentSettlementOrigins",
            columns: table => new
            {
                JournalEntryId = table.Column<int>(type: "integer", nullable: false),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                PaymentEntryId = table.Column<int>(type: "integer", nullable: false),
                PaymentType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                TenderAccountId = table.Column<int>(type: "integer", nullable: false),
                SettlementAccountId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PaymentSettlementOrigins", x => x.JournalEntryId);
                table.CheckConstraint("CK_PaymentSettlementOrigins_PartyDirection", "\"PaymentType\" IN ('Pay', 'Receive')");
                table.ForeignKey(
                    name: "FK_PaymentSettlementOrigins_ChartOfAccounts_SettlementAccountI~",
                    columns: x => new { x.SettlementAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PaymentSettlementOrigins_ChartOfAccounts_TenderAccountId_Co~",
                    columns: x => new { x.TenderAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PaymentSettlementOrigins_JournalEntries_JournalEntryId_Comp~",
                    columns: x => new { x.JournalEntryId, x.CompanyId, x.TenantId },
                    principalTable: "JournalEntries",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PaymentSettlementOrigins_PaymentEntries_PaymentEntryId_Comp~",
                    columns: x => new { x.PaymentEntryId, x.CompanyId, x.TenantId },
                    principalTable: "PaymentEntries",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PaymentSettlementOrigins_JournalEntryId_CompanyId_TenantId",
            table: "PaymentSettlementOrigins",
            columns: new[] { "JournalEntryId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_PaymentSettlementOrigins_PaymentEntryId_CompanyId_TenantId",
            table: "PaymentSettlementOrigins",
            columns: new[] { "PaymentEntryId", "CompanyId", "TenantId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PaymentSettlementOrigins_SettlementAccountId_CompanyId_Tena~",
            table: "PaymentSettlementOrigins",
            columns: new[] { "SettlementAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_PaymentSettlementOrigins_TenderAccountId_CompanyId_TenantId",
            table: "PaymentSettlementOrigins",
            columns: new[] { "TenderAccountId", "CompanyId", "TenantId" });

        migrationBuilder.Sql("""
            CREATE FUNCTION merconiq_guard_payment_settlement_origin() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Payment settlement origin records are append-only'
                    USING ERRCODE = '55000';
            END $$;
            CREATE TRIGGER merconiq_payment_settlement_origin_append_only
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "PaymentSettlementOrigins"
                FOR EACH STATEMENT EXECUTE FUNCTION merconiq_guard_payment_settlement_origin();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "PaymentSettlementOrigins" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "PaymentSettlementOrigins") THEN
                    RAISE EXCEPTION 'Cannot remove recorded payment settlement origin records'
                        USING ERRCODE = '55000';
                END IF;
            END $$;
            """);

        migrationBuilder.DropTable(
            name: "PaymentSettlementOrigins");
        migrationBuilder.Sql("DROP FUNCTION merconiq_guard_payment_settlement_origin();");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_PaymentEntries_Id_CompanyId_TenantId",
            table: "PaymentEntries");
    }
}
