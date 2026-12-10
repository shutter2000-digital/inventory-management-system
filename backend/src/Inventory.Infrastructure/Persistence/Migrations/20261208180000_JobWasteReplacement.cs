using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InventoryDbContext))]
[Migration("20261208180000_JobWasteReplacement")]
public sealed class JobWasteReplacement : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE ims.job_waste_replacement_requests (
                id uuid PRIMARY KEY,
                waste_id uuid NOT NULL REFERENCES ims.issue_dispositions(id),
                job_id uuid NOT NULL REFERENCES ims.jobs(id),
                requirement_id uuid NOT NULL,
                material_id uuid NOT NULL,
                base_unit_id uuid NOT NULL,
                quantity numeric NOT NULL CHECK (quantity > 0 AND quantity <= 999999999999.999999 AND scale(quantity) <= 6),
                approved_revision bigint NOT NULL,
                basis_token text NOT NULL CHECK (basis_token ~ '^[0-9a-f]{64}$'),
                stock_version bigint NOT NULL,
                physical_version bigint NOT NULL CHECK (physical_version >= 0 AND stock_version >= physical_version),
                reviewed_on_hand numeric NOT NULL,
                reviewed_reserved numeric NOT NULL CHECK (reviewed_reserved >= 0 AND reviewed_on_hand - reviewed_reserved >= quantity),
                requested_by uuid NOT NULL REFERENCES identity.users(id),
                requested_at timestamptz NOT NULL,
                reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
                operation_receipt_id uuid NOT NULL UNIQUE REFERENCES control.operation_receipts(id),
                FOREIGN KEY (job_id, approved_revision, requirement_id)
                    REFERENCES ims.job_requirement_revision_lines(job_id, revision, requirement_id),
                FOREIGN KEY (material_id, base_unit_id) REFERENCES ims.materials(id, base_unit_id)
            );
            CREATE INDEX ix_job_waste_replacement_source ON ims.job_waste_replacement_requests(waste_id);
            CREATE INDEX ix_job_waste_replacement_requirement ON ims.job_waste_replacement_requests(requirement_id);

            CREATE TABLE ims.job_waste_replacement_decisions (
                request_id uuid PRIMARY KEY REFERENCES ims.job_waste_replacement_requests(id),
                actor_id uuid NOT NULL REFERENCES identity.users(id),
                recorded_at timestamptz NOT NULL,
                reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
                posting_id uuid UNIQUE REFERENCES ims.stock_postings(id) DEFERRABLE INITIALLY DEFERRED,
                movement_id uuid UNIQUE REFERENCES ims.stock_movements(id) DEFERRABLE INITIALLY DEFERRED,
                operation_receipt_id uuid NOT NULL UNIQUE REFERENCES control.operation_receipts(id),
                CHECK ((posting_id IS NULL) = (movement_id IS NULL))
            );
            GRANT SELECT, INSERT ON ims.job_waste_replacement_requests, ims.job_waste_replacement_decisions TO ims_runtime;

            CREATE TRIGGER protect_replacement_request BEFORE UPDATE OR DELETE OR TRUNCATE ON ims.job_waste_replacement_requests
                FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_job_requirement_history();
            CREATE TRIGGER protect_replacement_decision BEFORE UPDATE OR DELETE OR TRUNCATE ON ims.job_waste_replacement_decisions
                FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_job_requirement_history();

            CREATE OR REPLACE FUNCTION ims.effective_net_issued(requirement uuid) RETURNS numeric
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $issued$
                SELECT coalesce(sum(-movement.quantity_delta), 0)
                FROM ims.stock_movements AS movement
                WHERE movement.requirement_id = requirement AND movement.kind IN ('issue', 'reusable_return')
                    AND NOT EXISTS (SELECT 1 FROM ims.job_waste_replacement_decisions WHERE movement_id = movement.id)
                    AND NOT EXISTS (
                        SELECT 1 FROM ims.issue_dispositions AS disposition
                        JOIN ims.job_waste_replacement_decisions AS decision ON decision.movement_id = disposition.issue_movement_id
                        WHERE disposition.return_movement_id = movement.id
                    );
            $issued$;

            CREATE FUNCTION ims.ordinary_job_gross_issued(requirement uuid) RETURNS numeric
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $gross$
                SELECT coalesce(sum(-movement.quantity_delta), 0)
                FROM ims.stock_movements AS movement
                WHERE movement.requirement_id = requirement AND movement.kind = 'issue'
                    AND NOT EXISTS (SELECT 1 FROM ims.job_waste_replacement_decisions WHERE movement_id = movement.id);
            $gross$;

            CREATE FUNCTION ims.job_waste_replacement_totals(requirement uuid, waste uuid)
            RETURNS TABLE (used numeric, effective numeric)
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $totals$
                SELECT coalesce(sum(request.quantity) FILTER (WHERE request.waste_id = waste), 0),
                    coalesce(sum(request.quantity - coalesce(returns.quantity, 0)), 0)
                FROM ims.job_waste_replacement_requests AS request
                JOIN ims.job_waste_replacement_decisions AS decision ON decision.request_id = request.id AND decision.movement_id IS NOT NULL
                LEFT JOIN LATERAL (
                    SELECT sum(disposition.quantity_delta) AS quantity FROM ims.issue_dispositions AS disposition
                    WHERE disposition.issue_movement_id = decision.movement_id AND disposition.kind = 'reusable_return'
                ) AS returns ON true
                WHERE request.requirement_id = requirement;
            $totals$;

            CREATE FUNCTION ims.job_waste_replacement_basis(job_key uuid, waste_key uuid)
            RETURNS TABLE (waste_id uuid, job_id uuid, requirement_id uuid, material_id uuid, base_unit_id uuid, quantity_precision smallint,
                job_version bigint, original_revision bigint, approved_revision bigint, requirement_version bigint,
                approved numeric, ordinary_issued numeric, reserved_for_requirement numeric, waste_quantity numeric,
                waste_used numeric, total_waste numeric, effective_replacements numeric, stock_version bigint,
                physical_version bigint, on_hand numeric, reserved numeric, eligible boolean)
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $basis$
                SELECT waste.id, job.id, basis.requirement_id, basis.material_id, basis.base_unit_id, basis.quantity_precision,
                    job.version, job.original_approved_revision, job.current_approved_revision, basis.requirement_version,
                    basis.approved_quantity, basis.effective_net_issued, basis.outstanding_reserved, waste.quantity_delta,
                    totals.used, ims.effective_post_issue_waste(basis.requirement_id), totals.effective,
                    position.version, position.physical_version, position.on_hand, position.reserved,
                    job.status = 'active' AND material.is_active AND position.opening_established
                        AND material.base_unit_id = original.base_unit_id
                        AND EXISTS (SELECT 1 FROM ims.opening_establishments AS opening WHERE opening.material_id = material.id)
                FROM ims.issue_dispositions AS waste
                JOIN ims.stock_movements AS original ON original.id = waste.issue_movement_id AND original.kind = 'issue'
                JOIN ims.stock_postings AS issue ON issue.id = original.posting_id
                JOIN control.operation_receipts AS issue_receipt ON issue_receipt.id = issue.operation_receipt_id
                    AND issue_receipt.action = 'PostStockIssue' AND issue_receipt.committed_at IS NOT NULL
                JOIN control.operation_receipts AS waste_receipt ON waste_receipt.id = waste.operation_receipt_id
                    AND waste_receipt.action = 'ApprovePostIssueWasteRequest' AND waste_receipt.committed_at IS NOT NULL
                JOIN ims.job_requirements AS requirement ON requirement.id = original.requirement_id
                JOIN ims.jobs AS job ON job.id = requirement.job_id AND job.id = job_key
                CROSS JOIN LATERAL ims.job_material_commitments(job.id, job.original_approved_revision, job.current_approved_revision) AS basis
                CROSS JOIN LATERAL ims.job_waste_replacement_totals(requirement.id, waste.id) AS totals
                JOIN ims.materials AS material ON material.id = basis.material_id
                JOIN ims.stock_positions AS position ON position.material_id = material.id
                WHERE waste.id = waste_key AND waste.kind = 'post_issue_waste' AND basis.requirement_id = requirement.id
                    AND basis.approved_quantity IS NOT NULL;
            $basis$;

            REVOKE ALL ON FUNCTION ims.ordinary_job_gross_issued(uuid), ims.job_waste_replacement_totals(uuid,uuid),
                ims.job_waste_replacement_basis(uuid,uuid) FROM PUBLIC;
            GRANT EXECUTE ON FUNCTION ims.ordinary_job_gross_issued(uuid), ims.job_waste_replacement_totals(uuid,uuid),
                ims.job_waste_replacement_basis(uuid,uuid) TO ims_runtime;

            CREATE FUNCTION ims.require_job_waste_replacement_basis(request ims.job_waste_replacement_requests) RETURNS void
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            BEGIN
                PERFORM 1 FROM ims.jobs WHERE id = request.job_id FOR NO KEY UPDATE;
                PERFORM 1 FROM ims.stock_positions WHERE material_id = request.material_id FOR NO KEY UPDATE;
                IF NOT EXISTS (
                    SELECT 1 FROM ims.job_waste_replacement_basis(request.job_id, request.waste_id) AS basis
                    WHERE basis.eligible AND basis.requirement_id = request.requirement_id
                        AND basis.material_id = request.material_id AND basis.base_unit_id = request.base_unit_id
                        AND basis.approved_revision = request.approved_revision
                        AND basis.stock_version = request.stock_version AND basis.physical_version = request.physical_version
                        AND basis.on_hand = request.reviewed_on_hand AND basis.reserved = request.reviewed_reserved
                        AND basis.approved = basis.ordinary_issued AND basis.reserved_for_requirement = 0
                        AND scale(request.quantity) <= basis.quantity_precision
                        AND request.quantity <= basis.waste_quantity - basis.waste_used
                        AND request.quantity <= basis.approved - (basis.ordinary_issued + basis.effective_replacements - basis.total_waste)
                ) THEN
                    RAISE EXCEPTION 'A replacement requires current eligible unused waste and stock' USING ERRCODE = '23514';
                END IF;
            END;
            $guard$;

            CREATE FUNCTION ims.check_job_waste_replacement_request() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts WHERE id = NEW.operation_receipt_id
                        AND actor_id = NEW.requested_by AND created_at = NEW.requested_at AND committed_at IS NULL
                        AND action = 'CreateJobWasteReplacement'
                ) THEN
                    RAISE EXCEPTION 'A replacement request requires a pending submission receipt' USING ERRCODE = '23514';
                END IF;
                PERFORM ims.require_job_waste_replacement_basis(NEW);
                RETURN NEW;
            END;
            $guard$;
            CREATE TRIGGER check_replacement_request BEFORE INSERT ON ims.job_waste_replacement_requests
                FOR EACH ROW EXECUTE FUNCTION ims.check_job_waste_replacement_request();

            CREATE FUNCTION ims.check_job_waste_replacement_decision() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            DECLARE request ims.job_waste_replacement_requests%ROWTYPE;
            BEGIN
                SELECT * INTO request FROM ims.job_waste_replacement_requests WHERE id = NEW.request_id;
                IF request.id IS NULL OR NEW.actor_id = request.requested_by OR NEW.recorded_at < request.requested_at
                    OR NOT ims.stock_control_has_appointment(NEW.actor_id, 'controls.director.decide')
                    OR (
                        SELECT count(DISTINCT capability.permission_key)
                        FROM identity.user_roles AS member
                        JOIN identity.role_permissions AS capability ON capability.role_id = member.role_id
                        WHERE member.user_id = NEW.actor_id AND capability.permission_key IN ('jobs.read', 'jobs.exception.approve')
                    ) <> 2
                    OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts WHERE id = NEW.operation_receipt_id
                            AND actor_id = NEW.actor_id AND created_at = NEW.recorded_at AND committed_at IS NULL
                            AND action = CASE WHEN NEW.posting_id IS NULL THEN 'RejectJobWasteReplacement' ELSE 'ApproveJobWasteReplacement' END
                    ) THEN
                    RAISE EXCEPTION 'Replacement requires an independent decision and pending receipt' USING ERRCODE = '23514';
                END IF;
                IF NEW.posting_id IS NOT NULL THEN
                    PERFORM ims.require_job_waste_replacement_basis(request);
                END IF;
                RETURN NEW;
            END;
            $guard$;
            CREATE TRIGGER check_replacement_decision BEFORE INSERT ON ims.job_waste_replacement_decisions
                FOR EACH ROW EXECUTE FUNCTION ims.check_job_waste_replacement_decision();

            CREATE FUNCTION ims.require_job_waste_replacement_effect() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $effect$
            BEGIN
                IF EXISTS (SELECT 1 FROM control.operation_receipts
                    WHERE id = NEW.operation_receipt_id AND action = 'ApproveJobWasteReplacement')
                    AND NOT EXISTS (
                        SELECT 1 FROM ims.job_waste_replacement_decisions AS decision
                        JOIN ims.job_waste_replacement_requests AS req ON req.id = decision.request_id
                        JOIN ims.stock_movements AS movement ON movement.id = decision.movement_id AND movement.posting_id = NEW.id
                        JOIN ims.stock_positions AS position ON position.material_id = req.material_id
                        WHERE decision.posting_id = NEW.id AND decision.actor_id = NEW.actor_id
                            AND decision.operation_receipt_id = NEW.operation_receipt_id AND decision.recorded_at = NEW.recorded_at
                            AND NEW.kind = 'issue' AND movement.kind = 'issue' AND movement.issue_source = 'unreserved_job'
                            AND movement.requirement_id = req.requirement_id AND movement.material_id = req.material_id
                            AND movement.base_unit_id = req.base_unit_id AND movement.quantity_delta = -req.quantity
                            AND movement.line_no = 1 AND movement.position_physical_version = req.physical_version + 1
                            AND position.physical_version = req.physical_version + 1 AND position.version = req.stock_version + 1
                            AND position.on_hand = req.reviewed_on_hand - req.quantity AND position.reserved = req.reviewed_reserved
                            AND (SELECT count(*) FROM ims.stock_movements WHERE posting_id = NEW.id) = 1
                    ) THEN
                    RAISE EXCEPTION 'A replacement posting requires its exact single approved issue' USING ERRCODE = '23514';
                END IF;
                RETURN NULL;
            END;
            $effect$;
            CREATE CONSTRAINT TRIGGER require_job_waste_replacement_effect AFTER INSERT ON ims.stock_postings
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_job_waste_replacement_effect();

            CREATE FUNCTION ims.require_job_waste_replacement_receipt() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $effect$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts AS receipt
                    WHERE receipt.id = NEW.operation_receipt_id AND receipt.committed_at IS NOT NULL
                        AND receipt.result_metadata->>'targetId' = NEW.request_id::text
                        AND (NEW.posting_id IS NULL OR EXISTS (
                            SELECT 1 FROM ims.stock_postings AS posting WHERE posting.id = NEW.posting_id
                                AND posting.operation_receipt_id = NEW.operation_receipt_id
                        ))
                ) THEN
                    RAISE EXCEPTION 'A replacement decision requires its matching audit and committed receipt' USING ERRCODE = '23514';
                END IF;
                RETURN NULL;
            END;
            $effect$;
            CREATE CONSTRAINT TRIGGER require_job_waste_replacement_receipt AFTER INSERT ON ims.job_waste_replacement_decisions
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_job_waste_replacement_receipt();
            """);
    }

    internal static void ApplyIssueGuards(MigrationBuilder migrationBuilder, bool overrunEnabled)
    {
        var excludeOverrun = overrunEnabled ? " AND request.waste_id IS NOT NULL" : string.Empty;
        var noOverrun = overrunEnabled ? " AND ims.job_overrun_used(basis.requirement_id) = 0" : string.Empty;
        var overrunBasis = overrunEnabled ? """
            IF request.waste_id IS NULL THEN
                IF NOT EXISTS (
                    SELECT 1 FROM ims.job_exception_stock_basis(request.job_id, request.requirement_id, true) AS basis
                    WHERE basis.eligible AND basis.material_id = request.material_id AND basis.base_unit_id = request.base_unit_id
                        AND basis.approved_revision = request.approved_revision AND basis.stock_version = request.stock_version
                        AND basis.physical_version = request.physical_version AND basis.on_hand = request.reviewed_on_hand
                        AND basis.reserved = request.reviewed_reserved AND basis.approved = basis.ordinary_issued
                        AND basis.reserved_for_requirement = 0 AND scale(request.quantity) <= basis.quantity_precision
                        AND request.quantity <= basis.on_hand - basis.reserved
                ) THEN
                    RAISE EXCEPTION 'An overrun requires fulfilled ordinary demand and reviewed free stock' USING ERRCODE = '23514';
                END IF;
                RETURN;
            END IF;
            """ : string.Empty;
        var create = overrunEnabled ? "CASE WHEN NEW.waste_id IS NULL THEN 'CreateJobOverrun' ELSE 'CreateJobWasteReplacement' END"
            : "'CreateJobWasteReplacement'";
        var requester = overrunEnabled ? """
             OR (NEW.waste_id IS NULL AND (
                    SELECT count(DISTINCT capability.permission_key)
                    FROM identity.user_roles AS member
                    JOIN identity.role_permissions AS capability ON capability.role_id = member.role_id
                    WHERE member.user_id = NEW.requested_by AND capability.permission_key IN ('jobs.read', 'jobs.exception.request')
                ) <> 2)
            """ : string.Empty;
        const string existing = "CASE WHEN NEW.posting_id IS NULL THEN 'RejectJobWasteReplacement' ELSE 'ApproveJobWasteReplacement' END";
        var decision = overrunEnabled ? $"""
            CASE WHEN request.waste_id IS NULL THEN
                CASE WHEN NEW.posting_id IS NULL THEN 'RejectJobOverrun' ELSE 'ApproveJobOverrun' END
            ELSE {existing} END
            """ : existing;
        var approvals = overrunEnabled ? "'ApproveJobWasteReplacement', 'ApproveJobOverrun'" : "'ApproveJobWasteReplacement'";

        migrationBuilder.Sql($$"""
            CREATE OR REPLACE FUNCTION ims.job_waste_replacement_totals(requirement uuid, waste uuid)
            RETURNS TABLE (used numeric, effective numeric)
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $totals$
                SELECT coalesce(sum(request.quantity) FILTER (WHERE request.waste_id = waste), 0),
                    coalesce(sum(request.quantity - coalesce(returns.quantity, 0)), 0)
                FROM ims.job_waste_replacement_requests AS request
                JOIN ims.job_waste_replacement_decisions AS decision ON decision.request_id = request.id AND decision.movement_id IS NOT NULL
                LEFT JOIN LATERAL (
                    SELECT sum(disposition.quantity_delta) AS quantity FROM ims.issue_dispositions AS disposition
                    WHERE disposition.issue_movement_id = decision.movement_id AND disposition.kind = 'reusable_return'
                ) AS returns ON true
                WHERE request.requirement_id = requirement{{excludeOverrun}};
            $totals$;

            CREATE OR REPLACE FUNCTION ims.require_job_waste_replacement_basis(request ims.job_waste_replacement_requests) RETURNS void
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            BEGIN
                PERFORM 1 FROM ims.jobs WHERE id = request.job_id FOR NO KEY UPDATE;
                PERFORM 1 FROM ims.stock_positions WHERE material_id = request.material_id FOR NO KEY UPDATE;
                {{overrunBasis}}
                IF NOT EXISTS (
                    SELECT 1 FROM ims.job_waste_replacement_basis(request.job_id, request.waste_id) AS basis
                    WHERE basis.eligible{{noOverrun}} AND basis.requirement_id = request.requirement_id
                        AND basis.material_id = request.material_id AND basis.base_unit_id = request.base_unit_id
                        AND basis.approved_revision = request.approved_revision
                        AND basis.stock_version = request.stock_version AND basis.physical_version = request.physical_version
                        AND basis.on_hand = request.reviewed_on_hand AND basis.reserved = request.reviewed_reserved
                        AND basis.approved = basis.ordinary_issued AND basis.reserved_for_requirement = 0
                        AND scale(request.quantity) <= basis.quantity_precision
                        AND request.quantity <= basis.waste_quantity - basis.waste_used
                        AND request.quantity <= basis.approved - (basis.ordinary_issued + basis.effective_replacements - basis.total_waste)
                ) THEN
                    RAISE EXCEPTION 'A replacement requires current eligible unused waste and stock' USING ERRCODE = '23514';
                END IF;
            END;
            $guard$;

            CREATE OR REPLACE FUNCTION ims.check_job_waste_replacement_request() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts WHERE id = NEW.operation_receipt_id
                        AND actor_id = NEW.requested_by AND created_at = NEW.requested_at AND committed_at IS NULL
                        AND action = ({{create}})
                ){{requester}} THEN
                    RAISE EXCEPTION 'A replacement request requires a pending submission receipt' USING ERRCODE = '23514';
                END IF;
                PERFORM ims.require_job_waste_replacement_basis(NEW);
                RETURN NEW;
            END;
            $guard$;

            CREATE OR REPLACE FUNCTION ims.check_job_waste_replacement_decision() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            DECLARE request ims.job_waste_replacement_requests%ROWTYPE;
            BEGIN
                SELECT * INTO request FROM ims.job_waste_replacement_requests WHERE id = NEW.request_id;
                IF request.id IS NULL OR NEW.actor_id = request.requested_by OR NEW.recorded_at < request.requested_at
                    OR NOT ims.stock_control_has_appointment(NEW.actor_id, 'controls.director.decide')
                    OR (
                        SELECT count(DISTINCT capability.permission_key)
                        FROM identity.user_roles AS member
                        JOIN identity.role_permissions AS capability ON capability.role_id = member.role_id
                        WHERE member.user_id = NEW.actor_id AND capability.permission_key IN ('jobs.read', 'jobs.exception.approve')
                    ) <> 2
                    OR NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts WHERE id = NEW.operation_receipt_id
                            AND actor_id = NEW.actor_id AND created_at = NEW.recorded_at AND committed_at IS NULL
                            AND action = ({{decision}})
                    ) THEN
                    RAISE EXCEPTION 'Replacement requires an independent decision and pending receipt' USING ERRCODE = '23514';
                END IF;
                IF NEW.posting_id IS NOT NULL THEN
                    PERFORM ims.require_job_waste_replacement_basis(request);
                END IF;
                RETURN NEW;
            END;
            $guard$;

            CREATE OR REPLACE FUNCTION ims.require_job_waste_replacement_effect() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $effect$
            BEGIN
                IF EXISTS (SELECT 1 FROM control.operation_receipts
                    WHERE id = NEW.operation_receipt_id AND action IN ({{approvals}}))
                    AND NOT EXISTS (
                        SELECT 1 FROM ims.job_waste_replacement_decisions AS decision
                        JOIN ims.job_waste_replacement_requests AS req ON req.id = decision.request_id
                        JOIN ims.stock_movements AS movement ON movement.id = decision.movement_id AND movement.posting_id = NEW.id
                        JOIN ims.stock_positions AS position ON position.material_id = req.material_id
                        WHERE decision.posting_id = NEW.id AND decision.actor_id = NEW.actor_id
                            AND decision.operation_receipt_id = NEW.operation_receipt_id AND decision.recorded_at = NEW.recorded_at
                            AND NEW.kind = 'issue' AND movement.kind = 'issue' AND movement.issue_source = 'unreserved_job'
                            AND movement.requirement_id = req.requirement_id AND movement.material_id = req.material_id
                            AND movement.base_unit_id = req.base_unit_id AND movement.quantity_delta = -req.quantity
                            AND movement.line_no = 1 AND movement.position_physical_version = req.physical_version + 1
                            AND position.physical_version = req.physical_version + 1 AND position.version = req.stock_version + 1
                            AND position.on_hand = req.reviewed_on_hand - req.quantity AND position.reserved = req.reviewed_reserved
                            AND (SELECT count(*) FROM ims.stock_movements WHERE posting_id = NEW.id) = 1
                    ) THEN
                    RAISE EXCEPTION 'A replacement posting requires its exact single approved issue' USING ERRCODE = '23514';
                END IF;
                RETURN NULL;
            END;
            $effect$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (SELECT 1 FROM ims.job_waste_replacement_requests)
                    OR EXISTS (SELECT 1 FROM control.operation_receipts
                        WHERE action IN ('CreateJobWasteReplacement', 'ApproveJobWasteReplacement', 'RejectJobWasteReplacement')) THEN
                    RAISE EXCEPTION 'Cannot remove recorded replacement evidence';
                END IF;
            END;
            $guard$;
            DROP TRIGGER require_job_waste_replacement_effect ON ims.stock_postings;
            DROP FUNCTION ims.require_job_waste_replacement_effect();
            DROP TABLE ims.job_waste_replacement_decisions;
            DROP FUNCTION ims.require_job_waste_replacement_basis(ims.job_waste_replacement_requests);
            DROP TABLE ims.job_waste_replacement_requests;
            DROP FUNCTION ims.check_job_waste_replacement_request(), ims.check_job_waste_replacement_decision(),
                ims.require_job_waste_replacement_receipt(), ims.job_waste_replacement_basis(uuid,uuid),
                ims.job_waste_replacement_totals(uuid,uuid), ims.ordinary_job_gross_issued(uuid);
            CREATE OR REPLACE FUNCTION ims.effective_net_issued(requirement uuid) RETURNS numeric
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $issued$
                SELECT coalesce(sum(-movement.quantity_delta), 0)
                FROM ims.stock_movements AS movement
                WHERE movement.requirement_id = requirement AND movement.kind IN ('issue', 'reusable_return');
            $issued$;
            """);
    }
}