using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SupplierCatalogue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "supplier_id",
                schema: "ims",
                table: "stock_postings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "suppliers",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contact_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    phone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    reference_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "C"),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_suppliers", x => x.id);
                    table.CheckConstraint("ck_suppliers_label", "btrim(reference) <> '' AND btrim(reference_key) <> '' AND btrim(name) <> ''");
                    table.CheckConstraint("ck_suppliers_version", "version >= 0");
                    table.ForeignKey(
                        name: "fk_suppliers_created_by",
                        column: x => x.created_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_suppliers_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_postings_supplier_date",
                schema: "ims",
                table: "stock_postings",
                columns: new[] { "supplier_id", "effective_date" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_supplier",
                schema: "ims",
                table: "stock_postings",
                sql: "supplier_id IS NULL OR (kind = 'receipt' AND coalesce(btrim(delivery_reference), '') <> '')");

            migrationBuilder.CreateIndex(
                name: "ix_suppliers_active_name",
                schema: "ims",
                table: "suppliers",
                columns: new[] { "is_active", "name", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_suppliers_created_by",
                schema: "ims",
                table: "suppliers",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_suppliers_updated_by",
                schema: "ims",
                table: "suppliers",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ux_suppliers_reference_key",
                schema: "ims",
                table: "suppliers",
                column: "reference_key",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_stock_postings_supplier",
                schema: "ims",
                table: "stock_postings",
                column: "supplier_id",
                principalSchema: "ims",
                principalTable: "suppliers",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE FUNCTION ims.check_supplier_revision() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $supplier$
                BEGIN
                    IF NOT OLD.is_active OR NEW.version <> OLD.version + 1 THEN
                        RAISE EXCEPTION 'An active supplier update must advance its revision once' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END
                $supplier$;

                CREATE TRIGGER check_supplier_revision BEFORE UPDATE ON ims.suppliers
                    FOR EACH ROW EXECUTE FUNCTION ims.check_supplier_revision();

                CREATE FUNCTION ims.check_receipt_supplier() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $supplier$
                DECLARE supplier_active boolean;
                BEGIN
                    -- Share the catalogue write lock. The foreign key checks supplier existence.
                    SELECT s.is_active INTO supplier_active FROM ims.suppliers AS s
                    WHERE s.id = NEW.supplier_id FOR NO KEY UPDATE;
                    IF supplier_active IS FALSE THEN
                        RAISE EXCEPTION 'A new receipt requires an active supplier' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END
                $supplier$;

                CREATE TRIGGER check_receipt_supplier BEFORE INSERT ON ims.stock_postings
                    FOR EACH ROW WHEN (NEW.supplier_id IS NOT NULL) EXECUTE FUNCTION ims.check_receipt_supplier();

                REVOKE ALL ON FUNCTION ims.check_supplier_revision(), ims.check_receipt_supplier() FROM PUBLIC;
                GRANT SELECT, INSERT ON TABLE ims.suppliers TO ims_runtime;
                GRANT UPDATE (reference, reference_key, name, contact_name, phone, email, notes, is_active,
                    version, updated_at, updated_by) ON TABLE ims.suppliers TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $supplier$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.suppliers) THEN
                        RAISE EXCEPTION 'Preserve and review supplier records before removing the supplier catalogue';
                    END IF;
                END
                $supplier$;
                DROP TRIGGER check_receipt_supplier ON ims.stock_postings;
                DROP TRIGGER check_supplier_revision ON ims.suppliers;
                DROP FUNCTION ims.check_receipt_supplier(), ims.check_supplier_revision();
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_stock_postings_supplier",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropTable(
                name: "suppliers",
                schema: "ims");

            migrationBuilder.DropIndex(
                name: "ix_stock_postings_supplier_date",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_supplier",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "supplier_id",
                schema: "ims",
                table: "stock_postings");
        }
    }
}
