using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261216034516_RecordPurchaseInvoicePayableOrigin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_PurchaseInvoices_Id_CompanyId_TenantId",
            table: "PurchaseInvoices",
            columns: new[] { "Id", "CompanyId", "TenantId" });

        migrationBuilder.CreateTable(
            name: "PurchaseInvoicePayableReceipts",
            columns: table => new
            {
                JournalEntryId = table.Column<int>(type: "integer", nullable: false),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                PurchaseInvoiceId = table.Column<int>(type: "integer", nullable: false),
                PayableAccountId = table.Column<int>(type: "integer", nullable: false),
                GrniAccountId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PurchaseInvoicePayableReceipts", x => x.JournalEntryId);
                table.ForeignKey(
                    name: "FK_PurchaseInvoicePayableReceipts_ChartOfAccounts_GrniAccountI~",
                    columns: x => new { x.GrniAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PurchaseInvoicePayableReceipts_ChartOfAccounts_PayableAccou~",
                    columns: x => new { x.PayableAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PurchaseInvoicePayableReceipts_JournalEntries_JournalEntryI~",
                    columns: x => new { x.JournalEntryId, x.CompanyId, x.TenantId },
                    principalTable: "JournalEntries",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PurchaseInvoicePayableReceipts_PurchaseInvoices_PurchaseInv~",
                    columns: x => new { x.PurchaseInvoiceId, x.CompanyId, x.TenantId },
                    principalTable: "PurchaseInvoices",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PurchaseInvoicePayableReceipts_GrniAccountId_CompanyId_Tena~",
            table: "PurchaseInvoicePayableReceipts",
            columns: new[] { "GrniAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_PurchaseInvoicePayableReceipts_JournalEntryId_CompanyId_Ten~",
            table: "PurchaseInvoicePayableReceipts",
            columns: new[] { "JournalEntryId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_PurchaseInvoicePayableReceipts_PayableAccountId_CompanyId_T~",
            table: "PurchaseInvoicePayableReceipts",
            columns: new[] { "PayableAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_PurchaseInvoicePayableReceipts_PurchaseInvoiceId_CompanyId_~",
            table: "PurchaseInvoicePayableReceipts",
            columns: new[] { "PurchaseInvoiceId", "CompanyId", "TenantId" },
            unique: true);

        migrationBuilder.Sql("""
            CREATE FUNCTION merconiq_guard_purchase_invoice_payable_origin() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Purchase invoice payable origin receipts are append-only'
                    USING ERRCODE = '55000';
            END $$;
            CREATE TRIGGER merconiq_purchase_invoice_payable_origin_append_only
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "PurchaseInvoicePayableReceipts"
                FOR EACH STATEMENT EXECUTE FUNCTION merconiq_guard_purchase_invoice_payable_origin();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "PurchaseInvoicePayableReceipts" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "PurchaseInvoicePayableReceipts") THEN
                    RAISE EXCEPTION 'Cannot remove recorded purchase invoice payable origin receipts'
                        USING ERRCODE = '55000';
                END IF;
            END $$;
            """);

        migrationBuilder.DropTable(
            name: "PurchaseInvoicePayableReceipts");
        migrationBuilder.Sql("DROP FUNCTION merconiq_guard_purchase_invoice_payable_origin();");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_PurchaseInvoices_Id_CompanyId_TenantId",
            table: "PurchaseInvoices");
    }
}
