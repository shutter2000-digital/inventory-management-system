using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StockReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_reason",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_reason",
                schema: "ims",
                table: "stock_postings",
                sql: "kind = 'issue' OR (kind = 'receipt' AND supplier_id IS NOT NULL) OR coalesce(btrim(reason), '') <> ''");

            // Preserve older synthetic receipt rows without mutating the append-only ledger.
            // PostgreSQL enforces this constraint on every new row.
            migrationBuilder.Sql("""
                ALTER TABLE ims.stock_postings ADD CONSTRAINT ck_stock_postings_receipt_delivery
                    CHECK (kind <> 'receipt' OR coalesce(btrim(delivery_reference), '') <> '') NOT VALID;

                CREATE FUNCTION ims.check_verified_receipt_opening() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_receipt_opening$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM ims.stock_postings AS posting
                        JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
                        WHERE posting.id = NEW.posting_id AND receipt.action = 'PostStockReceipt'
                    ) AND NOT EXISTS (
                        SELECT 1 FROM ims.opening_establishments WHERE material_id = NEW.material_id
                    ) THEN
                        RAISE EXCEPTION 'A verified receipt requires approved opening evidence' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_receipt_opening$;

                CREATE TRIGGER check_verified_receipt_opening BEFORE INSERT ON ims.stock_movements
                    FOR EACH ROW WHEN (NEW.kind = 'receipt') EXECUTE FUNCTION ims.check_verified_receipt_opening();
                REVOKE ALL ON FUNCTION ims.check_verified_receipt_opening() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER check_verified_receipt_opening ON ims.stock_movements;
                DROP FUNCTION ims.check_verified_receipt_opening();
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_reason",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_receipt_delivery",
                schema: "ims",
                table: "stock_postings");

            // Re-applying the earlier constraint fails transactionally if newer rows conflict with it.
            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_reason",
                schema: "ims",
                table: "stock_postings",
                sql: "kind = 'issue' OR coalesce(btrim(reason), '') <> ''");
        }
    }
}
