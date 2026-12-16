using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261216042002_RecordGoodsReceiptInventoryOrigin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_GoodsReceipts_Id_CompanyId_TenantId",
            table: "GoodsReceipts",
            columns: new[] { "Id", "CompanyId", "TenantId" });

        migrationBuilder.CreateTable(
            name: "GoodsReceiptInventoryOrigins",
            columns: table => new
            {
                JournalEntryId = table.Column<int>(type: "integer", nullable: false),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                GoodsReceiptId = table.Column<int>(type: "integer", nullable: false),
                InventoryAccountId = table.Column<int>(type: "integer", nullable: false),
                GrniAccountId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GoodsReceiptInventoryOrigins", x => x.JournalEntryId);
                table.ForeignKey(
                    name: "FK_GoodsReceiptInventoryOrigins_ChartOfAccounts_GrniAccountId_~",
                    columns: x => new { x.GrniAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_GoodsReceiptInventoryOrigins_ChartOfAccounts_InventoryAccou~",
                    columns: x => new { x.InventoryAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_GoodsReceiptInventoryOrigins_GoodsReceipts_GoodsReceiptId_C~",
                    columns: x => new { x.GoodsReceiptId, x.CompanyId, x.TenantId },
                    principalTable: "GoodsReceipts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_GoodsReceiptInventoryOrigins_JournalEntries_JournalEntryId_~",
                    columns: x => new { x.JournalEntryId, x.CompanyId, x.TenantId },
                    principalTable: "JournalEntries",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_GoodsReceiptInventoryOrigins_GoodsReceiptId_CompanyId_Tenan~",
            table: "GoodsReceiptInventoryOrigins",
            columns: new[] { "GoodsReceiptId", "CompanyId", "TenantId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_GoodsReceiptInventoryOrigins_GrniAccountId_CompanyId_Tenant~",
            table: "GoodsReceiptInventoryOrigins",
            columns: new[] { "GrniAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_GoodsReceiptInventoryOrigins_InventoryAccountId_CompanyId_T~",
            table: "GoodsReceiptInventoryOrigins",
            columns: new[] { "InventoryAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_GoodsReceiptInventoryOrigins_JournalEntryId_CompanyId_Tenan~",
            table: "GoodsReceiptInventoryOrigins",
            columns: new[] { "JournalEntryId", "CompanyId", "TenantId" });

        migrationBuilder.Sql("""
            CREATE FUNCTION merconiq_guard_goods_receipt_inventory_origin() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Goods receipt inventory origin records are append-only'
                    USING ERRCODE = '55000';
            END $$;
            CREATE TRIGGER merconiq_goods_receipt_inventory_origin_append_only
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "GoodsReceiptInventoryOrigins"
                FOR EACH STATEMENT EXECUTE FUNCTION merconiq_guard_goods_receipt_inventory_origin();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "GoodsReceiptInventoryOrigins" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "GoodsReceiptInventoryOrigins") THEN
                    RAISE EXCEPTION 'Cannot remove recorded goods receipt inventory origin records'
                        USING ERRCODE = '55000';
                END IF;
            END $$;
            """);

        migrationBuilder.DropTable(
            name: "GoodsReceiptInventoryOrigins");
        migrationBuilder.Sql("DROP FUNCTION merconiq_guard_goods_receipt_inventory_origin();");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_GoodsReceipts_Id_CompanyId_TenantId",
            table: "GoodsReceipts");
    }
}
