using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Merconiq.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261215114659_RecordFixedAssetDepreciationOrigin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_JournalEntries_Id_CompanyId_TenantId",
            table: "JournalEntries",
            columns: new[] { "Id", "CompanyId", "TenantId" });

        migrationBuilder.CreateTable(
            name: "FixedAssetDepreciationReceipts",
            columns: table => new
            {
                JournalEntryId = table.Column<int>(type: "integer", nullable: false),
                TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CompanyId = table.Column<int>(type: "integer", nullable: false),
                FixedAssetId = table.Column<int>(type: "integer", nullable: false),
                PeriodIndex = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FixedAssetDepreciationReceipts", x => x.JournalEntryId);
                table.CheckConstraint("CK_FixedAssetDepreciationReceipt_Period", "\"PeriodIndex\" BETWEEN 1 AND 600");
                table.ForeignKey(
                    name: "FK_FixedAssetDepreciationReceipts_FixedAssets_FixedAssetId_Com~",
                    columns: x => new { x.FixedAssetId, x.CompanyId, x.TenantId },
                    principalTable: "FixedAssets",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_FixedAssetDepreciationReceipts_JournalEntries_JournalEntryI~",
                    columns: x => new { x.JournalEntryId, x.CompanyId, x.TenantId },
                    principalTable: "JournalEntries",
                    principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FixedAssetDepreciationReceipts_FixedAssetId_CompanyId_Tenan~",
            table: "FixedAssetDepreciationReceipts",
            columns: new[] { "FixedAssetId", "CompanyId", "TenantId", "PeriodIndex" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FixedAssetDepreciationReceipts_JournalEntryId_CompanyId_Ten~",
            table: "FixedAssetDepreciationReceipts",
            columns: new[] { "JournalEntryId", "CompanyId", "TenantId" });

        migrationBuilder.Sql("""
            CREATE FUNCTION merconiq_guard_depreciation_origin() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Fixed asset depreciation origin receipts are append-only'
                    USING ERRCODE = '55000';
            END $$;
            CREATE TRIGGER merconiq_depreciation_origin_append_only
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "FixedAssetDepreciationReceipts"
                FOR EACH STATEMENT EXECUTE FUNCTION merconiq_guard_depreciation_origin();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "FixedAssetDepreciationReceipts" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "FixedAssetDepreciationReceipts") THEN
                    RAISE EXCEPTION 'Cannot remove recorded depreciation origin receipts'
                        USING ERRCODE = '55000';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "FixedAssetDepreciationReceipts");
        migrationBuilder.Sql("DROP FUNCTION merconiq_guard_depreciation_origin();");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_JournalEntries_Id_CompanyId_TenantId",
            table: "JournalEntries");
    }
}
