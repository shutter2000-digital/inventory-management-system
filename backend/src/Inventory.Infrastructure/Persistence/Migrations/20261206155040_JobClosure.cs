using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobClosure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "job_closures",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    previous_job_version = table.Column<long>(type: "bigint", nullable: false),
                    resulting_job_version = table.Column<long>(type: "bigint", nullable: false),
                    approved_revision = table.Column<long>(type: "bigint", nullable: true),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    installation_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    customer_handover_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    material_reconciliation_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    supervisor_confirmation = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    external_handover_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    reviewed_state_token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reviewed_materials = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_closures", x => x.id);
                    table.CheckConstraint("ck_job_closures_confirmation", "(outcome = 'completed' AND installation_confirmed AND customer_handover_confirmed\n    AND material_reconciliation_confirmed AND supervisor_confirmation IS NOT NULL\n    AND supervisor_confirmation !~ '^[[:space:][:punct:]]*$'\n    AND (external_handover_reference IS NULL OR btrim(external_handover_reference) <> ''))\nOR (outcome = 'cancelled' AND NOT installation_confirmed AND NOT customer_handover_confirmed\n    AND NOT material_reconciliation_confirmed AND supervisor_confirmation IS NULL AND external_handover_reference IS NULL)");
                    table.CheckConstraint("ck_job_closures_effective_date", "effective_date = (recorded_at AT TIME ZONE 'Asia/Colombo')::date");
                    table.CheckConstraint("ck_job_closures_review", "reason !~ '^[[:space:][:punct:]]*$' AND reviewed_state_token ~ '^[0-9a-f]{64}$'\nAND jsonb_typeof(reviewed_materials) = 'array'");
                    table.CheckConstraint("ck_job_closures_transition", "((previous_status = 'draft' AND outcome = 'cancelled' AND approved_revision IS NULL)\n OR (previous_status = 'active' AND outcome IN ('completed', 'cancelled') AND approved_revision IS NOT NULL))\nAND previous_job_version >= 0 AND resulting_job_version = previous_job_version + 1");
                    table.ForeignKey(
                        name: "fk_job_closures_actor",
                        column: x => x.actor_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_closures_approved_revision",
                        columns: x => new { x.job_id, x.approved_revision },
                        principalSchema: "ims",
                        principalTable: "job_requirement_revisions",
                        principalColumns: new[] { "job_id", "revision" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_closures_job",
                        column: x => x.job_id,
                        principalSchema: "ims",
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_closures_receipt",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_job_closures_actor_id",
                schema: "ims",
                table: "job_closures",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "IX_job_closures_job_id_approved_revision",
                schema: "ims",
                table: "job_closures",
                columns: new[] { "job_id", "approved_revision" });

            migrationBuilder.CreateIndex(
                name: "ux_job_closures_job",
                schema: "ims",
                table: "job_closures",
                column: "job_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_job_closures_receipt",
                schema: "ims",
                table: "job_closures",
                column: "operation_receipt_id",
                unique: true);

            migrationBuilder.Sql("""
                CREATE FUNCTION ims.job_material_commitments(job_id uuid, original_revision bigint, approved_revision bigint)
                RETURNS TABLE (requirement_id uuid, requirement_version bigint, material_id uuid, base_unit_id uuid,
                    quantity_precision smallint, original_approved_quantity numeric, approved_quantity numeric,
                    gross_issued numeric, effective_net_issued numeric, outstanding_reserved numeric,
                    reservation_change_count numeric)
                LANGUAGE sql STABLE SET search_path = pg_catalog AS $ims_closure_commitments$
                    WITH issue_totals AS (
                        SELECT movement.requirement_id, sum(-movement.quantity_delta) AS gross_issued
                        FROM ims.job_requirements AS requirement
                        JOIN ims.stock_movements AS movement ON movement.requirement_id = requirement.id
                        WHERE requirement.job_id = $1 AND movement.kind = 'issue'
                        GROUP BY movement.requirement_id
                    ), reservation_totals AS (
                        SELECT reservation.requirement_id, sum(reservation.remaining_quantity) AS outstanding,
                            sum(1 + reservation.version::numeric) AS change_count
                        FROM ims.reservations AS reservation
                        WHERE reservation.job_id = $1
                        GROUP BY reservation.requirement_id
                    )
                    SELECT requirement.id, current_line.requirement_version, requirement.material_id, requirement.base_unit_id,
                        requirement.quantity_precision, original_line.required_quantity, current_line.required_quantity,
                        coalesce(issues.gross_issued, 0), ims.effective_net_issued(requirement.id),
                        coalesce(reservations.outstanding, 0), coalesce(reservations.change_count, 0)
                    FROM ims.job_requirements AS requirement
                    LEFT JOIN ims.job_requirement_revision_lines AS original_line
                        ON original_line.job_id = requirement.job_id AND original_line.requirement_id = requirement.id
                        AND original_line.revision = $2
                    LEFT JOIN ims.job_requirement_revision_lines AS current_line
                        ON current_line.job_id = requirement.job_id AND current_line.requirement_id = requirement.id
                        AND current_line.revision = $3
                    LEFT JOIN issue_totals AS issues ON issues.requirement_id = requirement.id
                    LEFT JOIN reservation_totals AS reservations ON reservations.requirement_id = requirement.id
                    WHERE $3 IS NOT NULL AND requirement.job_id = $1 AND (current_line.requirement_id IS NOT NULL
                        OR original_line.requirement_id IS NOT NULL OR issues.requirement_id IS NOT NULL
                        OR reservations.requirement_id IS NOT NULL);
                $ims_closure_commitments$;
                REVOKE ALL ON FUNCTION ims.job_material_commitments(uuid, bigint, bigint) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION ims.job_material_commitments(uuid, bigint, bigint) TO ims_runtime;

                CREATE FUNCTION ims.protect_job_closures() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_closure_history$
                BEGIN
                    RAISE EXCEPTION 'Job closure evidence is immutable' USING ERRCODE = '23514';
                END;
                $ims_closure_history$;
                CREATE TRIGGER protect_job_closure_history BEFORE UPDATE OR DELETE ON ims.job_closures
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_job_closures();
                CREATE TRIGGER protect_job_closure_truncate BEFORE TRUNCATE ON ims.job_closures
                    FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_job_closures();

                """);
            ApplyClosureClaim(migrationBuilder, exceptionalEnabled: false);
            migrationBuilder.Sql("""
                CREATE TRIGGER check_job_closure_claim BEFORE INSERT ON ims.job_closures
                    FOR EACH ROW EXECUTE FUNCTION ims.check_job_closure_claim();

                CREATE FUNCTION ims.require_job_closure_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_closure_transition$
                BEGIN
                    IF current_user = 'ims_runtime' AND NOT EXISTS (
                        SELECT 1 FROM ims.job_closures AS evidence
                        WHERE evidence.job_id = NEW.id AND evidence.previous_status = OLD.status
                            AND evidence.outcome = NEW.status
                            AND evidence.previous_job_version = OLD.version AND evidence.resulting_job_version = NEW.version
                            AND evidence.actor_id = NEW.updated_by AND evidence.recorded_at = NEW.updated_at
                            AND evidence.approved_revision IS NOT DISTINCT FROM OLD.current_approved_revision
                    ) THEN
                        RAISE EXCEPTION 'A runtime terminal transition requires its immutable closure evidence'
                            USING ERRCODE = '23514', CONSTRAINT = 'job_closure_transition';
                    END IF;
                    RETURN NULL;
                END;
                $ims_closure_transition$;
                CREATE CONSTRAINT TRIGGER require_job_closure_transition AFTER UPDATE ON ims.jobs
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.status IS DISTINCT FROM NEW.status AND NEW.status IN ('completed', 'cancelled'))
                    EXECUTE FUNCTION ims.require_job_closure_transition();

                CREATE FUNCTION ims.require_committed_job_closure() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $ims_job_closure_commit$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.jobs AS job
                        JOIN control.operation_receipts AS receipt ON receipt.id = NEW.operation_receipt_id
                        JOIN control.audit_events AS audit ON audit.operation_receipt_id = receipt.id
                        WHERE job.id = NEW.job_id AND job.status = NEW.outcome AND job.version = NEW.resulting_job_version
                            AND job.current_approved_revision IS NOT DISTINCT FROM NEW.approved_revision
                            AND job.updated_by = NEW.actor_id AND job.updated_at = NEW.recorded_at
                            AND receipt.committed_at IS NOT NULL
                            AND receipt.result_metadata->'body'->'closure'->>'id' = NEW.id::text
                            AND audit.scope = 'business' AND audit.action = receipt.action
                            AND audit.target_type = 'job' AND audit.target_id = job.id::text
                            AND audit.actor_id = NEW.actor_id AND audit.recorded_at = NEW.recorded_at
                    ) OR EXISTS (SELECT 1 FROM ims.reservations WHERE job_id = NEW.job_id AND remaining_quantity > 0)
                        OR EXISTS (SELECT 1 FROM ims.stock_postings WHERE operation_receipt_id = NEW.operation_receipt_id)
                    THEN
                        RAISE EXCEPTION 'Closure requires the terminal job, a committed outcome and audit, and settlement without physical postings'
                            USING ERRCODE = '23514', CONSTRAINT = 'job_closure_commit';
                    END IF;

                    IF EXISTS (
                        WITH releases AS (
                            SELECT reservation.requirement_id, sum(event.quantity) AS quantity
                            FROM ims.reservation_events AS event
                            JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                            WHERE event.operation_receipt_id = NEW.operation_receipt_id AND event.kind = 'released'
                            GROUP BY reservation.requirement_id
                        )
                        SELECT 1 FROM jsonb_to_recordset(NEW.reviewed_materials) AS reviewed(
                            "requirementId" uuid, "effectiveNetIssued" numeric, "outstandingReserved" numeric)
                        FULL JOIN releases ON releases.requirement_id = reviewed."requirementId"
                        WHERE coalesce(releases.quantity, 0) <> coalesce(reviewed."outstandingReserved", 0)
                            OR CASE WHEN reviewed."requirementId" IS NOT NULL
                                THEN ims.effective_net_issued(reviewed."requirementId") <> reviewed."effectiveNetIssued" ELSE false END
                    ) THEN
                        RAISE EXCEPTION 'The closure must release the reviewed reservations and preserve reviewed net issues'
                            USING ERRCODE = '23514', CONSTRAINT = 'job_closure_release';
                    END IF;
                    RETURN NULL;
                END;
                $ims_job_closure_commit$;
                REVOKE ALL ON FUNCTION ims.require_committed_job_closure() FROM PUBLIC;
                CREATE CONSTRAINT TRIGGER require_committed_job_closure AFTER INSERT ON ims.job_closures
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_committed_job_closure();

                GRANT SELECT, INSERT ON TABLE ims.job_closures TO ims_runtime;
                """);

            ReconcileLedger(migrationBuilder, closureEnabled: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $ims_no_closure_downgrade$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.job_closures) THEN
                        RAISE EXCEPTION 'IMS-023 downgrade would remove committed job closure evidence' USING ERRCODE = '23514';
                    END IF;
                END;
                $ims_no_closure_downgrade$;
                DROP TRIGGER require_job_closure_transition ON ims.jobs;
                DROP FUNCTION ims.require_job_closure_transition();
                """);
            ReconcileLedger(migrationBuilder, closureEnabled: false);
            migrationBuilder.Sql("""
                DROP TRIGGER check_job_closure_claim ON ims.job_closures;
                DROP TRIGGER require_committed_job_closure ON ims.job_closures;
                DROP TRIGGER protect_job_closure_history ON ims.job_closures;
                DROP TRIGGER protect_job_closure_truncate ON ims.job_closures;
                DROP FUNCTION ims.check_job_closure_claim(), ims.require_committed_job_closure(), ims.protect_job_closures();
                DROP FUNCTION ims.job_material_commitments(uuid, bigint, bigint);
                """);

            migrationBuilder.DropTable(
                name: "job_closures",
                schema: "ims");
        }

        internal static void ApplyClosureClaim(MigrationBuilder migrationBuilder, bool exceptionalEnabled)
        {
            var declaration = exceptionalEnabled ? "approved_exception boolean;" : string.Empty;
            var verifyExceptional = exceptionalEnabled ? """
                SELECT EXISTS (
                    SELECT 1 FROM ims.exceptional_job_closure_decisions AS decision
                    JOIN ims.exceptional_job_closure_requests AS request ON request.id = decision.request_id
                    WHERE decision.operation_receipt_id = NEW.operation_receipt_id AND decision.approved
                        AND decision.actor_id = NEW.actor_id AND request.job_id = NEW.job_id
                        AND request.job_version = NEW.previous_job_version AND request.approved_revision = NEW.approved_revision
                        AND (request.variant = 'cancelWithIssuedMaterial') = (NEW.outcome = 'cancelled')
                        AND (request.evidence->'confirmation'->>'supervisorConfirmation') IS NOT DISTINCT FROM NEW.supervisor_confirmation
                        AND (request.evidence->'confirmation'->>'externalHandoverReference') IS NOT DISTINCT FROM NEW.external_handover_reference
                ) INTO approved_exception;
                """ : string.Empty;
            const string ordinaryAction = "CASE NEW.outcome WHEN 'completed' THEN 'CompleteJob' ELSE 'CancelJob' END";
            var action = exceptionalEnabled ? $"CASE WHEN approved_exception THEN 'ApproveExceptionalJobClosure' ELSE {ordinaryAction} END" : ordinaryAction;
            var gross = exceptionalEnabled ? "ims.ordinary_job_gross_issued(basis.requirement_id)" : "basis.gross_issued";
            var ordinary = exceptionalEnabled ? "NOT approved_exception" : "true";

            migrationBuilder.Sql($$"""
                CREATE OR REPLACE FUNCTION ims.check_job_closure_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_closure_claim$
                DECLARE
                    current_job ims.jobs%ROWTYPE;
                    {{declaration}}
                BEGIN
                    SELECT * INTO current_job FROM ims.jobs WHERE id = NEW.job_id FOR NO KEY UPDATE;
                    {{verifyExceptional}}
                    IF current_job.id IS NULL OR current_job.status <> NEW.previous_status
                        OR current_job.version <> NEW.previous_job_version
                        OR current_job.current_approved_revision IS DISTINCT FROM NEW.approved_revision
                        OR NOT EXISTS (
                            SELECT 1 FROM control.operation_receipts AS receipt
                            WHERE receipt.id = NEW.operation_receipt_id AND receipt.actor_id = NEW.actor_id
                                AND receipt.created_at = NEW.recorded_at AND receipt.committed_at IS NULL
                                AND receipt.action = ({{action}})
                        )
                    THEN
                        RAISE EXCEPTION 'Closure evidence requires the current job and matching pending operation'
                            USING ERRCODE = '23514', CONSTRAINT = 'job_closure_claim';
                    END IF;

                    IF jsonb_typeof(NEW.reviewed_materials) <> 'array' THEN
                        RAISE EXCEPTION 'Job closure evidence requires an array of reviewed material commitments'
                            USING ERRCODE = '23514', CONSTRAINT = 'job_closure_snapshot';
                    END IF;

                    IF EXISTS (
                        SELECT 1
                        FROM ims.job_material_commitments(NEW.job_id, current_job.original_approved_revision,
                            NEW.approved_revision) AS basis
                        FULL JOIN jsonb_to_recordset(NEW.reviewed_materials) AS reviewed(
                            "requirementId" uuid, "materialId" uuid, "baseUnitId" uuid, "unitSymbol" text,
                            "quantityPrecision" smallint, "originalApprovedQuantity" numeric, "approvedQuantity" numeric,
                            "grossIssued" numeric, "reusableReturned" numeric, "effectiveNetIssued" numeric, "outstandingReserved" numeric)
                            ON reviewed."requirementId" = basis.requirement_id
                        LEFT JOIN ims.units_of_measure AS unit ON unit.id = basis.base_unit_id
                        WHERE basis.requirement_id IS NULL OR reviewed."requirementId" IS NULL
                            OR ROW(basis.material_id, basis.base_unit_id, unit.symbol, basis.quantity_precision,
                                basis.original_approved_quantity, basis.approved_quantity, {{gross}},
                                {{gross}} - basis.effective_net_issued, basis.effective_net_issued, basis.outstanding_reserved)
                            IS DISTINCT FROM ROW(reviewed."materialId", reviewed."baseUnitId", reviewed."unitSymbol", reviewed."quantityPrecision",
                                reviewed."originalApprovedQuantity", reviewed."approvedQuantity", reviewed."grossIssued",
                                reviewed."reusableReturned", reviewed."effectiveNetIssued", reviewed."outstandingReserved")
                    ) OR (SELECT count(DISTINCT line->>'requirementId') FROM jsonb_array_elements(NEW.reviewed_materials) AS line)
                        <> jsonb_array_length(NEW.reviewed_materials)
                    THEN
                        RAISE EXCEPTION 'Closure evidence must describe the actual reviewed material commitments'
                            USING ERRCODE = '23514', CONSTRAINT = 'job_closure_snapshot';
                    END IF;

                    IF ({{ordinary}}) AND ((NEW.outcome = 'completed' AND NOT EXISTS (
                        SELECT 1 FROM ims.job_requirement_revision_lines
                        WHERE job_id = NEW.job_id AND revision = NEW.approved_revision
                    )) OR EXISTS (
                        SELECT 1 FROM jsonb_to_recordset(NEW.reviewed_materials) AS line(
                            "approvedQuantity" numeric, "effectiveNetIssued" numeric, "outstandingReserved" numeric)
                        WHERE (NEW.outcome = 'completed' AND (line."effectiveNetIssued" <> coalesce(line."approvedQuantity", 0)
                            OR line."outstandingReserved" <> 0))
                            OR (NEW.outcome = 'cancelled' AND line."effectiveNetIssued" <> 0)
                    )) THEN
                        RAISE EXCEPTION 'The current material commitments do not support ordinary closure'
                            USING ERRCODE = '23514', CONSTRAINT = 'job_closure_reconciliation';
                    END IF;
                    RETURN NEW;
                END;
                $ims_closure_claim$;
                """);
        }

        internal static void ReconcileLedger(MigrationBuilder migrationBuilder, bool closureEnabled, bool exceptionalEnabled = false, bool reductionReleasesEnabled = false)
        {
            const string closureTransitionRule = """

                        OR (OLD.status IN ('draft', 'active')
                            AND (NEW.status = 'cancelled' OR (OLD.status = 'active' AND NEW.status = 'completed'))
                            AND NEW.current_requirement_revision = OLD.current_requirement_revision
                            AND NEW.original_approved_revision IS NOT DISTINCT FROM OLD.original_approved_revision
                            AND NEW.current_approved_revision IS NOT DISTINCT FROM OLD.current_approved_revision)
                """;
            const string closureEventRule = """
                            AND (receipt.action NOT IN ('CompleteJob', 'CancelJob') OR EXISTS (
                                SELECT 1 FROM ims.job_closures AS closure
                                WHERE closure.operation_receipt_id = NEW.operation_receipt_id AND closure.job_id = reservation.job_id
                                    AND NEW.kind = 'released'
                            ))
                """;
            const string terminalSettlementRule = """
                 AND NOT (TG_OP = 'UPDATE' AND OLD.remaining_quantity > 0 AND current_row.remaining_quantity = 0 AND EXISTS (
                        SELECT 1 FROM ims.job_closures AS closure
                        JOIN ims.jobs AS job ON job.id = closure.job_id AND job.status = closure.outcome
                        JOIN control.operation_receipts AS receipt ON receipt.id = closure.operation_receipt_id
                        JOIN ims.reservation_events AS event ON event.operation_receipt_id = receipt.id
                        WHERE closure.job_id = current_row.job_id AND receipt.committed_at IS NOT NULL
                            AND event.reservation_id = current_row.id AND event.kind = 'released'
                        HAVING count(*) = 1 AND sum(event.quantity) = OLD.remaining_quantity
                    ))
                """;
            var closureTransition = closureEnabled ? closureTransitionRule : string.Empty;
            var exceptionalAction = exceptionalEnabled ? ", 'ApproveExceptionalJobClosure'" : string.Empty;
            var closureActions = closureEnabled ? ", 'CompleteJob', 'CancelJob'" + exceptionalAction : string.Empty;
            var closureEventSource = closureEnabled ? closureEventRule.Replace("'CompleteJob', 'CancelJob'", "'CompleteJob', 'CancelJob'" + exceptionalAction) + "\n" : string.Empty;
            var terminalSettlement = closureEnabled ? terminalSettlementRule : string.Empty;
            var reductionAction = reductionReleasesEnabled ? ", 'ApproveJobRequirementReduction'" : string.Empty;
            var reductionEventSource = reductionReleasesEnabled ? """
                            AND (receipt.action <> 'ApproveJobRequirementReduction' OR EXISTS (
                                SELECT 1 FROM ims.job_requirement_reduction_decisions AS decision
                                JOIN ims.job_requirement_reduction_requests AS request ON request.id = decision.request_id
                                CROSS JOIN LATERAL jsonb_to_recordset(request.release_plan) AS planned("reservationId" uuid, quantity numeric)
                                WHERE decision.operation_receipt_id = NEW.operation_receipt_id AND decision.approved_revision IS NOT NULL
                                    AND request.job_id = reservation.job_id AND request.requirement_id = reservation.requirement_id
                                    AND planned."reservationId" = reservation.id AND planned.quantity = NEW.quantity
                                    AND NEW.kind = 'released'
                            ))

                """ : string.Empty;
            var excludeClosurePosting = closureEnabled ? $"\n            AND action NOT IN ('CompleteJob', 'CancelJob'{exceptionalAction}{reductionAction})" : string.Empty;

            migrationBuilder.Sql($$"""
                CREATE OR REPLACE FUNCTION ims.protect_job_identity() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_act_job$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        IF NEW.version <> 0 OR NEW.current_requirement_revision <> 1 OR NEW.status <> 'draft'
                            OR NEW.original_approved_revision IS NOT NULL OR NEW.current_approved_revision IS NOT NULL THEN
                            RAISE EXCEPTION 'A new job must start with its first unapproved draft revision' USING ERRCODE = '23514';
                        END IF;
                        RETURN NEW;
                    END IF;

                    IF ROW(NEW.id, NEW.external_reference, NEW.external_reference_key, NEW.title, NEW.created_by, NEW.created_at)
                        IS DISTINCT FROM ROW(OLD.id, OLD.external_reference, OLD.external_reference_key, OLD.title, OLD.created_by, OLD.created_at)
                        OR NEW.version <> OLD.version + 1
                        OR NEW.current_requirement_revision NOT BETWEEN OLD.current_requirement_revision AND OLD.current_requirement_revision + 1
                        OR (OLD.status = 'draft' AND NEW.status = 'draft' AND (NEW.current_requirement_revision = OLD.current_requirement_revision
                            OR NEW.original_approved_revision IS NOT NULL OR NEW.current_approved_revision IS NOT NULL))
                        OR (OLD.original_approved_revision IS NOT NULL AND NEW.original_approved_revision IS DISTINCT FROM OLD.original_approved_revision)
                        OR (OLD.current_approved_revision IS NOT NULL AND coalesce(NEW.current_approved_revision, 0) < OLD.current_approved_revision)
                        OR (OLD.status IN ('completed', 'cancelled') AND NEW.status IN ('draft', 'active'))
                    THEN
                        RAISE EXCEPTION 'Job identity, original approval and revision chronology are protected' USING ERRCODE = '23514';
                    END IF;

                    -- Keep the runtime transition allowlist narrower than the owner fixture paths.
                    IF current_user = 'ims_runtime' AND NOT (
                        (OLD.status = 'draft' AND NEW.status = 'draft'
                            AND OLD.original_approved_revision IS NULL AND OLD.current_approved_revision IS NULL
                            AND NEW.original_approved_revision IS NULL AND NEW.current_approved_revision IS NULL
                            AND NEW.current_requirement_revision = OLD.current_requirement_revision + 1)
                        OR (OLD.status = 'draft' AND NEW.status = 'active'
                            AND OLD.original_approved_revision IS NULL AND OLD.current_approved_revision IS NULL
                            AND NEW.current_requirement_revision = OLD.current_requirement_revision + 1
                            AND NEW.original_approved_revision = NEW.current_requirement_revision
                            AND NEW.current_approved_revision = NEW.current_requirement_revision){{closureTransition}}
                    ) THEN
                        RAISE EXCEPTION 'The requested runtime job lifecycle transition is unavailable job' USING ERRCODE = '23514';
                    END IF;

                    RETURN NEW;
                END;
                $ims_act_job$;

                CREATE OR REPLACE FUNCTION ims.check_reservation_event_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_act_event_claim$
                BEGIN
                    IF NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts AS receipt
                        WHERE receipt.id = NEW.operation_receipt_id
                            AND receipt.actor_id = NEW.actor_id
                            AND receipt.created_at = NEW.recorded_at
                            AND receipt.committed_at IS NULL
                            AND ((NEW.kind = 'allocated' AND receipt.action IN ('ReserveJobStock', 'ReallocateJobStock', 'ActivateJob'))
                                OR (NEW.kind = 'released' AND receipt.action IN ('ReleaseJobReservation', 'ReallocateJobStock'{{closureActions}}{{reductionAction}}))
                                OR (NEW.kind = 'consumed' AND receipt.action = 'PostStockIssue'))
                    ) OR NOT EXISTS (
                        SELECT 1 FROM ims.reservations AS reservation
                        JOIN ims.job_requirements AS requirement ON requirement.id = reservation.requirement_id
                        JOIN ims.materials AS material ON material.id = reservation.material_id
                        JOIN ims.stock_positions AS position ON position.material_id = reservation.material_id
                        JOIN control.operation_receipts AS receipt ON receipt.id = NEW.operation_receipt_id
                        WHERE reservation.id = NEW.reservation_id
                            AND scale(NEW.quantity) <= requirement.quantity_precision
                            AND position.opening_established
                            AND EXISTS (SELECT 1 FROM ims.opening_establishments AS opening WHERE opening.material_id = reservation.material_id)
                            AND (NEW.kind <> 'allocated' OR (material.is_active
                                AND NEW.quantity = reservation.allocated_quantity
                                AND NEW.actor_id = reservation.created_by
                                AND NEW.recorded_at = reservation.created_at))
                            AND (receipt.action <> 'ActivateJob' OR EXISTS (
                                SELECT 1 FROM ims.job_requirement_revisions AS revision
                                WHERE revision.job_id = reservation.job_id
                                    AND revision.operation_receipt_id = NEW.operation_receipt_id
                                    AND revision.approved_by = NEW.actor_id
                                    AND revision.approved_at = NEW.recorded_at
                            ))
                {{closureEventSource}}{{reductionEventSource}}            AND (NEW.kind <> 'consumed' OR (material.is_active AND EXISTS (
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
                $ims_act_event_claim$;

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
                                    AND ims.effective_net_issued(current_row.requirement_id)
                                      + (SELECT coalesce(sum(other.remaining_quantity), 0)
                                        FROM ims.reservations AS other
                                        WHERE other.requirement_id = current_row.requirement_id
                                            AND other.remaining_quantity > 0) <= line.required_quantity
                            ))
                    ){{terminalSettlement}} THEN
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

                CREATE OR REPLACE FUNCTION ims.check_stock_posting_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_posting_claim$
                BEGIN
                    IF NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts WHERE id = NEW.operation_receipt_id
                            AND actor_id = NEW.actor_id AND committed_at IS NULL AND created_at = NEW.recorded_at
                            AND (NEW.kind <> 'opening' OR action = 'ApproveOpeningBatch')
                            AND ((NEW.kind = 'reusable_return') = (action = 'PostStockReturn')){{excludeClosurePosting}}
                    ) THEN
                        RAISE EXCEPTION 'A posting requires its pending operation and Colombo date' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_posting_claim$;
                """);
        }
    }
}
