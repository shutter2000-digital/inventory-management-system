using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StockTransactionKernel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stock_postings",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    delivery_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_postings", x => x.id);
                    table.CheckConstraint("ck_stock_postings_effective_date", "effective_date BETWEEN DATE '0001-01-01' AND DATE '9999-12-31'");
                    table.CheckConstraint("ck_stock_postings_kind", "kind IN ('receipt', 'issue', 'in_stock_waste')");
                    table.CheckConstraint("ck_stock_postings_reason", "kind = 'issue' OR coalesce(btrim(reason), '') <> ''");
                    table.CheckConstraint("ck_stock_postings_reference", "kind = 'receipt' OR delivery_reference IS NULL");
                    table.ForeignKey(
                        name: "fk_stock_postings_actor",
                        column: x => x.actor_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_postings_receipt",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_movements",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    posting_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    quantity_delta = table.Column<decimal>(type: "numeric", nullable: false),
                    non_job_purpose = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    position_physical_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_movements", x => x.id);
                    table.CheckConstraint("ck_stock_movements_purpose", "(kind = 'issue' AND coalesce(btrim(non_job_purpose), '') <> '') OR (kind <> 'issue' AND non_job_purpose IS NULL)");
                    table.CheckConstraint("ck_stock_movements_quantity", "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6 AND ((kind = 'receipt' AND quantity_delta > 0) OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0))");
                    table.CheckConstraint("ck_stock_movements_revisions", "line_no > 0 AND position_physical_version > 0");
                    table.ForeignKey(
                        name: "fk_stock_movements_material",
                        column: x => x.material_id,
                        principalSchema: "ims",
                        principalTable: "materials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_movements_posting",
                        column: x => x.posting_id,
                        principalSchema: "ims",
                        principalTable: "stock_postings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_history",
                schema: "ims",
                table: "stock_movements",
                columns: new[] { "material_id", "position_physical_version", "line_no" });

            migrationBuilder.CreateIndex(
                name: "ux_stock_movements_posting_line",
                schema: "ims",
                table: "stock_movements",
                columns: new[] { "posting_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stock_postings_actor_id",
                schema: "ims",
                table: "stock_postings",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_postings_effective_date",
                schema: "ims",
                table: "stock_postings",
                columns: new[] { "effective_date", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_postings_recorded_at",
                schema: "ims",
                table: "stock_postings",
                columns: new[] { "recorded_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_stock_postings_receipt",
                schema: "ims",
                table: "stock_postings",
                column: "operation_receipt_id",
                unique: true);

            migrationBuilder.Sql("""

                ALTER TABLE ims.stock_movements ADD CONSTRAINT fk_stock_movements_material_unit
                    FOREIGN KEY (material_id, base_unit_id) REFERENCES ims.materials (id, base_unit_id)
                    ON DELETE RESTRICT;

                CREATE OR REPLACE FUNCTION control.require_committed_operation_receipt() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $ims_receipt$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts AS receipt
                        JOIN control.audit_events AS event ON event.operation_receipt_id = receipt.id
                            AND event.scope = 'business' AND event.actor_id = receipt.actor_id AND event.action = receipt.action
                        WHERE receipt.id = NEW.id AND receipt.committed_at IS NOT NULL
                            AND jsonb_typeof(receipt.result_metadata->'status') = 'number'
                            AND receipt.result_metadata->>'status' ~ '^2[0-9]{2}$'
                            AND receipt.result_metadata ? 'body'
                            AND receipt.result_metadata->>'targetId' = event.target_id
                    ) THEN
                        RAISE EXCEPTION 'A completed operation requires its outcome and business audit' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_receipt$;
                REVOKE EXECUTE ON FUNCTION control.require_committed_operation_receipt() FROM PUBLIC;

                CREATE FUNCTION control.link_pending_business_audit() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_business_audit$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts
                        WHERE id = NEW.operation_receipt_id AND actor_id = NEW.actor_id AND action = NEW.action
                            AND committed_at IS NULL
                    ) THEN
                        RAISE EXCEPTION 'A business audit must belong to the pending operation' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_business_audit$;
                CREATE TRIGGER link_pending_business_audit BEFORE INSERT ON control.audit_events
                    FOR EACH ROW WHEN (NEW.scope = 'business') EXECUTE FUNCTION control.link_pending_business_audit();

                CREATE FUNCTION ims.check_stock_posting_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_posting_claim$
                BEGIN
                    IF NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts WHERE id = NEW.operation_receipt_id
                            AND actor_id = NEW.actor_id AND committed_at IS NULL AND created_at = NEW.recorded_at
                    ) THEN
                        RAISE EXCEPTION 'A posting requires its pending operation and Colombo date' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_posting_claim$;
                CREATE TRIGGER check_stock_posting_claim BEFORE INSERT ON ims.stock_postings
                    FOR EACH ROW EXECUTE FUNCTION ims.check_stock_posting_claim();

                CREATE FUNCTION ims.check_stock_movement_source() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_movement_source$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.stock_postings AS posting
                        JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
                        JOIN ims.materials AS material ON material.id = NEW.material_id
                        JOIN ims.stock_positions AS position ON position.material_id = material.id
                        WHERE posting.id = NEW.posting_id AND posting.kind = NEW.kind AND receipt.committed_at IS NULL
                            AND material.is_active AND position.opening_established
                            AND scale(NEW.quantity_delta) <= material.allowed_decimal_places
                    ) THEN
                        RAISE EXCEPTION 'A movement requires a pending posting and an initialized compatible material' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_movement_source$;
                CREATE TRIGGER check_stock_movement_source BEFORE INSERT ON ims.stock_movements
                    FOR EACH ROW EXECUTE FUNCTION ims.check_stock_movement_source();

                CREATE FUNCTION ims.require_posting_lines() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_posting_lines$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM ims.stock_movements WHERE posting_id = NEW.id) THEN
                        RAISE EXCEPTION 'A physical posting requires movement lines' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_posting_lines$;
                CREATE CONSTRAINT TRIGGER require_posting_lines AFTER INSERT ON ims.stock_postings
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_posting_lines();

                CREATE FUNCTION ims.require_movement_projection() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_movement_projection$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.stock_positions AS position
                        JOIN ims.stock_postings AS posting ON posting.id = NEW.posting_id
                        WHERE position.material_id = NEW.material_id AND position.physical_version = NEW.position_physical_version
                            AND position.updated_at = posting.recorded_at
                    ) THEN
                        RAISE EXCEPTION 'A movement requires its stock-position revision' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_movement_projection$;
                CREATE CONSTRAINT TRIGGER require_movement_projection AFTER INSERT ON ims.stock_movements
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_movement_projection();

                CREATE FUNCTION ims.require_physical_position_effect() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_position_effect$
                BEGIN
                    IF NOT OLD.opening_established OR NOT NEW.opening_established OR NEW.reserved <> OLD.reserved
                        OR NEW.physical_version <> OLD.physical_version + 1 OR NEW.version <> OLD.version + 1 OR NOT EXISTS (
                            SELECT 1 FROM ims.stock_movements AS movement
                            JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
                            WHERE movement.material_id = NEW.material_id AND movement.position_physical_version = NEW.physical_version
                            HAVING count(DISTINCT posting.id) = 1 AND sum(movement.quantity_delta) = NEW.on_hand - OLD.on_hand
                                AND bool_and(posting.recorded_at = NEW.updated_at)
                        )
                    THEN
                        RAISE EXCEPTION 'A position update requires the matching physical movements' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_position_effect$;
                CREATE CONSTRAINT TRIGGER require_physical_position_effect
                    AFTER UPDATE OF on_hand, physical_version, version, updated_at ON ims.stock_positions
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.on_hand IS DISTINCT FROM NEW.on_hand OR OLD.physical_version IS DISTINCT FROM NEW.physical_version
                        OR OLD.version IS DISTINCT FROM NEW.version OR OLD.updated_at IS DISTINCT FROM NEW.updated_at)
                    EXECUTE FUNCTION ims.require_physical_position_effect();

                REVOKE INSERT ON TABLE control.operation_receipts FROM ims_runtime;
                GRANT INSERT (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                    ON TABLE control.operation_receipts TO ims_runtime;
                GRANT SELECT, INSERT ON TABLE ims.stock_postings, ims.stock_movements TO ims_runtime;
                GRANT UPDATE (on_hand, physical_version, version) ON TABLE ims.stock_positions TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""

                DO $ims_ledger_down$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.stock_postings) THEN
                        RAISE EXCEPTION 'Export and review physical history before rolling back the ledger schema';
                    END IF;
                END;
                $ims_ledger_down$;
                REVOKE UPDATE (on_hand, physical_version, version) ON TABLE ims.stock_positions FROM ims_runtime;
                REVOKE INSERT (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                    ON TABLE control.operation_receipts FROM ims_runtime;
                GRANT INSERT ON TABLE control.operation_receipts TO ims_runtime;

                DROP TRIGGER require_physical_position_effect ON ims.stock_positions;
                DROP TRIGGER require_movement_projection ON ims.stock_movements;
                DROP TRIGGER require_posting_lines ON ims.stock_postings;
                DROP TRIGGER check_stock_movement_source ON ims.stock_movements;
                DROP TRIGGER check_stock_posting_claim ON ims.stock_postings;
                DROP TRIGGER link_pending_business_audit ON control.audit_events;
                DROP FUNCTION ims.require_physical_position_effect();
                DROP FUNCTION ims.require_movement_projection();
                DROP FUNCTION ims.require_posting_lines();
                DROP FUNCTION ims.check_stock_movement_source();
                DROP FUNCTION ims.check_stock_posting_claim();
                DROP FUNCTION control.link_pending_business_audit();

                CREATE OR REPLACE FUNCTION control.require_committed_operation_receipt() RETURNS trigger
                LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog AS $ims_receipt$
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
                GRANT EXECUTE ON FUNCTION control.require_committed_operation_receipt() TO PUBLIC;
                """);

            migrationBuilder.DropTable(
                name: "stock_movements",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "stock_postings",
                schema: "ims");
        }
    }
}
