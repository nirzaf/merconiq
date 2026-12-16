using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261216011650_RecordSalesInvoiceReceivableOrigin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_SalesInvoices_Id_CompanyId_TenantId",
            table: "SalesInvoices",
            columns: new[] { "Id", "CompanyId", "TenantId" });

        migrationBuilder.CreateTable(
            name: "SalesInvoiceReceivableReceipts",
            columns: table => new
            {
                JournalEntryId = table.Column<int>(type: "integer", nullable: false),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                SalesInvoiceId = table.Column<int>(type: "integer", nullable: false),
                ReceivableAccountId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesInvoiceReceivableReceipts", x => x.JournalEntryId);
                table.ForeignKey(
                    name: "FK_SalesInvoiceReceivableReceipts_ChartOfAccounts_ReceivableAc~",
                    columns: x => new { x.ReceivableAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SalesInvoiceReceivableReceipts_JournalEntries_JournalEntryI~",
                    columns: x => new { x.JournalEntryId, x.CompanyId, x.TenantId },
                    principalTable: "JournalEntries",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SalesInvoiceReceivableReceipts_SalesInvoices_SalesInvoiceId~",
                    columns: x => new { x.SalesInvoiceId, x.CompanyId, x.TenantId },
                    principalTable: "SalesInvoices",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SalesInvoiceReceivableReceipts_JournalEntryId_CompanyId_Ten~",
            table: "SalesInvoiceReceivableReceipts",
            columns: new[] { "JournalEntryId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_SalesInvoiceReceivableReceipts_ReceivableAccountId_CompanyI~",
            table: "SalesInvoiceReceivableReceipts",
            columns: new[] { "ReceivableAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_SalesInvoiceReceivableReceipts_SalesInvoiceId_CompanyId_Ten~",
            table: "SalesInvoiceReceivableReceipts",
            columns: new[] { "SalesInvoiceId", "CompanyId", "TenantId" },
            unique: true);

        migrationBuilder.Sql("""
            CREATE FUNCTION merconiq_guard_sales_invoice_receivable_origin() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Sales invoice receivable origin receipts are append-only'
                    USING ERRCODE = '55000';
            END $$;
            CREATE TRIGGER merconiq_sales_invoice_receivable_origin_append_only
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "SalesInvoiceReceivableReceipts"
                FOR EACH STATEMENT EXECUTE FUNCTION merconiq_guard_sales_invoice_receivable_origin();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "SalesInvoiceReceivableReceipts" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "SalesInvoiceReceivableReceipts") THEN
                    RAISE EXCEPTION 'Cannot remove recorded sales invoice receivable origin receipts'
                        USING ERRCODE = '55000';
                END IF;
            END $$;
            """);

        migrationBuilder.DropTable(
            name: "SalesInvoiceReceivableReceipts");
        migrationBuilder.Sql("DROP FUNCTION merconiq_guard_sales_invoice_receivable_origin();");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_SalesInvoices_Id_CompanyId_TenantId",
            table: "SalesInvoices");
    }
}
