using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InventoryDbContext))]
[Migration("20261208154000_JobRequirementReductionRequests")]
public sealed class JobRequirementReductionRequests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            INSERT INTO identity.permissions (key, description)
            VALUES ('jobs.exception.request', 'Submit a documented and revision-bound job exception request');
            INSERT INTO identity.role_permissions (role_id, permission_key)
            VALUES ('77fd659b-262b-4016-bf65-deb06914e4a6', 'jobs.exception.request');

            CREATE TABLE ims.job_requirement_reduction_requests (
                id uuid PRIMARY KEY,
                job_id uuid NOT NULL REFERENCES ims.jobs(id),
                requirement_id uuid NOT NULL,
                job_version bigint NOT NULL CHECK (job_version >= 0),
                original_approved_revision bigint NOT NULL CHECK (original_approved_revision > 0),
                approved_revision bigint NOT NULL CHECK (approved_revision >= original_approved_revision),
                requirement_version bigint NOT NULL CHECK (requirement_version >= 0),
                previous_quantity numeric NOT NULL CHECK (previous_quantity <= 999999999999.999999 AND scale(previous_quantity) <= 6),
                proposed_quantity numeric NOT NULL CHECK (proposed_quantity > 0 AND proposed_quantity < previous_quantity AND scale(proposed_quantity) <= 6),
                effective_net_issued numeric NOT NULL CHECK (effective_net_issued >= 0),
                outstanding_reserved numeric NOT NULL CHECK (outstanding_reserved >= 0 AND proposed_quantity >= effective_net_issued + outstanding_reserved),
                review_token text NOT NULL CHECK (review_token ~ '^[0-9a-f]{64}$'),
                scope_reference text NOT NULL CHECK (length(btrim(scope_reference)) BETWEEN 1 AND 128),
                reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
                requested_by uuid NOT NULL REFERENCES identity.users(id),
                requested_at timestamptz NOT NULL,
                operation_receipt_id uuid NOT NULL UNIQUE REFERENCES control.operation_receipts(id),
                FOREIGN KEY (job_id, original_approved_revision) REFERENCES ims.job_requirement_revisions(job_id, revision),
                FOREIGN KEY (job_id, approved_revision, requirement_id)
                    REFERENCES ims.job_requirement_revision_lines(job_id, revision, requirement_id)
            );
            GRANT SELECT, INSERT ON ims.job_requirement_reduction_requests TO ims_runtime;

            CREATE FUNCTION ims.check_job_requirement_reduction_request() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            BEGIN
                PERFORM 1 FROM ims.jobs WHERE id = NEW.job_id FOR NO KEY UPDATE;
                IF NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts
                    WHERE id = NEW.operation_receipt_id AND action = 'CreateJobRequirementReduction'
                      AND actor_id = NEW.requested_by AND created_at = NEW.requested_at AND committed_at IS NULL
                ) OR NOT EXISTS (
                    SELECT 1 FROM ims.jobs AS job
                    CROSS JOIN LATERAL ims.job_material_commitments(
                        job.id, job.original_approved_revision, job.current_approved_revision) AS basis
                    WHERE job.id = NEW.job_id AND job.status = 'active' AND job.version = NEW.job_version
                      AND job.original_approved_revision = NEW.original_approved_revision
                      AND job.current_approved_revision = NEW.approved_revision
                      AND basis.requirement_id = NEW.requirement_id AND basis.requirement_version = NEW.requirement_version
                      AND basis.approved_quantity = NEW.previous_quantity
                      AND basis.effective_net_issued = NEW.effective_net_issued
                      AND basis.outstanding_reserved = NEW.outstanding_reserved
                      AND scale(NEW.proposed_quantity) <= basis.quantity_precision
                      AND ims.effective_post_issue_waste(basis.requirement_id) = 0
                ) THEN
                    RAISE EXCEPTION 'A reduction request requires its pending receipt and current approved commitments' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $guard$;

            CREATE TRIGGER check_job_requirement_reduction_request BEFORE INSERT ON ims.job_requirement_reduction_requests
                FOR EACH ROW EXECUTE FUNCTION ims.check_job_requirement_reduction_request();
            CREATE TRIGGER protect_job_requirement_reduction_request BEFORE UPDATE OR DELETE ON ims.job_requirement_reduction_requests
                FOR EACH ROW EXECUTE FUNCTION ims.protect_job_requirement_history();
            CREATE TRIGGER protect_job_requirement_reduction_truncate BEFORE TRUNCATE ON ims.job_requirement_reduction_requests
                FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_job_requirement_history();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (SELECT 1 FROM ims.job_requirement_reduction_requests)
                    OR EXISTS (SELECT 1 FROM control.operation_receipts WHERE action = 'CreateJobRequirementReduction') THEN
                    RAISE EXCEPTION 'Cannot remove recorded requirement reduction evidence';
                END IF;
            END;
            $guard$;
            DROP TABLE ims.job_requirement_reduction_requests;
            DROP FUNCTION ims.check_job_requirement_reduction_request();
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.exception.request';
            DELETE FROM identity.permissions WHERE key = 'jobs.exception.request';
            """);
    }
}