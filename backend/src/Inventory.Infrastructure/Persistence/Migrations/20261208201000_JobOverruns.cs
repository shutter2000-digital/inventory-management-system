using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InventoryDbContext))]
[Migration("20261208201000_JobOverruns")]
public sealed class JobOverruns : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- An approved waste source identifies a replacement. Requests without that source are exact overruns.
            ALTER TABLE ims.job_waste_replacement_requests ALTER COLUMN waste_id DROP NOT NULL;

            CREATE FUNCTION ims.job_overrun_totals(requirement uuid)
            RETURNS TABLE (used numeric, effective numeric)
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $totals$
                SELECT coalesce(sum(request.quantity), 0),
                    coalesce(sum(request.quantity - coalesce(returns.quantity, 0)), 0)
                FROM ims.job_waste_replacement_requests AS request
                JOIN ims.job_waste_replacement_decisions AS decision ON decision.request_id = request.id AND decision.movement_id IS NOT NULL
                LEFT JOIN LATERAL (
                    SELECT sum(disposition.quantity_delta) AS quantity FROM ims.issue_dispositions AS disposition
                    WHERE disposition.issue_movement_id = decision.movement_id AND disposition.kind = 'reusable_return'
                ) AS returns ON true
                WHERE request.requirement_id = requirement AND request.waste_id IS NULL;
            $totals$;

            CREATE FUNCTION ims.job_overrun_used(requirement uuid) RETURNS numeric
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $used$
                SELECT used FROM ims.job_overrun_totals(requirement);
            $used$;

            CREATE OR REPLACE FUNCTION ims.exceptional_job_issue_totals(requirement uuid)
            RETURNS TABLE (effective numeric, effective_overrun numeric)
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $totals$
                SELECT replacement.effective, overrun.effective
                FROM ims.job_waste_replacement_totals(requirement, NULL) AS replacement
                CROSS JOIN ims.job_overrun_totals(requirement) AS overrun;
            $totals$;

            CREATE FUNCTION ims.job_exception_stock_basis(job_key uuid, source_key uuid, overrun boolean)
            RETURNS TABLE (waste_id uuid, job_id uuid, requirement_id uuid, material_id uuid, base_unit_id uuid, quantity_precision smallint,
                job_version bigint, original_revision bigint, approved_revision bigint, requirement_version bigint,
                approved numeric, ordinary_issued numeric, reserved_for_requirement numeric, waste_quantity numeric,
                waste_used numeric, total_waste numeric, effective_replacements numeric, stock_version bigint,
                physical_version bigint, on_hand numeric, reserved numeric, eligible boolean, effective_overrun numeric, overrun_executed numeric)
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $basis$
                SELECT basis.waste_id, basis.job_id, basis.requirement_id, basis.material_id, basis.base_unit_id, basis.quantity_precision,
                    basis.job_version, basis.original_revision, basis.approved_revision, basis.requirement_version,
                    basis.approved, basis.ordinary_issued, basis.reserved_for_requirement, basis.waste_quantity, basis.waste_used,
                    basis.total_waste, basis.effective_replacements, basis.stock_version, basis.physical_version, basis.on_hand, basis.reserved,
                    basis.eligible AND ims.job_overrun_used(basis.requirement_id) = 0, 0::numeric, 0::numeric
                FROM ims.job_waste_replacement_basis(job_key, source_key) AS basis
                WHERE NOT overrun
                UNION ALL
                SELECT NULL::uuid, job.id, basis.requirement_id, basis.material_id, basis.base_unit_id, basis.quantity_precision,
                    job.version, job.original_approved_revision, job.current_approved_revision, basis.requirement_version,
                    basis.approved_quantity, basis.effective_net_issued, basis.outstanding_reserved, 0::numeric, 0::numeric,
                    ims.effective_post_issue_waste(basis.requirement_id), replacement.effective, position.version, position.physical_version,
                    position.on_hand, position.reserved,
                    job.status = 'active' AND material.is_active AND position.opening_established AND material.base_unit_id = basis.base_unit_id
                        AND EXISTS (SELECT 1 FROM ims.opening_establishments AS opening WHERE opening.material_id = material.id)
                        AND ims.effective_post_issue_waste(basis.requirement_id) = 0
                        AND NOT EXISTS (
                            SELECT 1 FROM ims.job_waste_replacement_requests AS request
                            JOIN ims.job_waste_replacement_decisions AS decision ON decision.request_id = request.id
                            WHERE request.requirement_id = basis.requirement_id AND request.waste_id IS NOT NULL AND decision.movement_id IS NOT NULL
                        ), totals.effective, totals.used
                FROM ims.jobs AS job
                CROSS JOIN LATERAL ims.job_material_commitments(job.id, job.original_approved_revision, job.current_approved_revision) AS basis
                CROSS JOIN LATERAL ims.job_overrun_totals(basis.requirement_id) AS totals
                CROSS JOIN LATERAL ims.job_waste_replacement_totals(basis.requirement_id, NULL) AS replacement
                JOIN ims.materials AS material ON material.id = basis.material_id
                JOIN ims.stock_positions AS position ON position.material_id = material.id
                WHERE overrun AND job.id = job_key AND basis.requirement_id = source_key AND basis.approved_quantity IS NOT NULL;
            $basis$;

            REVOKE ALL ON FUNCTION ims.job_overrun_totals(uuid), ims.job_overrun_used(uuid),
                ims.job_exception_stock_basis(uuid,uuid,boolean), ims.exceptional_job_issue_totals(uuid) FROM PUBLIC;
            GRANT EXECUTE ON FUNCTION ims.job_overrun_totals(uuid), ims.job_overrun_used(uuid),
                ims.job_exception_stock_basis(uuid,uuid,boolean), ims.exceptional_job_issue_totals(uuid) TO ims_runtime;

            CREATE FUNCTION ims.check_reduction_without_overrun() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
            DECLARE requirement uuid;
            BEGIN
                PERFORM 1 FROM ims.jobs WHERE id = NEW.job_id FOR NO KEY UPDATE;
                IF TG_TABLE_NAME = 'job_requirement_reduction_requests' THEN
                    requirement := NEW.requirement_id;
                ELSIF NEW.approved_revision IS NOT NULL THEN
                    SELECT requirement_id INTO requirement FROM ims.job_requirement_reduction_requests WHERE id = NEW.request_id;
                END IF;
                IF requirement IS NOT NULL AND ims.job_overrun_used(requirement) > 0 THEN
                    RAISE EXCEPTION 'The requirement has previously issued overrun material' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $guard$;
            CREATE TRIGGER a_check_reduction_without_overrun BEFORE INSERT ON ims.job_requirement_reduction_requests
                FOR EACH ROW EXECUTE FUNCTION ims.check_reduction_without_overrun();
            CREATE TRIGGER a_check_reduction_without_overrun BEFORE INSERT ON ims.job_requirement_reduction_decisions
                FOR EACH ROW EXECUTE FUNCTION ims.check_reduction_without_overrun();
            """);
        JobWasteReplacement.ApplyIssueGuards(migrationBuilder, overrunEnabled: true);
        ExceptionalJobClosures.ApplyOrdinaryGate(migrationBuilder, exceptionalEnabled: true, overrunEnabled: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (SELECT 1 FROM ims.job_waste_replacement_requests WHERE waste_id IS NULL) THEN
                    RAISE EXCEPTION 'Cannot remove recorded job overrun evidence';
                END IF;
            END;
            $guard$;
            """);
        ExceptionalJobClosures.ApplyOrdinaryGate(migrationBuilder, exceptionalEnabled: true);
        JobWasteReplacement.ApplyIssueGuards(migrationBuilder, overrunEnabled: false);
        migrationBuilder.Sql("""
            DROP TRIGGER a_check_reduction_without_overrun ON ims.job_requirement_reduction_requests;
            DROP TRIGGER a_check_reduction_without_overrun ON ims.job_requirement_reduction_decisions;
            DROP FUNCTION ims.check_reduction_without_overrun(), ims.job_exception_stock_basis(uuid,uuid,boolean);
            CREATE OR REPLACE FUNCTION ims.exceptional_job_issue_totals(requirement uuid)
            RETURNS TABLE (effective numeric, effective_overrun numeric)
            LANGUAGE sql STABLE SET search_path = pg_catalog AS $totals$
                SELECT totals.effective, 0::numeric FROM ims.job_waste_replacement_totals(requirement, NULL) AS totals;
            $totals$;
            DROP FUNCTION ims.job_overrun_used(uuid), ims.job_overrun_totals(uuid);
            ALTER TABLE ims.job_waste_replacement_requests ALTER COLUMN waste_id SET NOT NULL;
            """);
    }
}