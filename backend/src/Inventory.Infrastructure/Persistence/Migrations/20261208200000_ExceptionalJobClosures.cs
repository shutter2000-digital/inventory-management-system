using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InventoryDbContext))]
[Migration("20261208200000_ExceptionalJobClosures")]
public sealed class ExceptionalJobClosures : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE ims.exceptional_job_closure_requests (
                id uuid PRIMARY KEY,
                job_id uuid NOT NULL REFERENCES ims.jobs(id),
                variant text NOT NULL CHECK (variant IN ('completeWithSettlement', 'completeUnderConsumption', 'cancelWithIssuedMaterial')),
                job_version bigint NOT NULL CHECK (job_version >= 0),
                original_revision bigint NOT NULL,
                approved_revision bigint NOT NULL CHECK (approved_revision >= original_revision),
                evidence jsonb NOT NULL CHECK (jsonb_typeof(evidence->'basis') = 'object' AND jsonb_typeof(evidence->'lines') = 'array'),
                reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
                requested_by uuid NOT NULL REFERENCES identity.users(id),
                requested_at timestamptz NOT NULL,
                operation_receipt_id uuid NOT NULL UNIQUE REFERENCES control.operation_receipts(id),
                FOREIGN KEY (job_id, original_revision) REFERENCES ims.job_requirement_revisions(job_id, revision),
                FOREIGN KEY (job_id, approved_revision) REFERENCES ims.job_requirement_revisions(job_id, revision)
            );
            CREATE INDEX ix_exceptional_job_closure_job ON ims.exceptional_job_closure_requests(job_id);
            CREATE TABLE ims.exceptional_job_closure_decisions (
                request_id uuid PRIMARY KEY REFERENCES ims.exceptional_job_closure_requests(id),
                actor_id uuid NOT NULL REFERENCES identity.users(id),
                recorded_at timestamptz NOT NULL,
                reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
                approved boolean NOT NULL,
                operation_receipt_id uuid NOT NULL UNIQUE REFERENCES control.operation_receipts(id)
            );
            GRANT SELECT, INSERT ON ims.exceptional_job_closure_requests, ims.exceptional_job_closure_decisions TO ims_runtime;
            CREATE TRIGGER protect_exceptional_closure_request BEFORE UPDATE OR DELETE OR TRUNCATE ON ims.exceptional_job_closure_requests
                FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_job_requirement_history();
            CREATE TRIGGER protect_exceptional_closure_decision BEFORE UPDATE OR DELETE OR TRUNCATE ON ims.exceptional_job_closure_decisions
                FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_job_requirement_history();

            CREATE FUNCTION ims.validate_exceptional_closure(request ims.exceptional_job_closure_requests) RETURNS void
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            DECLARE
                commitments integer;
                matches integer;
                applicable boolean;
            BEGIN
                PERFORM 1 FROM ims.jobs AS job
                WHERE job.id = request.job_id AND job.status = 'active' AND job.version = request.job_version
                    AND job.original_approved_revision = request.original_revision
                    AND job.current_approved_revision = request.approved_revision
                FOR NO KEY UPDATE;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Exceptional closure requires the current active approved job' USING ERRCODE = '23514';
                END IF;

                IF (request.variant = 'cancelWithIssuedMaterial' AND request.evidence->'confirmation' IS DISTINCT FROM 'null'::jsonb)
                    OR (request.variant <> 'cancelWithIssuedMaterial' AND (
                        request.evidence->'confirmation'->'installationConfirmed' IS DISTINCT FROM 'true'::jsonb
                        OR request.evidence->'confirmation'->'customerHandoverConfirmed' IS DISTINCT FROM 'true'::jsonb
                        OR request.evidence->'confirmation'->'materialReconciliationConfirmed' IS DISTINCT FROM 'true'::jsonb
                        OR coalesce(length(btrim(request.evidence->'confirmation'->>'supervisorConfirmation')), 0) NOT BETWEEN 1 AND 1000
                    ))
                THEN
                    RAISE EXCEPTION 'Exceptional completion requires installation, handover and reconciliation evidence' USING ERRCODE = '23514';
                END IF;

                WITH actual AS (
                    SELECT basis.requirement_id, basis.approved_quantity, basis.effective_net_issued, basis.quantity_precision,
                        basis.outstanding_reserved, ims.effective_post_issue_waste(basis.requirement_id) AS waste,
                        totals.effective AS replacement, totals.effective_overrun AS overrun
                    FROM ims.job_material_commitments(request.job_id, request.original_revision, request.approved_revision) AS basis
                    CROSS JOIN LATERAL ims.exceptional_job_issue_totals(basis.requirement_id) AS totals
                    WHERE basis.approved_quantity IS NOT NULL
                ), verified AS (
                    SELECT DISTINCT actual.requirement_id,
                        CASE request.variant
                            WHEN 'completeWithSettlement' THEN actual.waste > 0 OR actual.replacement > 0 OR actual.overrun > 0
                            WHEN 'completeUnderConsumption' THEN line."accountedQuantity" < actual.approved_quantity + actual.overrun
                            ELSE actual.effective_net_issued + actual.replacement + actual.overrun > 0
                        END AS applicable
                    FROM actual
                    JOIN jsonb_to_recordset(request.evidence->'lines') AS line(
                        "requirementId" uuid, "accountedQuantity" numeric, "evidenceReference" text, "shortfallReason" text, "retentionReason" text)
                        ON line."requirementId" = actual.requirement_id
                    JOIN jsonb_to_recordset(request.evidence->'basis'->'materials') AS reviewed(
                        "requirementId" uuid, approved numeric, "ordinaryIssued" numeric, waste numeric, replacement numeric, overrun numeric, reserved numeric)
                        ON reviewed."requirementId" = actual.requirement_id
                    WHERE ROW(reviewed.approved, reviewed."ordinaryIssued", reviewed.waste, reviewed.replacement, reviewed.overrun, reviewed.reserved)
                        IS NOT DISTINCT FROM ROW(actual.approved_quantity, actual.effective_net_issued, actual.waste, actual.replacement,
                            actual.overrun, actual.outstanding_reserved)
                        AND line."accountedQuantity" >= 0 AND scale(line."accountedQuantity") <= actual.quantity_precision
                        AND length(btrim(line."evidenceReference")) BETWEEN 1 AND 128
                        AND line."accountedQuantity" + actual.waste = actual.effective_net_issued + actual.replacement + actual.overrun
                        AND CASE request.variant
                            WHEN 'completeWithSettlement' THEN line."accountedQuantity" = actual.approved_quantity + actual.overrun AND line."retentionReason" IS NULL
                                AND line."shortfallReason" IS NULL
                            WHEN 'completeUnderConsumption' THEN line."accountedQuantity" <= actual.approved_quantity + actual.overrun AND line."retentionReason" IS NULL
                                AND CASE WHEN line."accountedQuantity" < actual.approved_quantity + actual.overrun
                                    THEN length(btrim(line."shortfallReason")) BETWEEN 1 AND 1000 ELSE line."shortfallReason" IS NULL END
                            ELSE line."shortfallReason" IS NULL AND CASE WHEN line."accountedQuantity" > 0
                                THEN length(btrim(line."retentionReason")) BETWEEN 1 AND 1000 ELSE line."retentionReason" IS NULL END
                        END
                )
                SELECT (SELECT count(*) FROM actual), count(*), coalesce(bool_or(verified.applicable), false)
                INTO commitments, matches, applicable
                FROM verified;
                IF NOT applicable OR commitments <> matches OR commitments <> jsonb_array_length(request.evidence->'lines')
                    OR commitments <> jsonb_array_length(request.evidence->'basis'->'materials')
                THEN
                    RAISE EXCEPTION 'Exceptional closure must reconcile the exact reviewed material commitments' USING ERRCODE = '23514';
                END IF;
            END;
            $guard$;

            CREATE FUNCTION ims.exceptional_job_issue_totals(requirement uuid)
            RETURNS TABLE (effective numeric, effective_overrun numeric)
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $totals$
                SELECT totals.effective, 0::numeric FROM ims.job_waste_replacement_totals(requirement, NULL) AS totals;
            $totals$;

            CREATE FUNCTION ims.check_exceptional_closure_request() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts AS receipt
                    WHERE receipt.id = NEW.operation_receipt_id AND receipt.action = 'CreateExceptionalJobClosure'
                        AND receipt.actor_id = NEW.requested_by AND receipt.created_at = NEW.requested_at AND receipt.committed_at IS NULL
                ) OR (
                    SELECT count(DISTINCT capability.permission_key)
                    FROM identity.user_roles AS member
                    JOIN identity.role_permissions AS capability ON capability.role_id = member.role_id
                    WHERE member.user_id = NEW.requested_by
                        AND capability.permission_key IN ('jobs.read', 'jobs.close', 'jobs.exception.request')
                ) <> 3 THEN
                    RAISE EXCEPTION 'Exceptional closure requires an authorized submission and pending receipt' USING ERRCODE = '23514';
                END IF;
                PERFORM ims.validate_exceptional_closure(NEW);
                RETURN NEW;
            END;
            $guard$;
            CREATE TRIGGER check_exceptional_closure_request BEFORE INSERT ON ims.exceptional_job_closure_requests
                FOR EACH ROW EXECUTE FUNCTION ims.check_exceptional_closure_request();

            CREATE FUNCTION ims.check_exceptional_closure_decision() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            DECLARE request ims.exceptional_job_closure_requests%ROWTYPE;
            BEGIN
                SELECT * INTO request FROM ims.exceptional_job_closure_requests WHERE id = NEW.request_id;
                IF request.id IS NULL OR NEW.actor_id = request.requested_by OR NEW.recorded_at < request.requested_at
                    OR NOT ims.stock_control_has_appointment(NEW.actor_id, 'controls.director.decide')
                    OR (
                        SELECT count(DISTINCT capability.permission_key)
                        FROM identity.user_roles AS member
                        JOIN identity.role_permissions AS capability ON capability.role_id = member.role_id
                        WHERE member.user_id = NEW.actor_id AND capability.permission_key IN ('jobs.read', 'jobs.exception.approve')
                    ) <> 2
                    OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts AS receipt WHERE receipt.id = NEW.operation_receipt_id
                            AND receipt.actor_id = NEW.actor_id AND receipt.created_at = NEW.recorded_at AND receipt.committed_at IS NULL
                            AND receipt.action = CASE WHEN NEW.approved THEN 'ApproveExceptionalJobClosure' ELSE 'RejectExceptionalJobClosure' END
                    )
                THEN
                    RAISE EXCEPTION 'Exceptional closure requires an independent authorized decision and pending receipt' USING ERRCODE = '23514';
                END IF;
                IF NEW.approved THEN
                    PERFORM ims.validate_exceptional_closure(request);
                END IF;
                RETURN NEW;
            END;
            $guard$;
            CREATE TRIGGER check_exceptional_closure_decision BEFORE INSERT ON ims.exceptional_job_closure_decisions
                FOR EACH ROW EXECUTE FUNCTION ims.check_exceptional_closure_decision();

            CREATE FUNCTION ims.require_exceptional_closure_outcome() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            DECLARE
                request ims.exceptional_job_closure_requests%ROWTYPE;
                approved boolean := false;
            BEGIN
                IF TG_TABLE_NAME = 'exceptional_job_closure_requests' THEN
                    request := NEW;
                ELSE
                    SELECT * INTO request FROM ims.exceptional_job_closure_requests WHERE id = NEW.request_id;
                    approved := NEW.approved;
                END IF;
                IF NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts AS receipt WHERE receipt.id = NEW.operation_receipt_id
                        AND receipt.committed_at IS NOT NULL AND receipt.result_metadata->>'targetId' =
                            CASE WHEN approved THEN request.job_id::text ELSE request.id::text END
                ) OR approved IS DISTINCT FROM EXISTS (
                    SELECT 1 FROM ims.job_closures AS closure WHERE closure.operation_receipt_id = NEW.operation_receipt_id
                        AND closure.job_id = request.job_id
                ) OR EXISTS (SELECT 1 FROM ims.stock_postings WHERE operation_receipt_id = NEW.operation_receipt_id)
                THEN
                    RAISE EXCEPTION 'Exceptional closure requires its exact audited outcome without physical stock effects' USING ERRCODE = '23514';
                END IF;
                RETURN NULL;
            END;
            $guard$;
            CREATE CONSTRAINT TRIGGER require_exceptional_closure_submission AFTER INSERT ON ims.exceptional_job_closure_requests
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_exceptional_closure_outcome();
            CREATE CONSTRAINT TRIGGER require_exceptional_closure_decision AFTER INSERT ON ims.exceptional_job_closure_decisions
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_exceptional_closure_outcome();
            """);
        JobClosure.ApplyClosureClaim(migrationBuilder, exceptionalEnabled: true);
        JobClosure.ReconcileLedger(migrationBuilder, closureEnabled: true, exceptionalEnabled: true);
        ApplyOrdinaryGate(migrationBuilder, exceptionalEnabled: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (SELECT 1 FROM ims.exceptional_job_closure_requests) THEN
                    RAISE EXCEPTION 'Cannot remove recorded exceptional closure evidence';
                END IF;
            END;
            $guard$;
            """);
        ApplyOrdinaryGate(migrationBuilder, exceptionalEnabled: false);
        JobClosure.ReconcileLedger(migrationBuilder, closureEnabled: true);
        JobClosure.ApplyClosureClaim(migrationBuilder, exceptionalEnabled: false);
        migrationBuilder.Sql("""
            DROP TRIGGER require_exceptional_closure_submission ON ims.exceptional_job_closure_requests;
            DROP TRIGGER require_exceptional_closure_decision ON ims.exceptional_job_closure_decisions;
            DROP FUNCTION ims.require_exceptional_closure_outcome();
            DROP FUNCTION ims.check_exceptional_closure_decision() CASCADE;
            DROP FUNCTION ims.check_exceptional_closure_request() CASCADE;
            DROP FUNCTION ims.validate_exceptional_closure(ims.exceptional_job_closure_requests);
            DROP FUNCTION ims.exceptional_job_issue_totals(uuid);
            DROP TABLE ims.exceptional_job_closure_decisions, ims.exceptional_job_closure_requests;
            """);
    }

    internal static void ApplyOrdinaryGate(MigrationBuilder migrationBuilder, bool exceptionalEnabled, bool overrunEnabled = false)
    {
        var approval = exceptionalEnabled ? """
            NOT EXISTS (SELECT 1 FROM ims.exceptional_job_closure_decisions AS decision
                JOIN ims.exceptional_job_closure_requests AS request ON request.id = decision.request_id
                WHERE decision.approved AND decision.operation_receipt_id = NEW.operation_receipt_id AND request.job_id = NEW.job_id)
            AND
            """ : string.Empty;
        var overrun = overrunEnabled ? " OR (SELECT effective FROM ims.job_overrun_totals(requirement.id)) > 0" : string.Empty;
        migrationBuilder.Sql($$"""
            CREATE OR REPLACE FUNCTION ims.check_ordinary_closure_waste() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            BEGIN
                IF {{approval}} EXISTS (SELECT 1 FROM ims.job_requirements AS requirement WHERE requirement.job_id = NEW.job_id
                    AND (ims.effective_post_issue_waste(requirement.id) > 0{{overrun}}))
                THEN
                    RAISE EXCEPTION 'Recorded material dispositions require exceptional settlement before ordinary closure'
                        USING ERRCODE = '23514', CONSTRAINT = 'job_waste_settlement_required';
                END IF;
                RETURN NEW;
            END;
            $guard$;
            """);
    }
}