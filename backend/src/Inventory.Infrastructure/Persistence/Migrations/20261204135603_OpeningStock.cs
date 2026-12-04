using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OpeningStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.AddColumn<Guid>(
                name: "opening_batch_id",
                schema: "ims",
                table: "stock_postings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "opening_line_id",
                schema: "ims",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "opening_batches",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    baseline_date = table.Column<DateOnly>(type: "date", nullable: false),
                    source_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    source_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    prepared_by = table.Column<Guid>(type: "uuid", nullable: false),
                    prepared_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    sign_off_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    decision_operation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_opening_batches", x => x.id);
                    table.CheckConstraint("ck_opening_batches_date", "baseline_date BETWEEN DATE '0001-01-01' AND DATE '9999-12-31'");
                    table.CheckConstraint("ck_opening_batches_decision", "(status IN ('draft', 'pending') AND decided_by IS NULL AND decided_at IS NULL\n    AND decision_reason IS NULL AND decision_operation_id IS NULL AND sign_off_reference IS NULL)\nOR (status IN ('posted', 'rejected') AND decided_by IS NOT NULL AND decided_by <> prepared_by\n    AND decided_at IS NOT NULL AND decided_at >= submitted_at AND decision_operation_id IS NOT NULL\n    AND coalesce(btrim(decision_reason), '') <> ''\n    AND ((status = 'posted' AND coalesce(btrim(sign_off_reference), '') <> '')\n        OR (status = 'rejected' AND sign_off_reference IS NULL)))");
                    table.CheckConstraint("ck_opening_batches_source", "btrim(source_reference) <> '' AND (source_hash IS NULL OR source_hash ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("ck_opening_batches_submission", "(status = 'draft' AND submitted_by IS NULL AND submitted_at IS NULL)\nOR (status IN ('pending', 'posted', 'rejected') AND submitted_by IS NOT NULL\n    AND submitted_by = prepared_by AND submitted_at IS NOT NULL AND submitted_at >= prepared_at)");
                    table.CheckConstraint("ck_opening_batches_version", "version >= 0");
                    table.ForeignKey(
                        name: "fk_opening_batches_decider",
                        column: x => x.decided_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_opening_batches_decision_receipt",
                        column: x => x.decision_operation_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_opening_batches_preparer",
                        column: x => x.prepared_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_opening_batches_submitter",
                        column: x => x.submitted_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "opening_lines",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    source_row_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_opening_lines", x => x.id);
                    table.CheckConstraint("ck_opening_lines_number", "line_no BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_opening_lines_quantity", "quantity BETWEEN 0 AND 999999999999.999999 AND scale(quantity) <= 6");
                    table.CheckConstraint("ck_opening_lines_source", "source_row_reference IS NULL OR btrim(source_row_reference) <> ''");
                    table.ForeignKey(
                        name: "fk_opening_lines_batch",
                        column: x => x.batch_id,
                        principalSchema: "ims",
                        principalTable: "opening_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_opening_lines_material",
                        column: x => x.material_id,
                        principalSchema: "ims",
                        principalTable: "materials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "opening_establishments",
                schema: "ims",
                columns: table => new
                {
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    opening_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    opening_movement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    established_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_opening_establishments", x => x.material_id);
                    table.ForeignKey(
                        name: "fk_opening_establishments_line",
                        column: x => x.opening_line_id,
                        principalSchema: "ims",
                        principalTable: "opening_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_opening_establishments_material",
                        column: x => x.material_id,
                        principalSchema: "ims",
                        principalTable: "materials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_opening_establishments_movement",
                        column: x => x.opening_movement_id,
                        principalSchema: "ims",
                        principalTable: "stock_movements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_opening_establishments_receipt",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stock_postings_opening_batch_id",
                schema: "ims",
                table: "stock_postings",
                column: "opening_batch_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings",
                sql: "kind IN ('receipt', 'issue', 'in_stock_waste', 'opening')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_opening",
                schema: "ims",
                table: "stock_postings",
                sql: "(kind = 'opening') = (opening_batch_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_stock_movements_opening_line_id",
                schema: "ims",
                table: "stock_movements",
                column: "opening_line_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_opening",
                schema: "ims",
                table: "stock_movements",
                sql: "(kind = 'opening') = (opening_line_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements",
                sql: "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6 AND ((kind IN ('receipt', 'opening') AND quantity_delta > 0) OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0))");

            migrationBuilder.CreateIndex(
                name: "ix_opening_batches_approval_queue",
                schema: "ims",
                table: "opening_batches",
                columns: new[] { "status", "prepared_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_opening_batches_decided_by",
                schema: "ims",
                table: "opening_batches",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "IX_opening_batches_decision_operation_id",
                schema: "ims",
                table: "opening_batches",
                column: "decision_operation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_opening_batches_history",
                schema: "ims",
                table: "opening_batches",
                columns: new[] { "prepared_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_opening_batches_prepared_by",
                schema: "ims",
                table: "opening_batches",
                column: "prepared_by");

            migrationBuilder.CreateIndex(
                name: "IX_opening_batches_submitted_by",
                schema: "ims",
                table: "opening_batches",
                column: "submitted_by");

            migrationBuilder.CreateIndex(
                name: "IX_opening_establishments_opening_line_id",
                schema: "ims",
                table: "opening_establishments",
                column: "opening_line_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_opening_establishments_opening_movement_id",
                schema: "ims",
                table: "opening_establishments",
                column: "opening_movement_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_opening_establishments_operation_receipt_id",
                schema: "ims",
                table: "opening_establishments",
                column: "operation_receipt_id");

            migrationBuilder.CreateIndex(
                name: "ix_opening_lines_material_batch",
                schema: "ims",
                table: "opening_lines",
                columns: new[] { "material_id", "batch_id" });

            migrationBuilder.CreateIndex(
                name: "ix_opening_lines_unit",
                schema: "ims",
                table: "opening_lines",
                column: "base_unit_id");

            migrationBuilder.CreateIndex(
                name: "ux_opening_lines_batch_material",
                schema: "ims",
                table: "opening_lines",
                columns: new[] { "batch_id", "material_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_opening_lines_batch_number",
                schema: "ims",
                table: "opening_lines",
                columns: new[] { "batch_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_opening_lines_id_material",
                schema: "ims",
                table: "opening_lines",
                columns: new[] { "id", "material_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_stock_movements_opening_line",
                schema: "ims",
                table: "stock_movements",
                column: "opening_line_id",
                principalSchema: "ims",
                principalTable: "opening_lines",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_stock_postings_opening_batch",
                schema: "ims",
                table: "stock_postings",
                column: "opening_batch_id",
                principalSchema: "ims",
                principalTable: "opening_batches",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""

                ALTER TABLE ims.opening_lines ADD CONSTRAINT fk_opening_lines_material_unit
                    FOREIGN KEY (material_id, base_unit_id) REFERENCES ims.materials (id, base_unit_id) ON DELETE RESTRICT;
                ALTER TABLE ims.opening_establishments ADD CONSTRAINT fk_opening_establishments_line_material
                    FOREIGN KEY (opening_line_id, material_id) REFERENCES ims.opening_lines (id, material_id) ON DELETE RESTRICT;
                ALTER TABLE ims.stock_movements ADD CONSTRAINT fk_stock_movements_opening_material
                    FOREIGN KEY (opening_line_id, material_id) REFERENCES ims.opening_lines (id, material_id) ON DELETE RESTRICT;

                CREATE FUNCTION ims.check_opening_batch_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_opening_batch$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        IF NEW.status <> 'draft' OR NEW.version <> 0 THEN
                            RAISE EXCEPTION 'An opening batch starts as a new draft' USING ERRCODE = '23514';
                        END IF;
                        RETURN NEW;
                    END IF;

                    IF (NEW.id, NEW.prepared_by, NEW.prepared_at, NEW.source_hash)
                        IS DISTINCT FROM (OLD.id, OLD.prepared_by, OLD.prepared_at, OLD.source_hash)
                        OR NEW.version <> OLD.version + 1 THEN
                        RAISE EXCEPTION 'Opening identity and preparation evidence are immutable' USING ERRCODE = '23514';
                    END IF;
                    IF OLD.status = 'draft' AND NEW.status IN ('draft', 'pending') THEN
                        IF NEW.status = 'pending' AND (NEW.baseline_date, NEW.source_reference)
                            IS DISTINCT FROM (OLD.baseline_date, OLD.source_reference) THEN
                            RAISE EXCEPTION 'Submit the existing opening draft' USING ERRCODE = '23514';
                        END IF;
                        RETURN NEW;
                    END IF;

                    IF OLD.status <> 'pending' OR NEW.status NOT IN ('posted', 'rejected')
                        OR (NEW.baseline_date, NEW.source_reference, NEW.submitted_by, NEW.submitted_at)
                            IS DISTINCT FROM (OLD.baseline_date, OLD.source_reference, OLD.submitted_by, OLD.submitted_at)
                        OR NOT EXISTS (
                            SELECT 1 FROM control.operation_receipts AS receipt
                            JOIN identity.users AS staff ON staff.id = receipt.actor_id
                            JOIN identity.user_roles AS membership ON membership.user_id = staff.id
                            JOIN identity.role_permissions AS grant_entry ON grant_entry.role_id = membership.role_id
                            WHERE receipt.id = NEW.decision_operation_id AND receipt.actor_id = NEW.decided_by
                                AND receipt.created_at = NEW.decided_at AND receipt.committed_at IS NULL
                                AND receipt.action = CASE NEW.status WHEN 'posted' THEN 'ApproveOpeningBatch' ELSE 'RejectOpeningBatch' END
                                AND staff.is_active AND NOT staff.must_change_password AND grant_entry.permission_key = 'opening.approve'
                        )
                    THEN
                        RAISE EXCEPTION 'Opening decisions require an independent approver and a pending receipt' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_opening_batch$;
                CREATE TRIGGER check_opening_batch_transition BEFORE INSERT OR UPDATE ON ims.opening_batches
                    FOR EACH ROW EXECUTE FUNCTION ims.check_opening_batch_transition();

                CREATE FUNCTION ims.protect_opening_lines() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_opening_lines$
                DECLARE
                    parent_id uuid;
                    parent_status text;
                BEGIN
                    IF TG_OP = 'UPDATE' THEN
                        RAISE EXCEPTION 'Opening lines are replaced only as a draft set' USING ERRCODE = '23514';
                    END IF;
                    parent_id := CASE TG_OP WHEN 'DELETE' THEN OLD.batch_id ELSE NEW.batch_id END;
                    SELECT status INTO parent_status FROM ims.opening_batches WHERE id = parent_id FOR NO KEY UPDATE;
                    IF parent_status IS DISTINCT FROM 'draft' THEN
                        RAISE EXCEPTION 'Only draft opening lines can change' USING ERRCODE = '23514';
                    END IF;
                    IF TG_OP = 'DELETE' THEN
                        RETURN OLD;
                    END IF;
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.materials AS material
                        JOIN ims.units_of_measure AS unit ON unit.id = material.base_unit_id
                        WHERE material.id = NEW.material_id AND material.base_unit_id = NEW.base_unit_id
                            AND material.is_active AND unit.is_active AND scale(NEW.quantity) <= material.allowed_decimal_places
                    ) THEN
                        RAISE EXCEPTION 'An opening line requires an active material with matching unit and precision' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_opening_lines$;
                CREATE TRIGGER protect_opening_lines BEFORE INSERT OR UPDATE OR DELETE ON ims.opening_lines
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_opening_lines();

                CREATE FUNCTION ims.require_completed_opening_batch() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_completed_opening$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM ims.opening_lines WHERE batch_id = NEW.id) THEN
                        RAISE EXCEPTION 'An opening batch requires lines' USING ERRCODE = '23514';
                    END IF;
                    IF NEW.status = 'posted' AND EXISTS (
                        SELECT 1 FROM ims.opening_lines AS line
                        WHERE line.batch_id = NEW.id AND NOT EXISTS (
                            SELECT 1 FROM ims.opening_establishments AS evidence
                            WHERE evidence.opening_line_id = line.id AND evidence.operation_receipt_id = NEW.decision_operation_id
                        )
                    ) THEN
                        RAISE EXCEPTION 'Every approved opening line requires establishment evidence' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_completed_opening$;
                CREATE CONSTRAINT TRIGGER require_completed_opening_batch AFTER INSERT OR UPDATE ON ims.opening_batches
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_completed_opening_batch();

                CREATE FUNCTION ims.require_opening_evidence() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_opening_evidence$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.opening_lines AS line
                        JOIN ims.opening_batches AS batch ON batch.id = line.batch_id
                        JOIN ims.stock_positions AS position ON position.material_id = line.material_id
                        JOIN control.operation_receipts AS receipt ON receipt.id = NEW.operation_receipt_id
                        JOIN ims.materials AS material ON material.id = line.material_id
                        JOIN ims.units_of_measure AS unit ON unit.id = line.base_unit_id
                        WHERE line.id = NEW.opening_line_id AND line.material_id = NEW.material_id
                            AND material.is_active AND unit.is_active AND scale(line.quantity) <= material.allowed_decimal_places
                            AND batch.status = 'posted' AND batch.decision_operation_id = receipt.id
                            AND receipt.action = 'ApproveOpeningBatch' AND receipt.committed_at IS NOT NULL
                            AND batch.decided_at = NEW.established_at AND batch.decided_by = receipt.actor_id
                            AND position.opening_established AND position.version = 1 AND position.updated_at = NEW.established_at
                            AND position.reserved = 0 AND position.on_hand = line.quantity
                            AND ((line.quantity = 0 AND position.physical_version = 0 AND NEW.opening_movement_id IS NULL)
                                OR (line.quantity > 0 AND position.physical_version = 1 AND EXISTS (
                                    SELECT 1 FROM ims.stock_movements AS movement
                                    JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
                                    WHERE movement.id = NEW.opening_movement_id AND movement.kind = 'opening'
                                        AND movement.opening_line_id = line.id AND movement.material_id = line.material_id
                                        AND movement.base_unit_id = line.base_unit_id AND movement.quantity_delta = line.quantity
                                        AND movement.position_physical_version = 1 AND movement.line_no = line.line_no
                                        AND posting.opening_batch_id = batch.id AND posting.operation_receipt_id = receipt.id
                                )))
                    ) THEN
                        RAISE EXCEPTION 'Opening evidence requires its approved line, matching position and applicable movement' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_opening_evidence$;
                CREATE CONSTRAINT TRIGGER require_opening_evidence AFTER INSERT ON ims.opening_establishments
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_opening_evidence();

                CREATE OR REPLACE FUNCTION ims.check_stock_posting_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_posting_claim$
                BEGIN
                    IF NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts WHERE id = NEW.operation_receipt_id
                            AND actor_id = NEW.actor_id AND committed_at IS NULL AND created_at = NEW.recorded_at
                            AND (NEW.kind <> 'opening' OR action = 'ApproveOpeningBatch')
                    ) THEN
                        RAISE EXCEPTION 'A posting requires its pending operation and Colombo date' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_posting_claim$;

                CREATE OR REPLACE FUNCTION ims.check_stock_movement_source() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_movement_source$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.stock_postings AS posting
                        JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
                        JOIN ims.materials AS material ON material.id = NEW.material_id
                        JOIN ims.stock_positions AS position ON position.material_id = material.id
                        WHERE posting.id = NEW.posting_id AND posting.kind = NEW.kind AND receipt.committed_at IS NULL
                            AND material.is_active AND scale(NEW.quantity_delta) <= material.allowed_decimal_places
                            AND ((NEW.kind <> 'opening' AND position.opening_established)
                                OR (NEW.kind = 'opening' AND EXISTS (
                                    SELECT 1 FROM ims.opening_lines AS line
                                    WHERE line.id = NEW.opening_line_id AND line.batch_id = posting.opening_batch_id
                                        AND line.material_id = NEW.material_id AND line.base_unit_id = NEW.base_unit_id
                                        AND line.quantity = NEW.quantity_delta AND line.line_no = NEW.line_no
                                )))
                    ) THEN
                        RAISE EXCEPTION 'A movement requires a pending posting and a compatible stock source' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_movement_source$;

                CREATE OR REPLACE FUNCTION ims.require_movement_projection() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_movement_projection$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.stock_positions AS position
                        JOIN ims.stock_postings AS posting ON posting.id = NEW.posting_id
                        WHERE position.material_id = NEW.material_id AND position.physical_version = NEW.position_physical_version
                            AND position.updated_at = posting.recorded_at
                    ) OR (NEW.kind = 'opening' AND NOT EXISTS (
                        SELECT 1 FROM ims.opening_establishments WHERE opening_movement_id = NEW.id
                    )) THEN
                        RAISE EXCEPTION 'A movement requires its stock-position revision and opening evidence where applicable' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_movement_projection$;

                CREATE OR REPLACE FUNCTION ims.require_physical_position_effect() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_position_effect$
                BEGIN
                    IF NOT OLD.opening_established THEN
                        IF NOT NEW.opening_established OR OLD.on_hand <> 0 OR OLD.reserved <> 0 OR OLD.version <> 0
                            OR OLD.physical_version <> 0 OR NEW.reserved <> 0 OR NEW.version <> 1 OR NOT EXISTS (
                                SELECT 1 FROM ims.opening_establishments AS evidence
                                JOIN ims.opening_lines AS line ON line.id = evidence.opening_line_id
                                WHERE evidence.material_id = NEW.material_id AND evidence.established_at = NEW.updated_at
                                    AND NEW.on_hand = line.quantity
                                    AND NEW.physical_version = CASE WHEN line.quantity > 0 THEN 1 ELSE 0 END
                            ) THEN
                            RAISE EXCEPTION 'An opening position requires its approved establishment' USING ERRCODE = '23514';
                        END IF;
                        RETURN NULL;
                    END IF;

                    IF NOT NEW.opening_established OR NEW.reserved <> OLD.reserved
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

                DROP TRIGGER require_physical_position_effect ON ims.stock_positions;
                CREATE CONSTRAINT TRIGGER require_physical_position_effect
                    AFTER UPDATE OF on_hand, physical_version, version, updated_at, opening_established ON ims.stock_positions
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.on_hand IS DISTINCT FROM NEW.on_hand OR OLD.physical_version IS DISTINCT FROM NEW.physical_version
                        OR OLD.version IS DISTINCT FROM NEW.version OR OLD.updated_at IS DISTINCT FROM NEW.updated_at
                        OR OLD.opening_established IS DISTINCT FROM NEW.opening_established)
                    EXECUTE FUNCTION ims.require_physical_position_effect();

                GRANT SELECT, INSERT ON TABLE ims.opening_batches, ims.opening_lines, ims.opening_establishments TO ims_runtime;
                GRANT UPDATE (baseline_date, source_reference, status, submitted_by, submitted_at, decided_by, decided_at,
                    decision_reason, sign_off_reference, decision_operation_id, version) ON TABLE ims.opening_batches TO ims_runtime;
                GRANT DELETE ON TABLE ims.opening_lines TO ims_runtime;
                -- Row locks require UPDATE on a column. The line trigger rejects UPDATE.
                GRANT UPDATE (source_row_reference) ON TABLE ims.opening_lines TO ims_runtime;
                GRANT UPDATE (opening_established) ON TABLE ims.stock_positions TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""

                DO $ims_opening_down$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.opening_batches) THEN
                        RAISE EXCEPTION 'Preserve and review opening history before removing the opening schema';
                    END IF;
                END;
                $ims_opening_down$;

                REVOKE UPDATE (opening_established) ON TABLE ims.stock_positions FROM ims_runtime;
                DROP TRIGGER require_physical_position_effect ON ims.stock_positions;
                DROP TRIGGER require_opening_evidence ON ims.opening_establishments;
                DROP TRIGGER require_completed_opening_batch ON ims.opening_batches;
                DROP TRIGGER check_opening_batch_transition ON ims.opening_batches;
                DROP TRIGGER protect_opening_lines ON ims.opening_lines;
                DROP FUNCTION ims.require_opening_evidence();
                DROP FUNCTION ims.require_completed_opening_batch();
                DROP FUNCTION ims.check_opening_batch_transition();
                DROP FUNCTION ims.protect_opening_lines();

                ALTER TABLE ims.stock_movements DROP CONSTRAINT fk_stock_movements_opening_material;

                CREATE OR REPLACE FUNCTION ims.check_stock_posting_claim() RETURNS trigger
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

                CREATE OR REPLACE FUNCTION ims.check_stock_movement_source() RETURNS trigger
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

                CREATE OR REPLACE FUNCTION ims.require_movement_projection() RETURNS trigger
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

                CREATE OR REPLACE FUNCTION ims.require_physical_position_effect() RETURNS trigger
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
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_stock_movements_opening_line",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropForeignKey(
                name: "fk_stock_postings_opening_batch",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropTable(
                name: "opening_establishments",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "opening_lines",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "opening_batches",
                schema: "ims");

            migrationBuilder.DropIndex(
                name: "IX_stock_postings_opening_batch_id",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_opening",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropIndex(
                name: "IX_stock_movements_opening_line_id",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_opening",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "opening_batch_id",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "opening_line_id",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings",
                sql: "kind IN ('receipt', 'issue', 'in_stock_waste')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements",
                sql: "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6 AND ((kind = 'receipt' AND quantity_delta > 0) OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0))");
        }
    }
}
