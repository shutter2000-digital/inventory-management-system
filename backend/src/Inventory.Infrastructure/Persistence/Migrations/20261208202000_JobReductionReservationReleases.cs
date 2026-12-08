using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InventoryDbContext))]
[Migration("20261208202000_JobReductionReservationReleases")]
public sealed class JobReductionReservationReleases : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $migration$
            DECLARE old_name name;
            BEGIN
                SELECT conname INTO STRICT old_name FROM pg_constraint
                WHERE conrelid = 'ims.job_requirement_reduction_requests'::regclass AND contype = 'c'
                    AND pg_get_constraintdef(oid) LIKE '%proposed_quantity >= (effective_net_issued + outstanding_reserved)%';
                EXECUTE format('ALTER TABLE ims.job_requirement_reduction_requests DROP CONSTRAINT %I', old_name);
            END;
            $migration$;

            ALTER TABLE ims.job_requirement_reduction_requests ADD COLUMN release_plan jsonb NOT NULL DEFAULT '[]'::jsonb,
                ADD CONSTRAINT job_reduction_remaining_commitments CHECK (
                    outstanding_reserved >= 0 AND proposed_quantity >= effective_net_issued
                    AND jsonb_typeof(release_plan) = 'array' AND jsonb_array_length(release_plan) <= 100
                );

            CREATE FUNCTION ims.job_reduction_release_total(plan jsonb) RETURNS numeric
            LANGUAGE sql IMMUTABLE SET search_path = pg_catalog AS $releases$
                SELECT coalesce(sum(line.quantity), 0)
                FROM jsonb_to_recordset(plan) AS line(quantity numeric);
            $releases$;

            CREATE FUNCTION ims.validate_job_reduction_release_plan(request ims.job_requirement_reduction_requests, actor uuid) RETURNS void
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            BEGIN
                IF ims.job_reduction_release_total(request.release_plan) IS DISTINCT FROM
                    greatest(0, request.effective_net_issued + request.outstanding_reserved - request.proposed_quantity)
                THEN
                    RAISE EXCEPTION 'Reduction must bind exactly the required unused reservation release' USING ERRCODE = '23514';
                END IF;
                IF jsonb_array_length(request.release_plan) = 0 THEN
                    RETURN;
                END IF;
                IF NOT EXISTS (
                    SELECT 1 FROM identity.user_roles AS member
                    JOIN identity.role_permissions AS capability ON capability.role_id = member.role_id
                    WHERE member.user_id = actor AND capability.permission_key = 'jobs.release'
                ) OR (
                    SELECT count(DISTINCT reservation.id)
                    FROM jsonb_to_recordset(request.release_plan) AS line("reservationId" uuid, quantity numeric, "expectedReservationVersion" bigint)
                    JOIN ims.reservations AS reservation ON reservation.id = line."reservationId"
                    JOIN ims.job_requirements AS requirement ON requirement.id = request.requirement_id
                    WHERE reservation.job_id = request.job_id AND reservation.requirement_id = request.requirement_id
                        AND reservation.version = line."expectedReservationVersion"
                        AND line.quantity > 0 AND line.quantity <= reservation.remaining_quantity
                        AND scale(line.quantity) <= requirement.quantity_precision
                ) <> jsonb_array_length(request.release_plan)
                THEN
                    RAISE EXCEPTION 'Reduction releases require an authorized actor and current unique same-requirement reservations'
                        USING ERRCODE = '23514';
                END IF;
            END;
            $guard$;

            CREATE FUNCTION ims.check_job_reduction_release_plan() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            DECLARE request ims.job_requirement_reduction_requests%ROWTYPE;
            BEGIN
                PERFORM 1 FROM ims.jobs WHERE id = NEW.job_id FOR NO KEY UPDATE;
                IF TG_TABLE_NAME = 'job_requirement_reduction_requests' THEN
                    PERFORM ims.validate_job_reduction_release_plan(NEW, NEW.requested_by);
                ELSIF NEW.approved_revision IS NOT NULL THEN
                    SELECT * INTO STRICT request FROM ims.job_requirement_reduction_requests WHERE id = NEW.request_id;
                    PERFORM ims.validate_job_reduction_release_plan(request, NEW.actor_id);
                END IF;
                RETURN NEW;
            END;
            $guard$;
            CREATE TRIGGER a_check_job_reduction_release_plan BEFORE INSERT ON ims.job_requirement_reduction_requests
                FOR EACH ROW EXECUTE FUNCTION ims.check_job_reduction_release_plan();
            CREATE TRIGGER a_check_job_reduction_release_plan BEFORE INSERT ON ims.job_requirement_reduction_decisions
                FOR EACH ROW EXECUTE FUNCTION ims.check_job_reduction_release_plan();

            CREATE FUNCTION ims.require_job_reduction_release_effect() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            DECLARE request ims.job_requirement_reduction_requests%ROWTYPE;
            BEGIN
                SELECT * INTO STRICT request FROM ims.job_requirement_reduction_requests WHERE id = NEW.request_id;
                IF EXISTS (
                    WITH planned AS (
                        SELECT line."reservationId" AS reservation_id, line.quantity
                        FROM jsonb_to_recordset(request.release_plan) AS line("reservationId" uuid, quantity numeric)
                        WHERE NEW.approved_revision IS NOT NULL
                    ), actual AS (
                        SELECT event.reservation_id, sum(event.quantity) AS quantity, count(*) AS records
                        FROM ims.reservation_events AS event WHERE event.operation_receipt_id = NEW.operation_receipt_id
                            AND event.kind = 'released'
                        GROUP BY event.reservation_id
                    )
                    SELECT 1 FROM planned FULL JOIN actual USING (reservation_id)
                    WHERE actual.quantity IS DISTINCT FROM planned.quantity OR actual.records IS DISTINCT FROM 1::bigint
                ) OR EXISTS (SELECT 1 FROM ims.stock_postings WHERE operation_receipt_id = NEW.operation_receipt_id)
                    OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts AS receipt WHERE receipt.id = NEW.operation_receipt_id
                            AND receipt.committed_at IS NOT NULL AND receipt.result_metadata->>'targetId' = request.job_id::text
                    )
                THEN
                    RAISE EXCEPTION 'Reduction requires its audited exact releases and preserves physical stock' USING ERRCODE = '23514';
                END IF;
                RETURN NULL;
            END;
            $guard$;
            CREATE CONSTRAINT TRIGGER require_job_reduction_release_effect AFTER INSERT ON ims.job_requirement_reduction_decisions
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_job_reduction_release_effect();

            REVOKE ALL ON FUNCTION ims.validate_job_reduction_release_plan(ims.job_requirement_reduction_requests, uuid),
                ims.job_reduction_release_total(jsonb) FROM PUBLIC;
            GRANT EXECUTE ON FUNCTION ims.validate_job_reduction_release_plan(ims.job_requirement_reduction_requests, uuid),
                ims.job_reduction_release_total(jsonb) TO ims_runtime;
            """);
        JobRequirementReductionDecisions.ApplyDecisionGuard(migrationBuilder, allowRelease: true);
        JobClosure.ReconcileLedger(migrationBuilder, closureEnabled: true, exceptionalEnabled: true, reductionReleasesEnabled: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (SELECT 1 FROM ims.job_requirement_reduction_requests WHERE release_plan <> '[]'::jsonb) THEN
                    RAISE EXCEPTION 'Cannot remove reviewed reduction releases';
                END IF;
            END;
            $guard$;
            """);
        JobClosure.ReconcileLedger(migrationBuilder, closureEnabled: true, exceptionalEnabled: true);
        JobRequirementReductionDecisions.ApplyDecisionGuard(migrationBuilder, allowRelease: false);
        migrationBuilder.Sql("""
            DROP TRIGGER require_job_reduction_release_effect ON ims.job_requirement_reduction_decisions;
            DROP TRIGGER a_check_job_reduction_release_plan ON ims.job_requirement_reduction_requests;
            DROP TRIGGER a_check_job_reduction_release_plan ON ims.job_requirement_reduction_decisions;
            DROP FUNCTION ims.require_job_reduction_release_effect(), ims.check_job_reduction_release_plan(),
                ims.validate_job_reduction_release_plan(ims.job_requirement_reduction_requests, uuid), ims.job_reduction_release_total(jsonb);
            ALTER TABLE ims.job_requirement_reduction_requests DROP CONSTRAINT job_reduction_remaining_commitments, DROP COLUMN release_plan,
                ADD CONSTRAINT job_reduction_commitments CHECK (outstanding_reserved >= 0 AND proposed_quantity >= effective_net_issued + outstanding_reserved);
            """);
    }
}