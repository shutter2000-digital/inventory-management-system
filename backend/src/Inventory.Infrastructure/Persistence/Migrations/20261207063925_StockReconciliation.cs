using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StockReconciliation : Migration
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
                name: "adjustment_request_id",
                schema: "ims",
                table: "stock_postings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "stock_counts",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity_precision = table.Column<short>(type: "smallint", nullable: false),
                    observed_quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    expected_on_hand = table.Column<decimal>(type: "numeric", nullable: false),
                    physical_version_at_count = table.Column<long>(type: "bigint", nullable: false),
                    counted_by = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    counted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_counts", x => x.id);
                    table.CheckConstraint("ck_stock_counts_quantity", "quantity_precision BETWEEN 0 AND 6 AND physical_version_at_count >= 0\nAND observed_quantity BETWEEN 0 AND 999999999999.999999\nAND expected_on_hand BETWEEN 0 AND 999999999999.999999\nAND scale(observed_quantity) <= quantity_precision AND scale(expected_on_hand) <= quantity_precision");
                    table.CheckConstraint("ck_stock_counts_time", "counted_at = recorded_at");
                    table.ForeignKey(
                        name: "fk_stock_counts_actor",
                        column: x => x.counted_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_counts_material",
                        column: x => x.material_id,
                        principalSchema: "ims",
                        principalTable: "materials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_counts_receipt",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_counts_unit",
                        column: x => x.base_unit_id,
                        principalSchema: "ims",
                        principalTable: "units_of_measure",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "adjustment_requests",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    count_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity_delta = table.Column<decimal>(type: "numeric", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    request_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decision_operation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_adjustment_requests", x => x.id);
                    table.CheckConstraint("ck_adjustment_requests_decision", "(status = 'pending' AND version = 0 AND decided_by IS NULL AND decided_at IS NULL\n    AND decision_reason IS NULL AND decision_operation_id IS NULL)\nOR (status IN ('posted', 'rejected') AND version = 1 AND decided_by IS NOT NULL AND decided_by <> requested_by\n    AND decided_at IS NOT NULL AND decision_reason IS NOT NULL AND decision_reason !~ '^[[:space:][:punct:]]*$'\n    AND decision_operation_id IS NOT NULL)");
                    table.CheckConstraint("ck_adjustment_requests_quantity", "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND quantity_delta <> 0 AND scale(quantity_delta) <= 6");
                    table.CheckConstraint("ck_adjustment_requests_reason", "reason !~ '^[[:space:][:punct:]]*$'");
                    table.ForeignKey(
                        name: "fk_adjustment_requests_count",
                        column: x => x.count_id,
                        principalSchema: "ims",
                        principalTable: "stock_counts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_adjustment_requests_decision_receipt",
                        column: x => x.decision_operation_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_adjustment_requests_request_receipt",
                        column: x => x.request_operation_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_adjustment_requests_requester",
                        column: x => x.requested_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_adjustment_requests_reviewer",
                        column: x => x.decided_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_stock_postings_adjustment_request",
                schema: "ims",
                table: "stock_postings",
                column: "adjustment_request_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_adjustment",
                schema: "ims",
                table: "stock_postings",
                sql: "(kind = 'adjustment') = (adjustment_request_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings",
                sql: "kind IN ('receipt', 'issue', 'in_stock_waste', 'opening', 'reusable_return', 'adjustment')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements",
                sql: "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6 AND ((kind IN ('receipt', 'opening', 'reusable_return') AND quantity_delta > 0) OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0) OR (kind = 'adjustment' AND quantity_delta <> 0))");

            migrationBuilder.CreateIndex(
                name: "ix_adjustment_requests_date",
                schema: "ims",
                table: "adjustment_requests",
                columns: new[] { "requested_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_adjustment_requests_decided_by",
                schema: "ims",
                table: "adjustment_requests",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "ix_adjustment_requests_queue",
                schema: "ims",
                table: "adjustment_requests",
                columns: new[] { "status", "requested_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_adjustment_requests_requested_by",
                schema: "ims",
                table: "adjustment_requests",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "ux_adjustment_requests_decision_receipt",
                schema: "ims",
                table: "adjustment_requests",
                column: "decision_operation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_adjustment_requests_open_count",
                schema: "ims",
                table: "adjustment_requests",
                column: "count_id",
                unique: true,
                filter: "status IN ('pending', 'posted')");

            migrationBuilder.CreateIndex(
                name: "ux_adjustment_requests_request_receipt",
                schema: "ims",
                table: "adjustment_requests",
                column: "request_operation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stock_counts_base_unit_id",
                schema: "ims",
                table: "stock_counts",
                column: "base_unit_id");

            migrationBuilder.CreateIndex(
                name: "IX_stock_counts_counted_by",
                schema: "ims",
                table: "stock_counts",
                column: "counted_by");

            migrationBuilder.CreateIndex(
                name: "ix_stock_counts_date",
                schema: "ims",
                table: "stock_counts",
                columns: new[] { "recorded_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_counts_material_date",
                schema: "ims",
                table: "stock_counts",
                columns: new[] { "material_id", "recorded_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_stock_counts_receipt",
                schema: "ims",
                table: "stock_counts",
                column: "operation_receipt_id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_stock_postings_adjustment_request",
                schema: "ims",
                table: "stock_postings",
                column: "adjustment_request_id",
                principalSchema: "ims",
                principalTable: "adjustment_requests",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.Sql("""
                CREATE FUNCTION ims.protect_reconciliation_history() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_reconciliation_history$
                BEGIN
                    RAISE EXCEPTION 'Reconciliation evidence is immutable'
                        USING ERRCODE = '23514', CONSTRAINT = 'stock_reconciliation_immutable';
                END;
                $ims_reconciliation_history$;

                CREATE FUNCTION ims.check_stock_count_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_stock_count$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.stock_positions AS position
                        JOIN ims.materials AS material ON material.id = position.material_id
                        JOIN ims.opening_establishments AS opening ON opening.material_id = material.id
                        WHERE position.material_id = NEW.material_id AND position.physical_version = NEW.physical_version_at_count
                            AND position.on_hand = NEW.expected_on_hand AND position.opening_established
                            AND material.is_active AND material.base_unit_id = NEW.base_unit_id
                            AND material.allowed_decimal_places = NEW.quantity_precision
                        FOR NO KEY UPDATE OF position
                    ) OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts
                        WHERE id = NEW.operation_receipt_id AND action = 'RecordStockCount'
                            AND actor_id = NEW.counted_by AND created_at = NEW.recorded_at AND committed_at IS NULL
                    ) THEN
                        RAISE EXCEPTION 'A stock count requires a current position and pending observation receipt'
                            USING ERRCODE = '23514', CONSTRAINT = 'stock_count_claim';
                    END IF;
                    RETURN NEW;
                END;
                $ims_stock_count$;
                CREATE TRIGGER check_stock_count_claim BEFORE INSERT ON ims.stock_counts
                    FOR EACH ROW EXECUTE FUNCTION ims.check_stock_count_claim();
                CREATE TRIGGER protect_stock_counts BEFORE UPDATE OR DELETE ON ims.stock_counts
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_reconciliation_history();
                CREATE TRIGGER protect_stock_counts_truncate BEFORE TRUNCATE ON ims.stock_counts
                    FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_reconciliation_history();

                CREATE FUNCTION ims.check_adjustment_request_change() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_adjustment_request$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        IF NEW.status <> 'pending' OR NOT EXISTS (
                            SELECT 1 FROM ims.stock_counts AS count
                            JOIN ims.stock_positions AS position ON position.material_id = count.material_id
                            JOIN ims.materials AS material ON material.id = count.material_id
                            WHERE count.id = NEW.count_id AND NEW.quantity_delta = count.observed_quantity - count.expected_on_hand
                                AND position.physical_version = count.physical_version_at_count
                                AND position.on_hand = count.expected_on_hand AND material.is_active
                            FOR NO KEY UPDATE OF position
                        ) OR NOT EXISTS (
                            SELECT 1 FROM control.operation_receipts
                            WHERE id = NEW.request_operation_id AND action = 'RequestStockAdjustment'
                                AND actor_id = NEW.requested_by AND created_at = NEW.requested_at AND committed_at IS NULL
                        ) THEN
                            RAISE EXCEPTION 'An adjustment request requires a current nonzero count discrepancy and pending receipt'
                                USING ERRCODE = '23514', CONSTRAINT = 'adjustment_request_claim';
                        END IF;
                    ELSE
                        IF OLD.status <> 'pending' OR NEW.status NOT IN ('posted', 'rejected')
                            OR (NEW.id, NEW.count_id, NEW.quantity_delta, NEW.reason, NEW.requested_by, NEW.requested_at, NEW.request_operation_id)
                                IS DISTINCT FROM
                               (OLD.id, OLD.count_id, OLD.quantity_delta, OLD.reason, OLD.requested_by, OLD.requested_at, OLD.request_operation_id)
                            OR NOT EXISTS (
                                SELECT 1 FROM control.operation_receipts
                                WHERE id = NEW.decision_operation_id AND actor_id = NEW.decided_by
                                    AND action = CASE NEW.status WHEN 'posted' THEN 'ApproveStockAdjustment' ELSE 'RejectStockAdjustment' END
                                    AND created_at = NEW.decided_at AND committed_at IS NULL
                            ) THEN
                            RAISE EXCEPTION 'Only a pending adjustment can receive one linked decision'
                                USING ERRCODE = '23514', CONSTRAINT = 'adjustment_decision_claim';
                        END IF;
                    END IF;
                    RETURN NEW;
                END;
                $ims_adjustment_request$;
                CREATE TRIGGER check_adjustment_request_change BEFORE INSERT OR UPDATE ON ims.adjustment_requests
                    FOR EACH ROW EXECUTE FUNCTION ims.check_adjustment_request_change();
                CREATE TRIGGER protect_adjustment_requests_delete BEFORE DELETE ON ims.adjustment_requests
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_reconciliation_history();
                CREATE TRIGGER protect_adjustment_requests_truncate BEFORE TRUNCATE ON ims.adjustment_requests
                    FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_reconciliation_history();

                CREATE FUNCTION ims.check_adjustment_posting_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_adjustment_posting_claim$
                DECLARE
                    receipt_action text;
                BEGIN
                    SELECT action INTO receipt_action FROM control.operation_receipts WHERE id = NEW.operation_receipt_id;
                    IF (NEW.kind = 'adjustment') IS DISTINCT FROM (receipt_action = 'ApproveStockAdjustment')
                        OR receipt_action IN ('RecordStockCount', 'RequestStockAdjustment', 'RejectStockAdjustment') THEN
                        RAISE EXCEPTION 'Only an approved adjustment can produce an adjustment posting'
                            USING ERRCODE = '23514', CONSTRAINT = 'adjustment_posting_claim';
                    END IF;
                    RETURN NEW;
                END;
                $ims_adjustment_posting_claim$;
                CREATE TRIGGER check_adjustment_posting_claim BEFORE INSERT ON ims.stock_postings
                    FOR EACH ROW EXECUTE FUNCTION ims.check_adjustment_posting_claim();

                CREATE FUNCTION ims.require_adjustment_posting_decision() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_adjustment_posting_decision$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.adjustment_requests AS request
                        WHERE request.id = NEW.adjustment_request_id AND request.status = 'posted'
                            AND request.decision_operation_id = NEW.operation_receipt_id AND request.decided_by = NEW.actor_id
                            AND request.decided_at = NEW.recorded_at AND request.decision_reason = NEW.reason
                    ) THEN
                        RAISE EXCEPTION 'An adjustment posting must match its final approval'
                            USING ERRCODE = '23514', CONSTRAINT = 'adjustment_posting_decision';
                    END IF;
                    RETURN NULL;
                END;
                $ims_adjustment_posting_decision$;
                CREATE CONSTRAINT TRIGGER require_adjustment_posting_decision AFTER INSERT ON ims.stock_postings
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.kind = 'adjustment')
                    EXECUTE FUNCTION ims.require_adjustment_posting_decision();

                -- Runtime audit access remains insert-only. Inspect only the receipt and evidence paired to this write.
                CREATE FUNCTION ims.require_reconciliation_evidence() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $ims_reconciliation_evidence$
                DECLARE
                    evidence_receipt uuid;
                    evidence_target text;
                    evidence_actor uuid;
                    evidence_time timestamptz;
                    evidence_action text;
                BEGIN
                    IF TG_TABLE_NAME = 'stock_counts' THEN
                        evidence_receipt := NEW.operation_receipt_id;
                        evidence_target := 'stock_count';
                        evidence_actor := NEW.counted_by;
                        evidence_time := NEW.recorded_at;
                        evidence_action := 'RecordStockCount';
                    ELSIF TG_OP = 'INSERT' THEN
                        evidence_receipt := NEW.request_operation_id;
                        evidence_target := 'adjustment_request';
                        evidence_actor := NEW.requested_by;
                        evidence_time := NEW.requested_at;
                        evidence_action := 'RequestStockAdjustment';
                    ELSE
                        evidence_receipt := NEW.decision_operation_id;
                        evidence_target := 'adjustment_request';
                        evidence_actor := NEW.decided_by;
                        evidence_time := NEW.decided_at;
                        evidence_action := CASE NEW.status WHEN 'posted' THEN 'ApproveStockAdjustment' ELSE 'RejectStockAdjustment' END;
                    END IF;

                    IF NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts AS receipt
                        JOIN control.audit_events AS audit ON audit.operation_receipt_id = receipt.id
                        WHERE receipt.id = evidence_receipt AND receipt.action = evidence_action AND receipt.committed_at IS NOT NULL
                            AND audit.scope = 'business' AND audit.action = receipt.action AND audit.target_type = evidence_target
                            AND audit.target_id = NEW.id::text AND audit.actor_id = evidence_actor AND audit.recorded_at = evidence_time
                    ) THEN
                        RAISE EXCEPTION 'Reconciliation requires matching committed audit evidence'
                            USING ERRCODE = '23514', CONSTRAINT = 'stock_reconciliation_audit';
                    END IF;

                    IF evidence_action = 'ApproveStockAdjustment' THEN
                        IF NOT EXISTS (
                            SELECT 1 FROM ims.stock_postings AS posting
                            JOIN ims.stock_movements AS movement ON movement.posting_id = posting.id
                            JOIN ims.stock_counts AS count ON count.id = NEW.count_id
                            JOIN ims.stock_positions AS position ON position.material_id = count.material_id
                            JOIN ims.materials AS material ON material.id = position.material_id
                            WHERE posting.adjustment_request_id = NEW.id AND posting.kind = 'adjustment'
                                AND posting.operation_receipt_id = evidence_receipt
                                AND movement.kind = 'adjustment' AND movement.line_no = 1
                                AND movement.material_id = count.material_id AND movement.base_unit_id = count.base_unit_id
                                AND movement.quantity_delta = NEW.quantity_delta
                                AND movement.position_physical_version = count.physical_version_at_count + 1
                                AND position.physical_version = movement.position_physical_version
                                AND position.on_hand = count.observed_quantity AND position.reserved <= position.on_hand
                                AND material.is_active AND material.base_unit_id = count.base_unit_id
                                AND material.allowed_decimal_places = count.quantity_precision
                                AND (SELECT count(*) FROM ims.stock_movements WHERE posting_id = posting.id) = 1
                        ) THEN
                            RAISE EXCEPTION 'Approval requires one adjustment against the current count and stock projection'
                                USING ERRCODE = '23514', CONSTRAINT = 'stock_adjustment_effect';
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $ims_reconciliation_evidence$;
                REVOKE ALL ON FUNCTION ims.require_reconciliation_evidence() FROM PUBLIC;
                CREATE CONSTRAINT TRIGGER require_count_evidence AFTER INSERT ON ims.stock_counts
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_reconciliation_evidence();
                CREATE CONSTRAINT TRIGGER require_adjustment_evidence AFTER INSERT OR UPDATE ON ims.adjustment_requests
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_reconciliation_evidence();

                CREATE FUNCTION ims.protect_pending_adjustment_material() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_protect_adjustment_material$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM ims.adjustment_requests AS request
                        JOIN ims.stock_counts AS count ON count.id = request.count_id
                        WHERE count.material_id = NEW.id AND request.status = 'pending'
                    ) THEN
                        RAISE EXCEPTION 'A material with a pending adjustment cannot be archived'
                            USING ERRCODE = '23514', CONSTRAINT = 'material_pending_adjustment';
                    END IF;
                    RETURN NEW;
                END;
                $ims_protect_adjustment_material$;
                CREATE TRIGGER protect_pending_adjustment_material BEFORE UPDATE ON ims.materials
                    FOR EACH ROW WHEN (OLD.is_active AND NOT NEW.is_active)
                    EXECUTE FUNCTION ims.protect_pending_adjustment_material();

                GRANT SELECT, INSERT ON ims.stock_counts, ims.adjustment_requests TO ims_runtime;
                GRANT UPDATE (status, decided_by, decided_at, decision_reason, decision_operation_id, version)
                    ON ims.adjustment_requests TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $ims_reconciliation_downgrade$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.stock_counts) OR EXISTS (SELECT 1 FROM ims.adjustment_requests) THEN
                        RAISE EXCEPTION 'Cannot downgrade while stock reconciliation history exists' USING ERRCODE = '23514';
                    END IF;
                END;
                $ims_reconciliation_downgrade$;
                DROP TRIGGER protect_pending_adjustment_material ON ims.materials;
                DROP TRIGGER require_adjustment_posting_decision ON ims.stock_postings;
                DROP TRIGGER check_adjustment_posting_claim ON ims.stock_postings;
                DROP TRIGGER require_count_evidence ON ims.stock_counts;
                DROP TRIGGER require_adjustment_evidence ON ims.adjustment_requests;
                DROP TRIGGER check_stock_count_claim ON ims.stock_counts;
                DROP TRIGGER check_adjustment_request_change ON ims.adjustment_requests;
                DROP FUNCTION ims.protect_pending_adjustment_material();
                DROP FUNCTION ims.require_adjustment_posting_decision();
                DROP FUNCTION ims.check_adjustment_posting_claim();
                DROP FUNCTION ims.require_reconciliation_evidence();
                DROP FUNCTION ims.check_stock_count_claim();
                DROP FUNCTION ims.check_adjustment_request_change();
                DROP TRIGGER protect_stock_counts ON ims.stock_counts;
                DROP TRIGGER protect_stock_counts_truncate ON ims.stock_counts;
                DROP TRIGGER protect_adjustment_requests_delete ON ims.adjustment_requests;
                DROP TRIGGER protect_adjustment_requests_truncate ON ims.adjustment_requests;
                DROP FUNCTION ims.protect_reconciliation_history();
                """);
            migrationBuilder.DropForeignKey(
                name: "fk_stock_postings_adjustment_request",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropTable(
                name: "adjustment_requests",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "stock_counts",
                schema: "ims");

            migrationBuilder.DropIndex(
                name: "ux_stock_postings_adjustment_request",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_adjustment",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "adjustment_request_id",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings",
                sql: "kind IN ('receipt', 'issue', 'in_stock_waste', 'opening', 'reusable_return')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements",
                sql: "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6 AND ((kind IN ('receipt', 'opening', 'reusable_return') AND quantity_delta > 0) OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0))");
        }
    }
}
