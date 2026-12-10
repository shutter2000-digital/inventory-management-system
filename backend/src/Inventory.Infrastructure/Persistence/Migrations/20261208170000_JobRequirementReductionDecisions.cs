using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InventoryDbContext))]
[Migration("20261208170000_JobRequirementReductionDecisions")]
public sealed class JobRequirementReductionDecisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE ims.job_requirement_reduction_decisions (
                request_id uuid PRIMARY KEY REFERENCES ims.job_requirement_reduction_requests(id),
                job_id uuid NOT NULL REFERENCES ims.jobs(id),
                actor_id uuid NOT NULL REFERENCES identity.users(id),
                recorded_at timestamptz NOT NULL,
                reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
                approved_revision bigint,
                operation_receipt_id uuid NOT NULL UNIQUE REFERENCES control.operation_receipts(id),
                UNIQUE (job_id, approved_revision),
                FOREIGN KEY (job_id, approved_revision) REFERENCES ims.job_requirement_revisions(job_id, revision)
            );

            """);
        ApplyDecisionGuard(migrationBuilder, allowRelease: false);
        migrationBuilder.Sql("""
            REVOKE ALL ON FUNCTION ims.apply_job_requirement_reduction_decision() FROM PUBLIC;
            CREATE TRIGGER apply_job_requirement_reduction_decision BEFORE INSERT ON ims.job_requirement_reduction_decisions
                FOR EACH ROW EXECUTE FUNCTION ims.apply_job_requirement_reduction_decision();

            CREATE TRIGGER protect_job_requirement_reduction_decision BEFORE UPDATE OR DELETE ON ims.job_requirement_reduction_decisions
                FOR EACH ROW EXECUTE FUNCTION ims.protect_job_requirement_history();
            CREATE TRIGGER protect_job_requirement_reduction_decision_truncate BEFORE TRUNCATE ON ims.job_requirement_reduction_decisions
                FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_job_requirement_history();
            GRANT SELECT, INSERT ON ims.job_requirement_reduction_decisions TO ims_runtime;
            """);
    }

    internal static void ApplyDecisionGuard(MigrationBuilder migrationBuilder, bool allowRelease)
    {
        var releaseTotal = allowRelease ? " - ims.job_reduction_release_total(request.release_plan)" : string.Empty;
        migrationBuilder.Sql($$"""
            -- Keep the runtime's existing active-job revision restrictions. Only this trigger
            -- can derive an active BOM revision from a persisted, independently decided request.
            CREATE OR REPLACE FUNCTION ims.apply_job_requirement_reduction_decision() RETURNS trigger
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $decision$
            DECLARE
                request ims.job_requirement_reduction_requests%ROWTYPE;
                job_row ims.jobs%ROWTYPE;
                previous ims.job_requirement_revisions%ROWTYPE;
            BEGIN
                SELECT * INTO job_row FROM ims.jobs WHERE id = NEW.job_id FOR NO KEY UPDATE;
                SELECT * INTO request FROM ims.job_requirement_reduction_requests
                    WHERE id = NEW.request_id AND job_id = NEW.job_id;

                IF request.id IS NULL OR NEW.actor_id = request.requested_by OR NEW.recorded_at < request.requested_at
                    OR NOT ims.stock_control_has_appointment(NEW.actor_id, 'controls.director.decide') OR (
                        SELECT count(DISTINCT capability.permission_key)
                        FROM identity.user_roles AS member
                        JOIN identity.role_permissions AS capability ON capability.role_id = member.role_id
                        WHERE member.user_id = NEW.actor_id AND capability.permission_key IN ('jobs.read', 'jobs.exception.approve')
                    ) <> 2 OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts AS receipt
                        WHERE receipt.id = NEW.operation_receipt_id AND receipt.actor_id = NEW.actor_id
                            AND receipt.created_at = NEW.recorded_at AND receipt.committed_at IS NULL
                            AND receipt.action = CASE WHEN NEW.approved_revision IS NULL
                                THEN 'RejectJobRequirementReduction' ELSE 'ApproveJobRequirementReduction' END
                    ) THEN
                    RAISE EXCEPTION 'A reduction requires an independent appointed Director and a matching pending receipt' USING ERRCODE = '23514';
                END IF;
                IF EXISTS (SELECT 1 FROM ims.job_requirement_reduction_decisions WHERE request_id = request.id) THEN
                    RAISE EXCEPTION 'A reduction request already has a final decision' USING ERRCODE = '23514';
                END IF;
                IF NEW.approved_revision IS NULL THEN
                    RETURN NEW;
                END IF;

                IF job_row.status <> 'active' OR job_row.version <> request.job_version
                    OR job_row.original_approved_revision IS DISTINCT FROM request.original_approved_revision
                    OR job_row.current_approved_revision IS DISTINCT FROM request.approved_revision
                    OR job_row.current_requirement_revision <> request.approved_revision
                    OR NEW.approved_revision <> request.approved_revision + 1
                    OR NOT EXISTS (
                        SELECT 1 FROM ims.job_material_commitments(job_row.id, request.original_approved_revision,
                            request.approved_revision) AS basis
                        WHERE basis.requirement_id = request.requirement_id
                            AND basis.requirement_version = request.requirement_version
                            AND basis.approved_quantity = request.previous_quantity
                            AND basis.effective_net_issued = request.effective_net_issued
                            AND basis.outstanding_reserved = request.outstanding_reserved
                            AND request.proposed_quantity >= basis.effective_net_issued + basis.outstanding_reserved{{releaseTotal}}
                            AND scale(request.proposed_quantity) <= basis.quantity_precision
                            AND ims.effective_post_issue_waste(basis.requirement_id) = 0
                    ) THEN
                    RAISE EXCEPTION 'Reduction approval requires current approved commitments' USING ERRCODE = '23514';
                END IF;

                SELECT * INTO STRICT previous FROM ims.job_requirement_revisions
                    WHERE job_id = job_row.id AND revision = request.approved_revision AND approved_by IS NOT NULL;
                INSERT INTO ims.job_requirement_revisions
                    (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count, approved_by, approved_at, sign_off_reference)
                VALUES (job_row.id, NEW.approved_revision, NEW.operation_receipt_id, NEW.actor_id, NEW.recorded_at,
                    'Approved requirement reduction', previous.line_count, NEW.actor_id, NEW.recorded_at, 'Reduction ' || request.id::text);

                INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
                SELECT job_row.id, NEW.approved_revision, line.requirement_id,
                    CASE WHEN line.requirement_id = request.requirement_id THEN request.proposed_quantity ELSE line.required_quantity END,
                    CASE WHEN line.requirement_id = request.requirement_id THEN NEW.approved_revision ELSE line.requirement_version END
                FROM ims.job_requirement_revision_lines AS line
                WHERE line.job_id = job_row.id AND line.revision = request.approved_revision;
                UPDATE ims.jobs
                SET version = version + 1, current_requirement_revision = NEW.approved_revision,
                    current_approved_revision = NEW.approved_revision, updated_by = NEW.actor_id, updated_at = NEW.recorded_at
                WHERE id = job_row.id;
                RETURN NEW;
            END;
            $decision$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (SELECT 1 FROM ims.job_requirement_reduction_decisions)
                    OR EXISTS (SELECT 1 FROM control.operation_receipts
                        WHERE action IN ('ApproveJobRequirementReduction', 'RejectJobRequirementReduction')) THEN
                    RAISE EXCEPTION 'Cannot remove recorded requirement reduction decisions';
                END IF;
            END;
            $guard$;
            DROP TABLE ims.job_requirement_reduction_decisions;
            DROP FUNCTION ims.apply_job_requirement_reduction_decision();
            """);
    }
}