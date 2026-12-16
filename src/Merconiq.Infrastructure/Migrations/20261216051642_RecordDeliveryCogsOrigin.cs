using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261216051642_RecordDeliveryCogsOrigin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_DeliveryNotes_Id_CompanyId_TenantId",
            table: "DeliveryNotes",
            columns: new[] { "Id", "CompanyId", "TenantId" });

        migrationBuilder.CreateTable(
            name: "DeliveryCogsOrigins",
            columns: table => new
            {
                JournalEntryId = table.Column<int>(type: "integer", nullable: false),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                DeliveryNoteId = table.Column<int>(type: "integer", nullable: false),
                CostOfGoodsSoldAccountId = table.Column<int>(type: "integer", nullable: false),
                InventoryAccountId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeliveryCogsOrigins", x => x.JournalEntryId);
                table.ForeignKey(
                    name: "FK_DeliveryCogsOrigins_ChartOfAccounts_CostOfGoodsSoldAccountI~",
                    columns: x => new { x.CostOfGoodsSoldAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DeliveryCogsOrigins_ChartOfAccounts_InventoryAccountId_Comp~",
                    columns: x => new { x.InventoryAccountId, x.CompanyId, x.TenantId },
                    principalTable: "ChartOfAccounts",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DeliveryCogsOrigins_DeliveryNotes_DeliveryNoteId_CompanyId_~",
                    columns: x => new { x.DeliveryNoteId, x.CompanyId, x.TenantId },
                    principalTable: "DeliveryNotes",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DeliveryCogsOrigins_JournalEntries_JournalEntryId_CompanyId~",
                    columns: x => new { x.JournalEntryId, x.CompanyId, x.TenantId },
                    principalTable: "JournalEntries",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DeliveryCogsOrigins_CostOfGoodsSoldAccountId_CompanyId_Tena~",
            table: "DeliveryCogsOrigins",
            columns: new[] { "CostOfGoodsSoldAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_DeliveryCogsOrigins_DeliveryNoteId_CompanyId_TenantId",
            table: "DeliveryCogsOrigins",
            columns: new[] { "DeliveryNoteId", "CompanyId", "TenantId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DeliveryCogsOrigins_InventoryAccountId_CompanyId_TenantId",
            table: "DeliveryCogsOrigins",
            columns: new[] { "InventoryAccountId", "CompanyId", "TenantId" });

        migrationBuilder.CreateIndex(
            name: "IX_DeliveryCogsOrigins_JournalEntryId_CompanyId_TenantId",
            table: "DeliveryCogsOrigins",
            columns: new[] { "JournalEntryId", "CompanyId", "TenantId" });
        migrationBuilder.Sql("""
            CREATE FUNCTION merconiq_guard_delivery_cogs_origin() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Delivery COGS origin records are append-only'
                    USING ERRCODE = '55000';
            END $$;
            CREATE TRIGGER merconiq_delivery_cogs_origin_append_only
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "DeliveryCogsOrigins"
                FOR EACH STATEMENT EXECUTE FUNCTION merconiq_guard_delivery_cogs_origin();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "DeliveryCogsOrigins" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "DeliveryCogsOrigins") THEN
                    RAISE EXCEPTION 'Cannot remove recorded delivery COGS origin records'
                        USING ERRCODE = '55000';
                END IF;
            END $$;
            """);

        migrationBuilder.DropTable(
            name: "DeliveryCogsOrigins");
        migrationBuilder.Sql("DROP FUNCTION merconiq_guard_delivery_cogs_origin();");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_DeliveryNotes_Id_CompanyId_TenantId",
            table: "DeliveryNotes");
    }
}
