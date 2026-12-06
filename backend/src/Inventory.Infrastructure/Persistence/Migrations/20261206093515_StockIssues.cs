using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StockIssues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_purpose",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reservation_events_kind",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reservation_events_reason",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.AddColumn<string>(
                name: "issue_reference",
                schema: "ims",
                table: "stock_postings",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issue_source",
                schema: "ims",
                table: "stock_movements",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "requirement_id",
                schema: "ims",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "issue_movement_id",
                schema: "ims",
                table: "reservation_events",
                type: "uuid",
                nullable: true);

            // Preserve any pre-migration synthetic non-job issue rows before applying ck_stock_movements_source.
            migrationBuilder.Sql("""
                UPDATE ims.stock_movements
                SET issue_source = 'non_job'
                WHERE kind = 'issue' AND issue_source IS NULL;
                """);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_job_requirements_id_material",
                schema: "ims",
                table: "job_requirements",
                columns: new[] { "id", "material_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_issue_reference",
                schema: "ims",
                table: "stock_postings",
                sql: "issue_reference IS NULL OR (kind = 'issue' AND btrim(issue_reference) <> '')");

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_requirement",
                schema: "ims",
                table: "stock_movements",
                columns: new[] { "requirement_id", "id" },
                filter: "requirement_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_stock_movements_requirement_id_material_id",
                schema: "ims",
                table: "stock_movements",
                columns: new[] { "requirement_id", "material_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_source",
                schema: "ims",
                table: "stock_movements",
                sql: "(kind <> 'issue' AND issue_source IS NULL AND requirement_id IS NULL AND non_job_purpose IS NULL) OR (kind = 'issue' AND issue_source IN ('reserved', 'unreserved_job') AND requirement_id IS NOT NULL AND non_job_purpose IS NULL) OR (kind = 'issue' AND issue_source = 'non_job' AND requirement_id IS NULL AND coalesce(btrim(non_job_purpose), '') <> '')");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_events_issue_movement",
                schema: "ims",
                table: "reservation_events",
                column: "issue_movement_id",
                filter: "issue_movement_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_reservation_events_issue_reservation",
                schema: "ims",
                table: "reservation_events",
                columns: new[] { "issue_movement_id", "reservation_id" },
                unique: true,
                filter: "kind = 'consumed'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reservation_events_issue_movement",
                schema: "ims",
                table: "reservation_events",
                sql: "(kind = 'consumed') = (issue_movement_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reservation_events_kind",
                schema: "ims",
                table: "reservation_events",
                sql: "kind IN ('allocated', 'released', 'consumed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reservation_events_reason",
                schema: "ims",
                table: "reservation_events",
                sql: "(kind = 'released' AND coalesce(btrim(reason), '') <> '') OR (kind IN ('allocated', 'consumed') AND (reason IS NULL OR btrim(reason) <> ''))");

            migrationBuilder.AddForeignKey(
                name: "fk_reservation_events_issue_movement",
                schema: "ims",
                table: "reservation_events",
                column: "issue_movement_id",
                principalSchema: "ims",
                principalTable: "stock_movements",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_stock_movements_requirement_material",
                schema: "ims",
                table: "stock_movements",
                columns: new[] { "requirement_id", "material_id" },
                principalSchema: "ims",
                principalTable: "job_requirements",
                principalColumns: new[] { "id", "material_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE FUNCTION ims.protect_stock_ledger_history() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_ledger_history$
                BEGIN
                    RAISE EXCEPTION 'Physical stock postings and movements are immutable' USING ERRCODE = '23514';
                END;
                $ims_iss_ledger_history$;
                CREATE TRIGGER protect_stock_posting_history BEFORE UPDATE OR DELETE ON ims.stock_postings
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_ledger_history();
                CREATE TRIGGER protect_stock_movement_history BEFORE UPDATE OR DELETE ON ims.stock_movements
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_ledger_history();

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
                            AND (NEW.requirement_id IS NULL OR (NEW.kind = 'issue'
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

                    IF NEW.kind = 'issue' THEN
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

                            SELECT coalesce(sum(-movement.quantity_delta), 0) INTO effective_issued
                            FROM ims.stock_movements AS movement
                            WHERE movement.requirement_id = NEW.requirement_id AND movement.kind = 'issue';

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

                CREATE OR REPLACE FUNCTION ims.check_reservation_event_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_event_claim$
                BEGIN
                    IF NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts AS receipt
                        WHERE receipt.id = NEW.operation_receipt_id
                            AND receipt.actor_id = NEW.actor_id
                            AND receipt.created_at = NEW.recorded_at
                            AND receipt.committed_at IS NULL
                            AND ((NEW.kind = 'allocated' AND (receipt.action IN ('ReserveJobStock', 'ReallocateJobStock')
                                OR (current_user <> 'ims_runtime' AND receipt.action = 'ActivateJob')))
                                OR (NEW.kind = 'released' AND receipt.action IN ('ReleaseJobReservation', 'ReallocateJobStock'))
                                OR (NEW.kind = 'consumed' AND receipt.action = 'PostStockIssue'))
                    ) OR NOT EXISTS (
                        SELECT 1 FROM ims.reservations AS reservation
                        JOIN ims.job_requirements AS requirement ON requirement.id = reservation.requirement_id
                        JOIN ims.materials AS material ON material.id = reservation.material_id
                        JOIN ims.stock_positions AS position ON position.material_id = reservation.material_id
                        WHERE reservation.id = NEW.reservation_id
                            AND scale(NEW.quantity) <= requirement.quantity_precision
                            AND position.opening_established
                            AND EXISTS (SELECT 1 FROM ims.opening_establishments AS opening WHERE opening.material_id = reservation.material_id)
                            AND (NEW.kind <> 'allocated' OR (material.is_active
                                AND NEW.quantity = reservation.allocated_quantity
                                AND NEW.actor_id = reservation.created_by
                                AND NEW.recorded_at = reservation.created_at))
                            AND (NEW.kind <> 'consumed' OR (material.is_active AND EXISTS (
                                SELECT 1 FROM ims.stock_movements AS movement
                                JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
                                WHERE movement.id = NEW.issue_movement_id
                                    AND posting.operation_receipt_id = NEW.operation_receipt_id
                                    AND movement.kind = 'issue'
                                    AND movement.issue_source = 'reserved'
                                    AND movement.requirement_id = reservation.requirement_id
                                    AND movement.material_id = reservation.material_id
                                    AND NEW.quantity <= -movement.quantity_delta
                            )))
                    ) THEN
                        RAISE EXCEPTION 'A reservation event requires its pending operation, Colombo date and initialized compatible source' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_iss_event_claim$;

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
                                    AND (SELECT coalesce(sum(-movement.quantity_delta), 0)
                                        FROM ims.stock_movements AS movement
                                        WHERE movement.requirement_id = current_row.requirement_id
                                            AND movement.kind = 'issue')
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

                CREATE OR REPLACE FUNCTION ims.require_reservation_event_committed() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_event_commit$
                DECLARE
                    receipt_action text;
                    event_material uuid;
                    event_requirement uuid;
                    current_phys_version bigint;
                BEGIN
                    SELECT receipt.action INTO receipt_action
                    FROM control.operation_receipts AS receipt
                    WHERE receipt.id = NEW.operation_receipt_id AND receipt.committed_at IS NOT NULL;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'A reservation event requires its committed operation receipt' USING ERRCODE = '23514';
                    END IF;

                    SELECT reservation.material_id, reservation.requirement_id INTO event_material, event_requirement
                    FROM ims.reservations AS reservation
                    WHERE reservation.id = NEW.reservation_id
                        AND reservation.remaining_quantity = reservation.allocated_quantity - (
                            SELECT coalesce(sum(event.quantity), 0)
                            FROM ims.reservation_events AS event
                            WHERE event.reservation_id = reservation.id AND event.kind IN ('released', 'consumed')
                        );
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Reservation event does not reconcile with reservation remaining quantity' USING ERRCODE = '23514';
                    END IF;

                    SELECT position.physical_version INTO current_phys_version
                    FROM ims.stock_positions AS position
                    WHERE position.material_id = event_material
                        AND position.opening_established
                        AND position.version = NEW.position_version
                        AND position.updated_at = NEW.recorded_at
                        AND position.reserved = (
                            SELECT coalesce(sum(other.remaining_quantity), 0)
                            FROM ims.reservations AS other
                            WHERE other.material_id = event_material AND other.remaining_quantity > 0
                        );
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Reservation event requires its reconciled stock-position projection revision' USING ERRCODE = '23514';
                    END IF;

                    IF NEW.kind = 'consumed' AND NOT EXISTS (
                        SELECT 1
                        FROM ims.stock_movements AS movement
                        JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
                        WHERE movement.id = NEW.issue_movement_id
                            AND posting.operation_receipt_id = NEW.operation_receipt_id
                            AND movement.kind = 'issue'
                            AND movement.issue_source = 'reserved'
                            AND movement.material_id = event_material
                            AND movement.requirement_id = event_requirement
                            AND movement.position_physical_version = current_phys_version
                            AND (SELECT coalesce(sum(event.quantity), 0)
                                 FROM ims.reservation_events AS event
                                 WHERE event.issue_movement_id = movement.id AND event.kind = 'consumed') = -movement.quantity_delta
                    ) THEN
                        RAISE EXCEPTION 'Consumed reservation event must reconcile with its committed reserved issue movement' USING ERRCODE = '23514';
                    END IF;

                    IF receipt_action = 'ReallocateJobStock' AND NOT EXISTS (
                        SELECT 1
                        FROM ims.reservation_events AS event
                        JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                        WHERE event.operation_receipt_id = NEW.operation_receipt_id
                            AND reservation.material_id = event_material
                        HAVING count(DISTINCT reservation.job_id) = 2
                            AND bool_and(event.kind IN ('allocated', 'released'))
                            AND sum(CASE event.kind WHEN 'allocated' THEN event.quantity WHEN 'released' THEN -event.quantity END) = 0
                    ) THEN
                        RAISE EXCEPTION 'Cross-job reallocation must conserve reserved stock across two distinct jobs' USING ERRCODE = '23514';
                    END IF;

                    RETURN NULL;
                END;
                $ims_iss_event_commit$;

                CREATE OR REPLACE FUNCTION ims.require_physical_position_effect() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_position_effect$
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

                    IF NEW.physical_version = OLD.physical_version + 1 THEN
                        IF NOT NEW.opening_established OR NEW.version <> OLD.version + 1 THEN
                            RAISE EXCEPTION 'A physical position update requires established opening and single revision advance' USING ERRCODE = '23514';
                        END IF;

                        IF NEW.reserved = OLD.reserved THEN
                            IF NOT EXISTS (
                                SELECT 1 FROM ims.stock_movements AS movement
                                JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
                                WHERE movement.material_id = NEW.material_id AND movement.position_physical_version = NEW.physical_version
                                HAVING count(DISTINCT posting.id) = 1 AND sum(movement.quantity_delta) = NEW.on_hand - OLD.on_hand
                                    AND bool_and(posting.recorded_at = NEW.updated_at)
                            ) OR EXISTS (
                                SELECT 1 FROM ims.reservation_events AS event
                                JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                                WHERE reservation.material_id = NEW.material_id AND event.position_version = NEW.version
                            ) THEN
                                RAISE EXCEPTION 'A position update requires the matching physical movements' USING ERRCODE = '23514';
                            END IF;
                            RETURN NULL;
                        END IF;

                        IF NEW.reserved < OLD.reserved THEN
                            IF NOT EXISTS (SELECT 1 FROM ims.opening_establishments WHERE material_id = NEW.material_id)
                                OR NEW.reserved <> (
                                    SELECT coalesce(sum(reservation.remaining_quantity), 0)
                                    FROM ims.reservations AS reservation
                                    WHERE reservation.material_id = NEW.material_id AND reservation.remaining_quantity > 0
                                )
                                OR NOT EXISTS (
                                    SELECT 1
                                    FROM (
                                        SELECT posting.operation_receipt_id, posting.kind,
                                            count(DISTINCT posting.id) AS posting_count,
                                            sum(movement.quantity_delta) AS physical_sum,
                                            bool_and(posting.recorded_at = NEW.updated_at) AS times_match
                                        FROM ims.stock_movements AS movement
                                        JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
                                        WHERE movement.material_id = NEW.material_id
                                            AND movement.position_physical_version = NEW.physical_version
                                        GROUP BY posting.operation_receipt_id, posting.kind
                                    ) AS physical
                                    JOIN control.operation_receipts AS receipt ON receipt.id = physical.operation_receipt_id
                                    WHERE receipt.committed_at IS NOT NULL
                                        AND physical.kind = 'issue'
                                        AND physical.posting_count = 1
                                        AND physical.physical_sum = NEW.on_hand - OLD.on_hand
                                        AND physical.times_match
                                        AND (SELECT count(DISTINCT posting.id)
                                             FROM ims.stock_movements AS movement
                                             JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
                                             WHERE movement.material_id = NEW.material_id
                                                 AND movement.position_physical_version = NEW.physical_version) = 1
                                        AND EXISTS (
                                            SELECT 1
                                            FROM ims.reservation_events AS event
                                            JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                                            WHERE reservation.material_id = NEW.material_id
                                                AND event.position_version = NEW.version
                                            HAVING count(*) >= 1
                                                AND count(DISTINCT event.operation_receipt_id) = 1
                                                AND bool_and(event.operation_receipt_id = physical.operation_receipt_id)
                                                AND bool_and(event.kind = 'consumed')
                                                AND bool_and(event.recorded_at = NEW.updated_at)
                                                AND sum(-event.quantity) = NEW.reserved - OLD.reserved
                                        )
                                )
                            THEN
                                RAISE EXCEPTION 'A combined issue update requires matching physical movements and consumed reservation events in one receipt' USING ERRCODE = '23514';
                            END IF;
                            RETURN NULL;
                        END IF;

                        RAISE EXCEPTION 'A physical posting cannot increase reserved stock' USING ERRCODE = '23514';
                    END IF;

                    IF NEW.physical_version = OLD.physical_version AND NEW.on_hand = OLD.on_hand THEN
                        IF NOT NEW.opening_established OR NEW.version <> OLD.version + 1
                            OR NOT EXISTS (SELECT 1 FROM ims.opening_establishments WHERE material_id = NEW.material_id)
                            OR NEW.reserved <> (
                                SELECT coalesce(sum(reservation.remaining_quantity), 0)
                                FROM ims.reservations AS reservation
                                WHERE reservation.material_id = NEW.material_id AND reservation.remaining_quantity > 0
                            )
                            OR NOT EXISTS (
                                SELECT 1
                                FROM ims.reservation_events AS event
                                JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                                JOIN control.operation_receipts AS receipt ON receipt.id = event.operation_receipt_id
                                WHERE reservation.material_id = NEW.material_id
                                    AND event.position_version = NEW.version
                                    AND receipt.committed_at IS NOT NULL
                                HAVING count(DISTINCT event.operation_receipt_id) = 1
                                    AND bool_and(event.kind IN ('allocated', 'released'))
                                    AND sum(CASE event.kind WHEN 'allocated' THEN event.quantity WHEN 'released' THEN -event.quantity END) = NEW.reserved - OLD.reserved
                                    AND bool_and(event.recorded_at = NEW.updated_at)
                            )
                        THEN
                            RAISE EXCEPTION 'A reservation position update requires matching committed reservation events' USING ERRCODE = '23514';
                        END IF;
                        RETURN NULL;
                    END IF;

                    RAISE EXCEPTION 'A position update requires matching physical movements or reservation events' USING ERRCODE = '23514';
                END;
                $ims_iss_position_effect$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $ims_iss_down$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.stock_movements WHERE requirement_id IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM ims.stock_postings WHERE issue_reference IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM ims.reservation_events WHERE kind = 'consumed' OR issue_movement_id IS NOT NULL)
                    THEN
                        RAISE EXCEPTION 'Export and review source-aware issue history before rolling back the stock issue schema';
                    END IF;
                END;
                $ims_iss_down$;

                DROP TRIGGER protect_stock_movement_history ON ims.stock_movements;
                DROP TRIGGER protect_stock_posting_history ON ims.stock_postings;
                DROP FUNCTION ims.protect_stock_ledger_history();

                CREATE OR REPLACE FUNCTION ims.check_stock_movement_source() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_down_mov_src$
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
                $ims_iss_down_mov_src$;

                CREATE OR REPLACE FUNCTION ims.require_movement_projection() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_down_mov_proj$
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
                $ims_iss_down_mov_proj$;

                CREATE OR REPLACE FUNCTION ims.check_reservation_event_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_down_ev_claim$
                BEGIN
                    IF NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts AS receipt
                        WHERE receipt.id = NEW.operation_receipt_id
                            AND receipt.actor_id = NEW.actor_id
                            AND receipt.created_at = NEW.recorded_at
                            AND receipt.committed_at IS NULL
                            AND ((NEW.kind = 'allocated' AND (receipt.action IN ('ReserveJobStock', 'ReallocateJobStock')
                                OR (current_user <> 'ims_runtime' AND receipt.action = 'ActivateJob')))
                                OR (NEW.kind = 'released' AND receipt.action IN ('ReleaseJobReservation', 'ReallocateJobStock')))
                    ) OR NOT EXISTS (
                        SELECT 1 FROM ims.reservations AS reservation
                        JOIN ims.job_requirements AS requirement ON requirement.id = reservation.requirement_id
                        JOIN ims.materials AS material ON material.id = reservation.material_id
                        JOIN ims.stock_positions AS position ON position.material_id = reservation.material_id
                        WHERE reservation.id = NEW.reservation_id
                            AND scale(NEW.quantity) <= requirement.quantity_precision
                            AND position.opening_established
                            AND EXISTS (SELECT 1 FROM ims.opening_establishments AS opening WHERE opening.material_id = reservation.material_id)
                            AND (NEW.kind <> 'allocated' OR (material.is_active
                                AND NEW.quantity = reservation.allocated_quantity
                                AND NEW.actor_id = reservation.created_by
                                AND NEW.recorded_at = reservation.created_at))
                    ) THEN
                        RAISE EXCEPTION 'A reservation event requires its pending operation, Colombo date and initialized compatible source' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_iss_down_ev_claim$;

                CREATE OR REPLACE FUNCTION ims.require_reservation_consistency() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_down_res_cons$
                DECLARE
                    current_row ims.reservations%ROWTYPE;
                    released_total numeric;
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
                    SELECT coalesce(sum(event.quantity), 0) INTO released_total
                    FROM ims.reservation_events AS event
                    WHERE event.reservation_id = current_row.id AND event.kind = 'released';
                    IF current_row.remaining_quantity <> current_row.allocated_quantity - released_total THEN
                        RAISE EXCEPTION 'Reservation remaining quantity must reconcile with its events' USING ERRCODE = '23514';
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
                                    AND (SELECT coalesce(sum(other.remaining_quantity), 0)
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
                $ims_iss_down_res_cons$;

                CREATE OR REPLACE FUNCTION ims.require_reservation_event_committed() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_down_ev_comm$
                DECLARE
                    receipt_action text;
                    event_material uuid;
                BEGIN
                    SELECT receipt.action INTO receipt_action
                    FROM control.operation_receipts AS receipt
                    WHERE receipt.id = NEW.operation_receipt_id AND receipt.committed_at IS NOT NULL;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'A reservation event requires its committed operation receipt' USING ERRCODE = '23514';
                    END IF;
                    SELECT reservation.material_id INTO event_material
                    FROM ims.reservations AS reservation
                    WHERE reservation.id = NEW.reservation_id
                        AND reservation.remaining_quantity = reservation.allocated_quantity - (
                            SELECT coalesce(sum(event.quantity), 0)
                            FROM ims.reservation_events AS event
                            WHERE event.reservation_id = reservation.id AND event.kind = 'released'
                        );
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Reservation event does not reconcile with reservation remaining quantity' USING ERRCODE = '23514';
                    END IF;
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.stock_positions AS position
                        WHERE position.material_id = event_material
                            AND position.opening_established
                            AND position.version = NEW.position_version
                            AND position.updated_at = NEW.recorded_at
                            AND position.reserved = (
                                SELECT coalesce(sum(other.remaining_quantity), 0)
                                FROM ims.reservations AS other
                                WHERE other.material_id = event_material AND other.remaining_quantity > 0
                            )
                    ) THEN
                        RAISE EXCEPTION 'Reservation event requires its reconciled stock-position projection revision' USING ERRCODE = '23514';
                    END IF;
                    IF receipt_action = 'ReallocateJobStock' AND NOT EXISTS (
                        SELECT 1
                        FROM ims.reservation_events AS event
                        JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                        WHERE event.operation_receipt_id = NEW.operation_receipt_id
                            AND reservation.material_id = event_material
                        HAVING count(DISTINCT reservation.job_id) = 2
                            AND sum(CASE event.kind WHEN 'allocated' THEN event.quantity WHEN 'released' THEN -event.quantity END) = 0
                    ) THEN
                        RAISE EXCEPTION 'Cross-job reallocation must conserve reserved stock across two distinct jobs' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_iss_down_ev_comm$;

                CREATE OR REPLACE FUNCTION ims.require_physical_position_effect() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_iss_down_pos_eff$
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
                    IF NEW.physical_version = OLD.physical_version + 1 THEN
                        IF NOT NEW.opening_established OR NEW.reserved <> OLD.reserved
                            OR NEW.version <> OLD.version + 1 OR NOT EXISTS (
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
                    END IF;
                    IF NEW.physical_version = OLD.physical_version AND NEW.on_hand = OLD.on_hand THEN
                        IF NOT NEW.opening_established OR NEW.version <> OLD.version + 1
                            OR NOT EXISTS (SELECT 1 FROM ims.opening_establishments WHERE material_id = NEW.material_id)
                            OR NEW.reserved <> (
                                SELECT coalesce(sum(reservation.remaining_quantity), 0)
                                FROM ims.reservations AS reservation
                                WHERE reservation.material_id = NEW.material_id AND reservation.remaining_quantity > 0
                            )
                            OR NOT EXISTS (
                                SELECT 1
                                FROM ims.reservation_events AS event
                                JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                                JOIN control.operation_receipts AS receipt ON receipt.id = event.operation_receipt_id
                                WHERE reservation.material_id = NEW.material_id
                                    AND event.position_version = NEW.version
                                    AND receipt.committed_at IS NOT NULL
                                HAVING count(DISTINCT event.operation_receipt_id) = 1
                                    AND sum(CASE event.kind WHEN 'allocated' THEN event.quantity WHEN 'released' THEN -event.quantity END) = NEW.reserved - OLD.reserved
                                    AND bool_and(event.recorded_at = NEW.updated_at)
                            )
                        THEN
                            RAISE EXCEPTION 'A reservation position update requires matching committed reservation events' USING ERRCODE = '23514';
                        END IF;
                        RETURN NULL;
                    END IF;
                    RAISE EXCEPTION 'A position update requires matching physical movements or reservation events' USING ERRCODE = '23514';
                END;
                $ims_iss_down_pos_eff$;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_reservation_events_issue_movement",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.DropForeignKey(
                name: "fk_stock_movements_requirement_material",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_issue_reference",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropIndex(
                name: "ix_stock_movements_requirement",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "IX_stock_movements_requirement_id_material_id",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_source",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "ix_reservation_events_issue_movement",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.DropIndex(
                name: "ux_reservation_events_issue_reservation",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reservation_events_issue_movement",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reservation_events_kind",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reservation_events_reason",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_job_requirements_id_material",
                schema: "ims",
                table: "job_requirements");

            migrationBuilder.DropColumn(
                name: "issue_reference",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "issue_source",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "requirement_id",
                schema: "ims",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "issue_movement_id",
                schema: "ims",
                table: "reservation_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_purpose",
                schema: "ims",
                table: "stock_movements",
                sql: "(kind = 'issue' AND coalesce(btrim(non_job_purpose), '') <> '') OR (kind <> 'issue' AND non_job_purpose IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reservation_events_kind",
                schema: "ims",
                table: "reservation_events",
                sql: "kind IN ('allocated', 'released')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reservation_events_reason",
                schema: "ims",
                table: "reservation_events",
                sql: "(kind = 'released' AND coalesce(btrim(reason), '') <> '') OR (kind = 'allocated' AND (reason IS NULL OR btrim(reason) <> ''))");
        }
    }
}
