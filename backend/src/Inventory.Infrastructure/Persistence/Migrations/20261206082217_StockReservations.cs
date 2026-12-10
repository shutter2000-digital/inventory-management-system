using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StockReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "ak_job_requirements_identity_scope",
                schema: "ims",
                table: "job_requirements",
                columns: new[] { "id", "job_id", "material_id" });

            migrationBuilder.CreateTable(
                name: "reservations",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    requirement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    allocated_quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    remaining_quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservations", x => x.id);
                    table.CheckConstraint("ck_reservations_quantities", "allocated_quantity > 0 AND allocated_quantity <= 999999999999.999999 AND scale(allocated_quantity) <= 6\nAND remaining_quantity >= 0 AND remaining_quantity <= allocated_quantity AND scale(remaining_quantity) <= 6");
                    table.CheckConstraint("ck_reservations_version", "version >= 0");
                    table.ForeignKey(
                        name: "fk_reservations_created_by",
                        column: x => x.created_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservations_requirement_scope",
                        columns: x => new { x.requirement_id, x.job_id, x.material_id },
                        principalSchema: "ims",
                        principalTable: "job_requirements",
                        principalColumns: new[] { "id", "job_id", "material_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reservation_events",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_no = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    position_version = table.Column<long>(type: "bigint", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservation_events", x => x.id);
                    table.CheckConstraint("ck_reservation_events_effective_date", "effective_date BETWEEN DATE '0001-01-01' AND DATE '9999-12-31'");
                    table.CheckConstraint("ck_reservation_events_kind", "kind IN ('allocated', 'released')");
                    table.CheckConstraint("ck_reservation_events_number", "event_no > 0 AND position_version > 0");
                    table.CheckConstraint("ck_reservation_events_quantity", "quantity > 0 AND quantity <= 999999999999.999999 AND scale(quantity) <= 6");
                    table.CheckConstraint("ck_reservation_events_reason", "(kind = 'released' AND coalesce(btrim(reason), '') <> '') OR (kind = 'allocated' AND (reason IS NULL OR btrim(reason) <> ''))");
                    table.ForeignKey(
                        name: "fk_reservation_events_actor",
                        column: x => x.actor_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservation_events_receipt",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservation_events_reservation",
                        column: x => x.reservation_id,
                        principalSchema: "ims",
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_events_actor",
                schema: "ims",
                table: "reservation_events",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_events_effective_date",
                schema: "ims",
                table: "reservation_events",
                columns: new[] { "effective_date", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_events_position",
                schema: "ims",
                table: "reservation_events",
                columns: new[] { "position_version", "reservation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_events_reservation",
                schema: "ims",
                table: "reservation_events",
                columns: new[] { "reservation_id", "recorded_at", "event_no", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_reservation_events_allocated",
                schema: "ims",
                table: "reservation_events",
                column: "reservation_id",
                unique: true,
                filter: "kind = 'allocated'");

            migrationBuilder.CreateIndex(
                name: "ux_reservation_events_receipt_no",
                schema: "ims",
                table: "reservation_events",
                columns: new[] { "operation_receipt_id", "event_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reservations_created_by",
                schema: "ims",
                table: "reservations",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_job_created",
                schema: "ims",
                table: "reservations",
                columns: new[] { "job_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_job_outstanding",
                schema: "ims",
                table: "reservations",
                columns: new[] { "job_id", "id" },
                filter: "remaining_quantity > 0");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_material_outstanding",
                schema: "ims",
                table: "reservations",
                columns: new[] { "material_id", "id" },
                filter: "remaining_quantity > 0");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_requirement",
                schema: "ims",
                table: "reservations",
                columns: new[] { "requirement_id", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_reservations_requirement_id_job_id_material_id",
                schema: "ims",
                table: "reservations",
                columns: new[] { "requirement_id", "job_id", "material_id" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_requirement_outstanding",
                schema: "ims",
                table: "reservations",
                columns: new[] { "requirement_id", "id" },
                filter: "remaining_quantity > 0");

            migrationBuilder.Sql("""
                CREATE FUNCTION ims.protect_reservation_identity() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_res_identity$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Reservations are retained as history and cannot be deleted' USING ERRCODE = '23514';
                    END IF;

                    IF TG_OP = 'INSERT' THEN
                        IF NEW.version <> 0 OR NEW.remaining_quantity <> NEW.allocated_quantity OR NOT EXISTS (
                            SELECT 1 FROM ims.job_requirements AS requirement
                            WHERE requirement.id = NEW.requirement_id AND requirement.job_id = NEW.job_id
                                AND requirement.material_id = NEW.material_id
                                AND scale(NEW.allocated_quantity) <= requirement.quantity_precision
                                AND scale(NEW.remaining_quantity) <= requirement.quantity_precision
                        ) THEN
                            RAISE EXCEPTION 'A new reservation starts at version 0 with exact remaining equal to allocated' USING ERRCODE = '23514';
                        END IF;
                        RETURN NEW;
                    END IF;

                    IF ROW(NEW.id, NEW.requirement_id, NEW.job_id, NEW.material_id, NEW.allocated_quantity, NEW.created_by, NEW.created_at)
                        IS DISTINCT FROM ROW(OLD.id, OLD.requirement_id, OLD.job_id, OLD.material_id, OLD.allocated_quantity, OLD.created_by, OLD.created_at)
                        OR NEW.version <> OLD.version + 1
                        OR NEW.remaining_quantity >= OLD.remaining_quantity
                        OR NEW.remaining_quantity < 0
                        OR NOT EXISTS (
                            SELECT 1 FROM ims.job_requirements AS requirement
                            WHERE requirement.id = NEW.requirement_id
                                AND scale(NEW.remaining_quantity) <= requirement.quantity_precision
                        )
                    THEN
                        RAISE EXCEPTION 'Reservation identity, allocated quantity and monotonic release rules are protected' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_res_identity$;
                CREATE TRIGGER protect_reservation_identity BEFORE INSERT OR UPDATE OR DELETE ON ims.reservations
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_reservation_identity();

                CREATE FUNCTION ims.protect_reservation_event_history() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_res_event_history$
                BEGIN
                    RAISE EXCEPTION 'Reservation events are immutable' USING ERRCODE = '23514';
                END;
                $ims_res_event_history$;
                CREATE TRIGGER protect_reservation_event_history BEFORE UPDATE OR DELETE ON ims.reservation_events
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_reservation_event_history();

                CREATE FUNCTION ims.check_reservation_event_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_res_event_claim$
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
                $ims_res_event_claim$;
                CREATE TRIGGER check_reservation_event_claim BEFORE INSERT ON ims.reservation_events
                    FOR EACH ROW EXECUTE FUNCTION ims.check_reservation_event_claim();

                CREATE FUNCTION ims.require_reservation_consistency() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_res_consistency$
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
                $ims_res_consistency$;
                CREATE CONSTRAINT TRIGGER require_reservation_consistency AFTER INSERT OR UPDATE ON ims.reservations
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_reservation_consistency();

                CREATE FUNCTION ims.require_reservation_event_committed() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_res_event_commit$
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
                $ims_res_event_commit$;
                CREATE CONSTRAINT TRIGGER require_reservation_event_committed AFTER INSERT ON ims.reservation_events
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_reservation_event_committed();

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
                $ims_position_effect$;

                DROP TRIGGER require_physical_position_effect ON ims.stock_positions;
                CREATE CONSTRAINT TRIGGER require_physical_position_effect
                    AFTER UPDATE OF on_hand, reserved, physical_version, version, updated_at, opening_established ON ims.stock_positions
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.on_hand IS DISTINCT FROM NEW.on_hand OR OLD.reserved IS DISTINCT FROM NEW.reserved
                        OR OLD.physical_version IS DISTINCT FROM NEW.physical_version OR OLD.version IS DISTINCT FROM NEW.version
                        OR OLD.updated_at IS DISTINCT FROM NEW.updated_at OR OLD.opening_established IS DISTINCT FROM NEW.opening_established)
                    EXECUTE FUNCTION ims.require_physical_position_effect();

                CREATE FUNCTION ims.require_valid_job_activation() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job_activation$
                DECLARE
                    revision_row ims.job_requirement_revisions%ROWTYPE;
                    receipt_action text;
                BEGIN
                    SELECT revision.* INTO revision_row
                    FROM ims.job_requirement_revisions AS revision
                    WHERE revision.job_id = NEW.id AND revision.revision = NEW.current_requirement_revision;

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Activated job requires its approved requirement snapshot' USING ERRCODE = '23514';
                    END IF;

                    SELECT receipt.action INTO receipt_action
                    FROM control.operation_receipts AS receipt
                    WHERE receipt.id = revision_row.operation_receipt_id AND receipt.committed_at IS NOT NULL;

                    IF receipt_action = 'ActivateJob' THEN
                        IF NEW.current_requirement_revision <> OLD.current_requirement_revision + 1
                            OR NEW.original_approved_revision IS DISTINCT FROM NEW.current_requirement_revision
                            OR NEW.current_approved_revision IS DISTINCT FROM NEW.current_requirement_revision
                            OR revision_row.approved_by IS DISTINCT FROM NEW.updated_by
                            OR revision_row.approved_at IS DISTINCT FROM NEW.updated_at
                            OR revision_row.line_count <= 0
                            OR (SELECT count(*) FROM ims.job_requirement_revision_lines
                                WHERE job_id = NEW.id AND revision = OLD.current_requirement_revision) <> revision_row.line_count
                            OR EXISTS (
                                SELECT 1 FROM ims.job_requirement_revision_lines AS approved_line
                                WHERE approved_line.job_id = NEW.id AND approved_line.revision = NEW.current_requirement_revision
                                    AND NOT EXISTS (
                                        SELECT 1 FROM ims.job_requirement_revision_lines AS draft_line
                                        WHERE draft_line.job_id = NEW.id
                                            AND draft_line.revision = OLD.current_requirement_revision
                                            AND draft_line.requirement_id = approved_line.requirement_id
                                            AND draft_line.required_quantity = approved_line.required_quantity
                                            AND draft_line.requirement_version = approved_line.requirement_version
                                    )
                            )
                            OR EXISTS (
                                SELECT 1 FROM ims.job_requirement_revision_lines AS approved_line
                                JOIN ims.job_requirements AS requirement ON requirement.id = approved_line.requirement_id
                                JOIN ims.materials AS material ON material.id = requirement.material_id
                                JOIN ims.stock_positions AS position ON position.material_id = requirement.material_id
                                WHERE approved_line.job_id = NEW.id AND approved_line.revision = NEW.current_requirement_revision
                                    AND (NOT material.is_active OR NOT position.opening_established
                                        OR NOT EXISTS (SELECT 1 FROM ims.opening_establishments AS opening WHERE opening.material_id = requirement.material_id))
                            )
                        THEN
                            RAISE EXCEPTION 'Job activation requires a non-empty exact approved copy of active initialized requirements' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $ims_job_activation$;
                CREATE CONSTRAINT TRIGGER require_valid_job_activation
                    AFTER UPDATE OF status ON ims.jobs
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.status = 'draft' AND NEW.status = 'active')
                    EXECUTE FUNCTION ims.require_valid_job_activation();

                CREATE FUNCTION ims.protect_reserved_material_archive() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_mat_archive$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.reservations WHERE material_id = OLD.id AND remaining_quantity > 0)
                        OR EXISTS (SELECT 1 FROM ims.stock_positions WHERE material_id = OLD.id AND (on_hand <> 0 OR reserved <> 0))
                    THEN
                        RAISE EXCEPTION 'Outstanding stock or reservations prevent archiving this material' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_mat_archive$;
                CREATE TRIGGER protect_reserved_material_archive BEFORE UPDATE OF is_active ON ims.materials
                    FOR EACH ROW WHEN (OLD.is_active AND NOT NEW.is_active)
                    EXECUTE FUNCTION ims.protect_reserved_material_archive();

                GRANT SELECT, INSERT ON TABLE ims.reservations, ims.reservation_events TO ims_runtime;
                GRANT UPDATE (remaining_quantity, version) ON TABLE ims.reservations TO ims_runtime;
                GRANT UPDATE (reserved) ON TABLE ims.stock_positions TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $ims_res_down$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.reservations) OR EXISTS (SELECT 1 FROM ims.reservation_events) THEN
                        RAISE EXCEPTION 'Export and review reservation history before rolling back the reservation schema';
                    END IF;
                END;
                $ims_res_down$;

                REVOKE UPDATE (reserved) ON TABLE ims.stock_positions FROM ims_runtime;
                DROP TRIGGER protect_reserved_material_archive ON ims.materials;
                DROP TRIGGER require_valid_job_activation ON ims.jobs;
                DROP TRIGGER require_physical_position_effect ON ims.stock_positions;
                DROP FUNCTION ims.protect_reserved_material_archive(), ims.require_valid_job_activation();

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

                CREATE CONSTRAINT TRIGGER require_physical_position_effect
                    AFTER UPDATE OF on_hand, physical_version, version, updated_at, opening_established ON ims.stock_positions
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.on_hand IS DISTINCT FROM NEW.on_hand OR OLD.physical_version IS DISTINCT FROM NEW.physical_version
                        OR OLD.version IS DISTINCT FROM NEW.version OR OLD.updated_at IS DISTINCT FROM NEW.updated_at
                        OR OLD.opening_established IS DISTINCT FROM NEW.opening_established)
                    EXECUTE FUNCTION ims.require_physical_position_effect();
                """);

            migrationBuilder.DropTable(
                name: "reservation_events",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "reservations",
                schema: "ims");

            migrationBuilder.Sql("""
                DROP FUNCTION ims.protect_reservation_identity(), ims.protect_reservation_event_history(),
                    ims.check_reservation_event_claim(), ims.require_reservation_consistency(),
                    ims.require_reservation_event_committed();
                """);

            migrationBuilder.DropUniqueConstraint(
                name: "ak_job_requirements_identity_scope",
                schema: "ims",
                table: "job_requirements");
        }
    }
}
