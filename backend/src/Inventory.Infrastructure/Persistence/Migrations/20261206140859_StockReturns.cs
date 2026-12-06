using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StockReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_reason",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_source",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.CreateTable(
                name: "issue_dispositions",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    issue_movement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_no = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    quantity_delta = table.Column<decimal>(type: "numeric", nullable: false),
                    return_movement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issue_dispositions", x => x.id);
                    table.CheckConstraint("ck_issue_dispositions_effective_date", "effective_date BETWEEN DATE '0001-01-01' AND DATE '9999-12-31'");
                    table.CheckConstraint("ck_issue_dispositions_kind", "kind = 'reusable_return'");
                    table.CheckConstraint("ck_issue_dispositions_quantity", "quantity_delta > 0 AND quantity_delta <= 999999999999.999999 AND scale(quantity_delta) <= 6");
                    table.CheckConstraint("ck_issue_dispositions_reason", "reason !~ '^[[:space:][:punct:]]*$'");
                    table.CheckConstraint("ck_issue_dispositions_references", "event_no > 0 AND issue_movement_id <> return_movement_id");
                    table.ForeignKey(
                        name: "fk_issue_dispositions_actor",
                        column: x => x.actor_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_issue_dispositions_issue",
                        column: x => x.issue_movement_id,
                        principalSchema: "ims",
                        principalTable: "stock_movements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_issue_dispositions_receipt",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_issue_dispositions_return",
                        column: x => x.return_movement_id,
                        principalSchema: "ims",
                        principalTable: "stock_movements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings",
                sql: "kind IN ('receipt', 'issue', 'in_stock_waste', 'opening', 'reusable_return')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_reason",
                schema: "ims",
                table: "stock_postings",
                sql: "(kind = 'reusable_return' AND reason IS NULL) OR kind = 'issue' OR (kind = 'receipt' AND supplier_id IS NOT NULL) OR (kind <> 'reusable_return' AND coalesce(btrim(reason), '') <> '')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements",
                sql: "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6 AND ((kind IN ('receipt', 'opening', 'reusable_return') AND quantity_delta > 0) OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_source",
                schema: "ims",
                table: "stock_movements",
                sql: "(kind <> 'issue' AND issue_source IS NULL AND (requirement_id IS NULL OR kind = 'reusable_return') AND non_job_purpose IS NULL) OR (kind = 'issue' AND issue_source IN ('reserved', 'unreserved_job') AND requirement_id IS NOT NULL AND non_job_purpose IS NULL) OR (kind = 'issue' AND issue_source = 'non_job' AND requirement_id IS NULL AND coalesce(btrim(non_job_purpose), '') <> '')");

            migrationBuilder.CreateIndex(
                name: "IX_issue_dispositions_actor_id",
                schema: "ims",
                table: "issue_dispositions",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "ix_issue_dispositions_history",
                schema: "ims",
                table: "issue_dispositions",
                columns: new[] { "issue_movement_id", "recorded_at", "event_no", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_issue_dispositions_event",
                schema: "ims",
                table: "issue_dispositions",
                columns: new[] { "operation_receipt_id", "event_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_issue_dispositions_return",
                schema: "ims",
                table: "issue_dispositions",
                column: "return_movement_id",
                unique: true);

            migrationBuilder.Sql("""
                CREATE FUNCTION ims.effective_net_issued(requirement uuid) RETURNS numeric
                LANGUAGE sql STABLE SET search_path = pg_catalog AS $ims_effective_net_issued$
                    SELECT coalesce(sum(-movement.quantity_delta), 0)
                    FROM ims.stock_movements AS movement
                    WHERE movement.requirement_id = requirement
                        AND movement.kind IN ('issue', 'reusable_return');
                $ims_effective_net_issued$;
                REVOKE ALL ON FUNCTION ims.effective_net_issued(uuid) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION ims.effective_net_issued(uuid) TO ims_runtime;

                CREATE FUNCTION ims.protect_issue_dispositions() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_disposition_history$
                BEGIN
                    RAISE EXCEPTION 'Issue disposition history is immutable' USING ERRCODE = '23514';
                END;
                $ims_disposition_history$;
                CREATE TRIGGER protect_issue_disposition_history
                    BEFORE UPDATE OR DELETE ON ims.issue_dispositions
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_issue_dispositions();
                CREATE TRIGGER protect_issue_disposition_truncate
                    BEFORE TRUNCATE ON ims.issue_dispositions
                    FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_issue_dispositions();

                CREATE FUNCTION ims.check_issue_disposition_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_disposition_claim$
                BEGIN
                    IF NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date
                        OR NOT EXISTS (
                            SELECT 1 FROM control.operation_receipts AS receipt
                            WHERE receipt.id = NEW.operation_receipt_id AND receipt.action = 'PostStockReturn'
                                AND receipt.actor_id = NEW.actor_id AND receipt.created_at = NEW.recorded_at
                                AND receipt.committed_at IS NULL
                        )
                        OR NOT EXISTS (
                            SELECT 1 FROM ims.stock_movements AS original
                            JOIN ims.stock_postings AS posting ON posting.id = original.posting_id
                            JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
                            WHERE original.id = NEW.issue_movement_id AND original.kind = 'issue'
                                AND original.issue_source IN ('reserved', 'unreserved_job', 'non_job')
                                AND receipt.committed_at IS NOT NULL
                        )
                    THEN
                        RAISE EXCEPTION 'A disposition requires a committed original issue and the pending return operation'
                            USING ERRCODE = '23514', CONSTRAINT = 'issue_disposition_claim';
                    END IF;
                    RETURN NEW;
                END;
                $ims_disposition_claim$;
                CREATE TRIGGER check_issue_disposition_claim BEFORE INSERT ON ims.issue_dispositions
                    FOR EACH ROW EXECUTE FUNCTION ims.check_issue_disposition_claim();

                -- The audit table grants runtime INSERT only. The definer trigger checks narrowly scoped evidence.
                CREATE FUNCTION ims.require_issue_disposition() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $ims_disposition_commit$
                DECLARE
                    source_material uuid;
                    issued_quantity numeric;
                    returned_quantity numeric;
                BEGIN
                    SELECT original.material_id, -original.quantity_delta INTO source_material, issued_quantity
                    FROM ims.stock_movements AS original
                    JOIN ims.stock_movements AS returned ON returned.id = NEW.return_movement_id
                    JOIN ims.stock_postings AS posting ON posting.id = returned.posting_id
                    JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
                    WHERE original.id = NEW.issue_movement_id AND original.kind = 'issue'
                        AND returned.kind = 'reusable_return' AND posting.kind = 'reusable_return'
                        AND returned.material_id = original.material_id AND returned.base_unit_id = original.base_unit_id
                        AND returned.requirement_id IS NOT DISTINCT FROM original.requirement_id
                        AND returned.quantity_delta = NEW.quantity_delta AND returned.line_no = NEW.event_no
                        AND posting.actor_id = NEW.actor_id AND posting.operation_receipt_id = NEW.operation_receipt_id
                        AND posting.recorded_at = NEW.recorded_at AND posting.effective_date = NEW.effective_date
                        AND receipt.committed_at IS NOT NULL AND receipt.action = 'PostStockReturn'
                        AND EXISTS (
                            SELECT 1 FROM control.audit_events AS audit
                            WHERE audit.operation_receipt_id = receipt.id AND audit.scope = 'business'
                                AND audit.action = receipt.action AND audit.target_type = 'stock_posting'
                                AND audit.target_id = posting.id::text AND audit.actor_id = NEW.actor_id
                                AND audit.recorded_at = NEW.recorded_at
                        );

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'A disposition requires the matching return movement, original issue and committed audit'
                            USING ERRCODE = '23514', CONSTRAINT = 'issue_disposition_pair';
                    END IF;

                    -- The shared writer already holds this position. Use that serialization boundary for direct writes too.
                    PERFORM 1 FROM ims.stock_positions WHERE material_id = source_material FOR NO KEY UPDATE;
                    SELECT coalesce(sum(disposition.quantity_delta), 0) INTO returned_quantity
                    FROM ims.issue_dispositions AS disposition
                    WHERE disposition.issue_movement_id = NEW.issue_movement_id AND disposition.kind = 'reusable_return';

                    IF returned_quantity > issued_quantity THEN
                        RAISE EXCEPTION 'The original issue disposition capacity was exceeded'
                            USING ERRCODE = '23514', CONSTRAINT = 'issue_disposition_capacity';
                    END IF;
                    RETURN NULL;
                END;
                $ims_disposition_commit$;
                REVOKE ALL ON FUNCTION ims.require_issue_disposition() FROM PUBLIC;
                CREATE CONSTRAINT TRIGGER require_issue_disposition AFTER INSERT ON ims.issue_dispositions
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_issue_disposition();

                GRANT SELECT, INSERT ON TABLE ims.issue_dispositions TO ims_runtime;
                """);

            ReconcileLedger(migrationBuilder, returnsEnabled: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $ims_no_return_downgrade$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.issue_dispositions)
                        OR EXISTS (SELECT 1 FROM ims.stock_postings WHERE kind = 'reusable_return')
                    THEN
                        RAISE EXCEPTION 'IMS-022 downgrade would remove committed reusable return history' USING ERRCODE = '23514';
                    END IF;
                END;
                $ims_no_return_downgrade$;
                """);

            ReconcileLedger(migrationBuilder, returnsEnabled: false);
            migrationBuilder.Sql("""
                DROP TRIGGER require_issue_disposition ON ims.issue_dispositions;
                DROP TRIGGER check_issue_disposition_claim ON ims.issue_dispositions;
                DROP TRIGGER protect_issue_disposition_history ON ims.issue_dispositions;
                DROP TRIGGER protect_issue_disposition_truncate ON ims.issue_dispositions;
                DROP FUNCTION ims.require_issue_disposition();
                DROP FUNCTION ims.check_issue_disposition_claim();
                DROP FUNCTION ims.protect_issue_dispositions();
                DROP FUNCTION ims.effective_net_issued(uuid);
                """);

            migrationBuilder.DropTable(
                name: "issue_dispositions",
                schema: "ims");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_reason",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_source",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_kind",
                schema: "ims",
                table: "stock_postings",
                sql: "kind IN ('receipt', 'issue', 'in_stock_waste', 'opening')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_reason",
                schema: "ims",
                table: "stock_postings",
                sql: "kind = 'issue' OR (kind = 'receipt' AND supplier_id IS NOT NULL) OR coalesce(btrim(reason), '') <> ''");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_quantity",
                schema: "ims",
                table: "stock_movements",
                sql: "quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6 AND ((kind IN ('receipt', 'opening') AND quantity_delta > 0) OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_source",
                schema: "ims",
                table: "stock_movements",
                sql: "(kind <> 'issue' AND issue_source IS NULL AND requirement_id IS NULL AND non_job_purpose IS NULL) OR (kind = 'issue' AND issue_source IN ('reserved', 'unreserved_job') AND requirement_id IS NOT NULL AND non_job_purpose IS NULL) OR (kind = 'issue' AND issue_source = 'non_job' AND requirement_id IS NULL AND coalesce(btrim(non_job_purpose), '') <> '')");
        }

        private static void ReconcileLedger(MigrationBuilder migrationBuilder, bool returnsEnabled)
        {
            const string returnPostingAction = "\n            AND ((NEW.kind = 'reusable_return') = (action = 'PostStockReturn'))";
            const string returnCatalogue = """
                            AND (NEW.kind <> 'reusable_return' OR (
                                receipt.action = 'PostStockReturn'
                                AND material.base_unit_id = NEW.base_unit_id
                                AND EXISTS (SELECT 1 FROM ims.opening_establishments AS opening
                                            WHERE opening.material_id = NEW.material_id)
                                AND EXISTS (SELECT 1 FROM ims.material_categories AS category
                                            WHERE category.id = material.category_id AND category.is_active)
                                AND EXISTS (SELECT 1 FROM ims.units_of_measure AS unit
                                            WHERE unit.id = NEW.base_unit_id AND unit.is_active
                                                AND material.allowed_decimal_places <= unit.max_decimal_places)
                            ))
                """;
            const string dispositionProjection = """
                    IF NEW.kind = 'reusable_return' AND (
                        NOT EXISTS (SELECT 1 FROM ims.issue_dispositions WHERE return_movement_id = NEW.id)
                        OR EXISTS (
                            SELECT 1 FROM ims.stock_movements AS previous
                            WHERE previous.material_id = NEW.material_id
                                AND previous.position_physical_version = NEW.position_physical_version
                                AND previous.posting_id <> NEW.posting_id
                        )
                    ) THEN
                        RAISE EXCEPTION 'A reusable return movement requires one disposition and a new physical revision'
                            USING ERRCODE = '23514', CONSTRAINT = 'reusable_return_projection';
                    END IF;

                """;

            var postingAction = returnsEnabled ? returnPostingAction : string.Empty;
            var activeReturnCatalogue = returnsEnabled ? returnCatalogue + "\n" : string.Empty;
            var allowHistoricalRequirement = returnsEnabled ? " OR NEW.kind = 'reusable_return'" : string.Empty;
            var returnProjection = returnsEnabled ? dispositionProjection + "\n" : string.Empty;
            var movementNetIssued = returnsEnabled
                ? "effective_issued := ims.effective_net_issued(NEW.requirement_id);"
                : """
                    SELECT coalesce(sum(-movement.quantity_delta), 0) INTO effective_issued
                    FROM ims.stock_movements AS movement
                    WHERE movement.requirement_id = NEW.requirement_id AND movement.kind = 'issue';
                    """;
            var reservationNetIssued = returnsEnabled
                ? "ims.effective_net_issued(current_row.requirement_id)"
                : """
                    (SELECT coalesce(sum(-movement.quantity_delta), 0)
                     FROM ims.stock_movements AS movement
                     WHERE movement.requirement_id = current_row.requirement_id AND movement.kind = 'issue')
                    """;

            migrationBuilder.Sql($$"""
                CREATE OR REPLACE FUNCTION ims.check_stock_posting_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_posting_claim$
                BEGIN
                    IF NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts WHERE id = NEW.operation_receipt_id
                            AND actor_id = NEW.actor_id AND committed_at IS NULL AND created_at = NEW.recorded_at
                            AND (NEW.kind <> 'opening' OR action = 'ApproveOpeningBatch'){{postingAction}}
                    ) THEN
                        RAISE EXCEPTION 'A posting requires its pending operation and Colombo date' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_posting_claim$;

                CREATE OR REPLACE FUNCTION ims.check_stock_movement_source() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_movement_source$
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
                            AND (NEW.kind <> 'issue'
                                OR (receipt.action <> 'PostStockIssue' AND NEW.requirement_id IS NULL)
                                OR EXISTS (SELECT 1 FROM ims.opening_establishments AS opening WHERE opening.material_id = NEW.material_id))
                {{activeReturnCatalogue}}            AND (NEW.requirement_id IS NULL{{allowHistoricalRequirement}} OR (NEW.kind = 'issue'
                                AND NEW.issue_source IN ('reserved', 'unreserved_job')
                                AND EXISTS (
                                    SELECT 1 FROM ims.job_requirements AS requirement
                                    JOIN ims.jobs AS job ON job.id = requirement.job_id
                                    JOIN ims.job_requirement_revision_lines AS approved_line
                                        ON approved_line.job_id = job.id
                                        AND approved_line.revision = job.current_approved_revision
                                        AND approved_line.requirement_id = requirement.id
                                    WHERE requirement.id = NEW.requirement_id
                                        AND requirement.material_id = NEW.material_id
                                        AND requirement.base_unit_id = NEW.base_unit_id
                                        AND scale(NEW.quantity_delta) <= requirement.quantity_precision
                                        AND job.status = 'active'
                                        AND job.original_approved_revision IS NOT NULL
                                        AND job.current_approved_revision IS NOT NULL
                                )))
                    ) THEN
                        RAISE EXCEPTION 'A movement requires a pending posting and a compatible initialized stock source' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_iss_movement_source$;

                CREATE OR REPLACE FUNCTION ims.require_movement_projection() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_movement_projection$
                DECLARE
                    posting_receipt uuid;
                    approved_required numeric;
                    effective_issued numeric;
                    outstanding_reserved numeric;
                BEGIN
                    SELECT posting.operation_receipt_id INTO posting_receipt
                    FROM ims.stock_positions AS position
                    JOIN ims.stock_postings AS posting ON posting.id = NEW.posting_id
                    WHERE position.material_id = NEW.material_id
                        AND position.physical_version = NEW.position_physical_version
                        AND position.updated_at = posting.recorded_at;

                    IF NOT FOUND OR (NEW.kind = 'opening' AND NOT EXISTS (
                        SELECT 1 FROM ims.opening_establishments WHERE opening_movement_id = NEW.id
                    )) THEN
                        RAISE EXCEPTION 'A movement requires its stock-position revision and opening evidence where applicable' USING ERRCODE = '23514';
                    END IF;

                {{returnProjection}}    IF NEW.kind = 'issue' THEN
                        IF NEW.issue_source = 'reserved' THEN
                            IF NOT EXISTS (
                                SELECT 1
                                FROM ims.reservation_events AS event
                                JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                                WHERE event.issue_movement_id = NEW.id
                                    AND event.kind = 'consumed'
                                HAVING count(*) >= 1
                                    AND bool_and(event.operation_receipt_id = posting_receipt)
                                    AND bool_and(reservation.requirement_id = NEW.requirement_id)
                                    AND bool_and(reservation.material_id = NEW.material_id)
                                    AND sum(event.quantity) = -NEW.quantity_delta
                            ) THEN
                                RAISE EXCEPTION 'A reserved issue movement requires matching consumed reservation events summing to issued quantity' USING ERRCODE = '23514';
                            END IF;
                        ELSIF EXISTS (SELECT 1 FROM ims.reservation_events WHERE issue_movement_id = NEW.id) THEN
                            RAISE EXCEPTION 'An unreserved or non-job issue movement cannot carry reservation consumption events' USING ERRCODE = '23514';
                        END IF;

                        IF NEW.requirement_id IS NOT NULL THEN
                            SELECT line.required_quantity INTO approved_required
                            FROM ims.job_requirements AS requirement
                            JOIN ims.jobs AS job ON job.id = requirement.job_id
                            JOIN ims.job_requirement_revision_lines AS line
                                ON line.job_id = job.id
                                AND line.revision = job.current_approved_revision
                                AND line.requirement_id = requirement.id
                            WHERE requirement.id = NEW.requirement_id
                                AND job.status = 'active'
                                AND job.original_approved_revision IS NOT NULL
                                AND job.current_approved_revision IS NOT NULL;

                            IF NOT FOUND THEN
                                RAISE EXCEPTION 'A job-linked issue requires an active job and approved requirement line' USING ERRCODE = '23514';
                            END IF;

                            {{movementNetIssued}}

                            SELECT coalesce(sum(reservation.remaining_quantity), 0) INTO outstanding_reserved
                            FROM ims.reservations AS reservation
                            WHERE reservation.requirement_id = NEW.requirement_id AND reservation.remaining_quantity > 0;

                            IF effective_issued + outstanding_reserved > approved_required THEN
                                RAISE EXCEPTION 'Effective net issued plus outstanding reservations cannot exceed approved requirement quantity' USING ERRCODE = '23514';
                            END IF;
                        END IF;
                    END IF;

                    RETURN NULL;
                END;
                $ims_iss_movement_projection$;

                CREATE OR REPLACE FUNCTION ims.require_reservation_consistency() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_res_consistency$
                DECLARE
                    current_row ims.reservations%ROWTYPE;
                    settled_total numeric;
                BEGIN
                    SELECT * INTO current_row FROM ims.reservations WHERE id = NEW.id;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Reservation row missing at commit' USING ERRCODE = '23514';
                    END IF;

                    IF (SELECT count(*) FROM ims.reservation_events AS event
                        WHERE event.reservation_id = current_row.id AND event.kind = 'allocated'
                            AND event.quantity = current_row.allocated_quantity
                            AND event.actor_id = current_row.created_by
                            AND event.recorded_at = current_row.created_at) <> 1
                    THEN
                        RAISE EXCEPTION 'A reservation requires its matching original allocation event' USING ERRCODE = '23514';
                    END IF;

                    SELECT coalesce(sum(event.quantity), 0) INTO settled_total
                    FROM ims.reservation_events AS event
                    WHERE event.reservation_id = current_row.id AND event.kind IN ('released', 'consumed');

                    IF current_row.remaining_quantity <> current_row.allocated_quantity - settled_total THEN
                        RAISE EXCEPTION 'Reservation remaining quantity must reconcile with its released and consumed events' USING ERRCODE = '23514';
                    END IF;

                    IF NOT EXISTS (
                        SELECT 1 FROM ims.jobs AS job
                        WHERE job.id = current_row.job_id
                            AND job.status = 'active'
                            AND job.original_approved_revision IS NOT NULL
                            AND job.current_approved_revision IS NOT NULL
                            AND (TG_OP <> 'INSERT' OR EXISTS (
                                SELECT 1 FROM ims.job_requirement_revision_lines AS line
                                WHERE line.job_id = job.id
                                    AND line.revision = job.current_approved_revision
                                    AND line.requirement_id = current_row.requirement_id
                                    AND {{reservationNetIssued}}
                                      + (SELECT coalesce(sum(other.remaining_quantity), 0)
                                        FROM ims.reservations AS other
                                        WHERE other.requirement_id = current_row.requirement_id
                                            AND other.remaining_quantity > 0) <= line.required_quantity
                            ))
                    ) THEN
                        RAISE EXCEPTION 'Reservation must belong to an active job within approved requirement capacity' USING ERRCODE = '23514';
                    END IF;

                    IF NOT EXISTS (
                        SELECT 1 FROM ims.stock_positions AS position
                        WHERE position.material_id = current_row.material_id
                            AND position.opening_established
                            AND position.reserved = (
                                SELECT coalesce(sum(other.remaining_quantity), 0)
                                FROM ims.reservations AS other
                                WHERE other.material_id = current_row.material_id AND other.remaining_quantity > 0
                            )
                    ) THEN
                        RAISE EXCEPTION 'Stock position reserved quantity must match outstanding reservations' USING ERRCODE = '23514';
                    END IF;

                    RETURN NULL;
                END;
                $ims_iss_res_consistency$;
                """);
        }
    }
}
