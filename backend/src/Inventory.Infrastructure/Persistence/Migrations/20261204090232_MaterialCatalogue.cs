using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MaterialCatalogue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_control_audit_events_scope",
                schema: "control",
                table: "audit_events");

            migrationBuilder.EnsureSchema(
                name: "ims");

            migrationBuilder.AddColumn<Guid>(
                name: "operation_receipt_id",
                schema: "control",
                table: "audit_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "material_categories",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    code_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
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
                    table.PrimaryKey("pk_material_categories", x => x.id);
                    table.CheckConstraint("ck_material_categories_label", "btrim(code) <> '' AND btrim(code_key) <> '' AND btrim(name) <> ''");
                    table.CheckConstraint("ck_material_categories_version", "version >= 0");
                    table.ForeignKey(
                        name: "fk_material_categories_created_by",
                        column: x => x.created_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_material_categories_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "operation_receipts",
                schema: "control",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    hash_version = table.Column<short>(type: "smallint", nullable: false),
                    result_metadata = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    committed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_operation_receipts", x => x.id);
                    table.CheckConstraint("ck_operation_receipts_hash", "payload_hash ~ '^[0-9a-f]{64}$' AND hash_version > 0");
                    table.CheckConstraint("ck_operation_receipts_outcome", "(result_metadata IS NULL AND committed_at IS NULL) OR (result_metadata IS NOT NULL AND jsonb_typeof(result_metadata) = 'object' AND committed_at >= created_at AND committed_at IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_operation_receipts_actor",
                        column: x => x.actor_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "units_of_measure",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    symbol_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "C"),
                    max_decimal_places = table.Column<short>(type: "smallint", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    code_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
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
                    table.PrimaryKey("pk_units_of_measure", x => x.id);
                    table.CheckConstraint("ck_units_of_measure_label", "btrim(code) <> '' AND btrim(code_key) <> '' AND btrim(name) <> ''");
                    table.CheckConstraint("ck_units_of_measure_precision", "max_decimal_places BETWEEN 0 AND 6");
                    table.CheckConstraint("ck_units_of_measure_symbol", "btrim(symbol) <> '' AND btrim(symbol_key) <> ''");
                    table.CheckConstraint("ck_units_of_measure_version", "version >= 0");
                    table.ForeignKey(
                        name: "fk_units_of_measure_created_by",
                        column: x => x.created_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_units_of_measure_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "materials",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    allowed_decimal_places = table.Column<short>(type: "smallint", nullable: false),
                    low_stock_threshold = table.Column<decimal>(type: "numeric", nullable: true),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    code_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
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
                    table.PrimaryKey("pk_materials", x => x.id);
                    table.CheckConstraint("ck_materials_label", "btrim(code) <> '' AND btrim(code_key) <> '' AND btrim(name) <> ''");
                    table.CheckConstraint("ck_materials_low_stock_threshold", "low_stock_threshold BETWEEN 0 AND 999999999999.999999 AND scale(low_stock_threshold) <= allowed_decimal_places");
                    table.CheckConstraint("ck_materials_precision", "allowed_decimal_places BETWEEN 0 AND 6");
                    table.CheckConstraint("ck_materials_version", "version >= 0");
                    table.ForeignKey(
                        name: "fk_materials_created_by",
                        column: x => x.created_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_materials_material_categories",
                        column: x => x.category_id,
                        principalSchema: "ims",
                        principalTable: "material_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_materials_units_of_measure",
                        column: x => x.base_unit_id,
                        principalSchema: "ims",
                        principalTable: "units_of_measure",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_materials_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_positions",
                schema: "ims",
                columns: table => new
                {
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    on_hand = table.Column<decimal>(type: "numeric", nullable: false),
                    reserved = table.Column<decimal>(type: "numeric", nullable: false),
                    physical_version = table.Column<long>(type: "bigint", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    opening_established = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_positions", x => x.material_id);
                    table.CheckConstraint("ck_stock_positions_pending", "opening_established OR (on_hand = 0 AND reserved = 0 AND physical_version = 0)");
                    table.CheckConstraint("ck_stock_positions_quantities", "on_hand BETWEEN 0 AND 999999999999.999999 AND reserved BETWEEN 0 AND 999999999999.999999 AND on_hand >= reserved AND scale(on_hand) <= 6 AND scale(reserved) <= 6");
                    table.CheckConstraint("ck_stock_positions_revisions", "physical_version >= 0 AND version >= physical_version");
                    table.ForeignKey(
                        name: "fk_stock_positions_materials",
                        column: x => x.material_id,
                        principalSchema: "ims",
                        principalTable: "materials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_control_audit_events_receipt",
                schema: "control",
                table: "audit_events",
                column: "operation_receipt_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_control_audit_events_scope",
                schema: "control",
                table: "audit_events",
                sql: "scope = 'security' OR (scope = 'business' AND actor_id IS NOT NULL AND operation_receipt_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_material_categories_created_by",
                schema: "ims",
                table: "material_categories",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_material_categories_updated_by",
                schema: "ims",
                table: "material_categories",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ux_material_categories_code_key",
                schema: "ims",
                table: "material_categories",
                column: "code_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_material_categories_name_key",
                schema: "ims",
                table: "material_categories",
                column: "name_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_materials_category_active_name",
                schema: "ims",
                table: "materials",
                columns: new[] { "category_id", "is_active", "name" });

            migrationBuilder.CreateIndex(
                name: "ix_materials_created_by",
                schema: "ims",
                table: "materials",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_materials_unit_active",
                schema: "ims",
                table: "materials",
                columns: new[] { "base_unit_id", "is_active" });

            migrationBuilder.CreateIndex(
                name: "ix_materials_updated_by",
                schema: "ims",
                table: "materials",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ux_materials_code_key",
                schema: "ims",
                table: "materials",
                column: "code_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_materials_id_base_unit",
                schema: "ims",
                table: "materials",
                columns: new[] { "id", "base_unit_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_operation_receipts_created",
                schema: "control",
                table: "operation_receipts",
                columns: new[] { "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_operation_receipts_actor_key",
                schema: "control",
                table: "operation_receipts",
                columns: new[] { "actor_id", "client_operation_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_units_of_measure_created_by",
                schema: "ims",
                table: "units_of_measure",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_units_of_measure_updated_by",
                schema: "ims",
                table: "units_of_measure",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ux_units_of_measure_code_key",
                schema: "ims",
                table: "units_of_measure",
                column: "code_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_units_of_measure_symbol_key",
                schema: "ims",
                table: "units_of_measure",
                column: "symbol_key",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_control_audit_events_receipt",
                schema: "control",
                table: "audit_events",
                column: "operation_receipt_id",
                principalSchema: "control",
                principalTable: "operation_receipts",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE FUNCTION ims.require_pending_material_position() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_position$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.stock_positions
                        WHERE material_id = NEW.id AND NOT opening_established
                            AND on_hand = 0 AND reserved = 0 AND physical_version = 0 AND version = 0
                    ) THEN
                        RAISE EXCEPTION 'A new material requires one pending stock position' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_position$;
                CREATE CONSTRAINT TRIGGER require_pending_material_position
                    AFTER INSERT ON ims.materials DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION ims.require_pending_material_position();

                CREATE FUNCTION control.require_committed_operation_receipt() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_receipt$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts
                        WHERE id = NEW.id AND committed_at IS NOT NULL AND result_metadata IS NOT NULL
                    ) THEN
                        RAISE EXCEPTION 'An operation receipt requires its committed outcome' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_receipt$;
                CREATE CONSTRAINT TRIGGER require_committed_operation_receipt
                    AFTER INSERT OR UPDATE ON control.operation_receipts DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION control.require_committed_operation_receipt();

                CREATE FUNCTION control.protect_committed_operation_receipt() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_receipt_update$
                BEGIN
                    IF OLD.committed_at IS NOT NULL THEN
                        RAISE EXCEPTION 'A committed operation receipt is immutable' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_receipt_update$;
                CREATE TRIGGER protect_committed_operation_receipt
                    BEFORE UPDATE ON control.operation_receipts
                    FOR EACH ROW EXECUTE FUNCTION control.protect_committed_operation_receipt();

                GRANT USAGE ON SCHEMA ims TO ims_runtime;
                GRANT SELECT, INSERT ON TABLE ims.material_categories, ims.units_of_measure, ims.materials, ims.stock_positions
                    TO ims_runtime;
                GRANT UPDATE (code, code_key, name, name_key, is_active, updated_at, updated_by, version)
                    ON TABLE ims.material_categories TO ims_runtime;
                GRANT UPDATE (code, code_key, name, symbol, symbol_key, max_decimal_places, is_active, updated_at, updated_by, version)
                    ON TABLE ims.units_of_measure TO ims_runtime;
                GRANT UPDATE (code, code_key, name, category_id, base_unit_id, allowed_decimal_places, low_stock_threshold,
                              notes, is_active, updated_at, updated_by, version)
                    ON TABLE ims.materials TO ims_runtime;
                -- PostgreSQL row locks need UPDATE on at least one column. Catalogue writers cannot update quantities or revisions.
                GRANT UPDATE (updated_at) ON TABLE ims.stock_positions TO ims_runtime;
                GRANT SELECT, INSERT ON TABLE control.operation_receipts TO ims_runtime;
                GRANT UPDATE (result_metadata, committed_at) ON TABLE control.operation_receipts TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                REVOKE USAGE ON SCHEMA ims FROM ims_runtime;
                DROP TRIGGER require_pending_material_position ON ims.materials;
                DROP FUNCTION ims.require_pending_material_position();
                DROP TRIGGER require_committed_operation_receipt ON control.operation_receipts;
                DROP TRIGGER protect_committed_operation_receipt ON control.operation_receipts;
                DROP FUNCTION control.require_committed_operation_receipt();
                DROP FUNCTION control.protect_committed_operation_receipt();
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_control_audit_events_receipt",
                schema: "control",
                table: "audit_events");

            migrationBuilder.DropTable(
                name: "operation_receipts",
                schema: "control");

            migrationBuilder.DropTable(
                name: "stock_positions",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "materials",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "material_categories",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "units_of_measure",
                schema: "ims");

            migrationBuilder.DropIndex(
                name: "ix_control_audit_events_receipt",
                schema: "control",
                table: "audit_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_control_audit_events_scope",
                schema: "control",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "operation_receipt_id",
                schema: "control",
                table: "audit_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_control_audit_events_scope",
                schema: "control",
                table: "audit_events",
                sql: "scope = 'security' OR (scope = 'business' AND actor_id IS NOT NULL)");
        }
    }
}
