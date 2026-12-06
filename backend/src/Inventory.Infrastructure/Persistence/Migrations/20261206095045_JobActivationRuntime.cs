using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobActivationRuntime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "sign_off_reference",
                schema: "ims",
                table: "job_requirement_revisions",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_job_requirement_revisions_sign_off",
                schema: "ims",
                table: "job_requirement_revisions",
                sql: "sign_off_reference IS NULL OR (approved_by IS NOT NULL AND btrim(sign_off_reference) <> '')");

            migrationBuilder.Sql("""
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

                    -- Narrow runtime lifecycle guard: ims_runtime may only edit draft revisions or activate an unapproved draft.
                    -- Active BOM revisions, completion and cancellation remain closed until IMS-023/IMS-028.
                    IF current_user = 'ims_runtime' AND NOT (
                        (OLD.status = 'draft' AND NEW.status = 'draft'
                            AND OLD.original_approved_revision IS NULL AND OLD.current_approved_revision IS NULL
                            AND NEW.original_approved_revision IS NULL AND NEW.current_approved_revision IS NULL
                            AND NEW.current_requirement_revision = OLD.current_requirement_revision + 1)
                        OR (OLD.status = 'draft' AND NEW.status = 'active'
                            AND OLD.original_approved_revision IS NULL AND OLD.current_approved_revision IS NULL
                            AND NEW.current_requirement_revision = OLD.current_requirement_revision + 1
                            AND NEW.original_approved_revision = NEW.current_requirement_revision
                            AND NEW.current_approved_revision = NEW.current_requirement_revision)
                    ) THEN
                        RAISE EXCEPTION 'Runtime may only revise draft jobs or activate an unapproved draft job' USING ERRCODE = '23514';
                    END IF;

                    RETURN NEW;
                END;
                $ims_act_job$;

                CREATE OR REPLACE FUNCTION ims.check_job_revision_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_act_rev_claim$
                BEGIN
                    IF (NEW.revision = 1 AND (NEW.approved_by IS NOT NULL OR NEW.approved_at IS NOT NULL OR NEW.sign_off_reference IS NOT NULL))
                        OR NOT EXISTS (
                            SELECT 1 FROM control.operation_receipts AS receipt
                            WHERE receipt.id = NEW.operation_receipt_id
                                AND receipt.actor_id = NEW.created_by
                                AND receipt.committed_at IS NULL
                                AND receipt.created_at = NEW.created_at
                                AND (current_user <> 'ims_runtime'
                                    OR (NEW.revision = 1 AND receipt.action = 'CreateJobDraft')
                                    OR (NEW.revision > 1 AND receipt.action = 'SetDraftJobRequirement'
                                        AND NEW.approved_by IS NULL AND NEW.approved_at IS NULL AND NEW.sign_off_reference IS NULL
                                        AND EXISTS (
                                            SELECT 1 FROM ims.jobs AS job
                                            WHERE job.id = NEW.job_id AND job.status = 'draft'
                                                AND job.original_approved_revision IS NULL
                                                AND job.current_approved_revision IS NULL
                                                AND job.current_requirement_revision = NEW.revision - 1
                                        ))
                                    OR (NEW.revision > 1 AND receipt.action = 'ActivateJob'
                                        AND NEW.approved_by = NEW.created_by
                                        AND NEW.approved_at = NEW.created_at
                                        AND EXISTS (
                                            SELECT 1 FROM ims.jobs AS job
                                            WHERE job.id = NEW.job_id AND job.status = 'draft'
                                                AND job.original_approved_revision IS NULL
                                                AND job.current_approved_revision IS NULL
                                                AND job.current_requirement_revision = NEW.revision - 1
                                        )))
                        )
                    THEN
                        RAISE EXCEPTION 'A job revision requires its pending matching business operation and valid approval attribution' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_act_rev_claim$;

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
                                OR (NEW.kind = 'released' AND receipt.action IN ('ReleaseJobReservation', 'ReallocateJobStock'))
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
                $ims_act_event_claim$;

                CREATE OR REPLACE FUNCTION ims.require_valid_job_activation() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_act_valid$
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

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Activated job requires a committed operation receipt' USING ERRCODE = '23514';
                    END IF;

                    IF current_user = 'ims_runtime' AND receipt_action <> 'ActivateJob' THEN
                        RAISE EXCEPTION 'Runtime job activation requires the ActivateJob operation' USING ERRCODE = '23514';
                    END IF;

                    IF receipt_action = 'ActivateJob' THEN
                        IF NEW.current_requirement_revision <> OLD.current_requirement_revision + 1
                            OR NEW.original_approved_revision IS DISTINCT FROM NEW.current_requirement_revision
                            OR NEW.current_approved_revision IS DISTINCT FROM NEW.current_requirement_revision
                            OR revision_row.approved_by IS DISTINCT FROM NEW.updated_by
                            OR revision_row.approved_at IS DISTINCT FROM NEW.updated_at
                            OR revision_row.line_count <= 0
                            OR EXISTS (SELECT 1 FROM ims.stock_postings WHERE operation_receipt_id = revision_row.operation_receipt_id)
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
                            -- Q05-D2 automatic maximum initial allocation: any shortage at activation requires zero remaining free stock.
                            OR EXISTS (
                                SELECT 1
                                FROM ims.job_requirement_revision_lines AS approved_line
                                JOIN ims.job_requirements AS requirement ON requirement.id = approved_line.requirement_id
                                JOIN ims.stock_positions AS position ON position.material_id = requirement.material_id
                                LEFT JOIN LATERAL (
                                    SELECT coalesce(sum(event.quantity), 0) AS qty
                                    FROM ims.reservation_events AS event
                                    JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                                    WHERE event.operation_receipt_id = revision_row.operation_receipt_id
                                        AND event.kind = 'allocated'
                                        AND reservation.requirement_id = approved_line.requirement_id
                                ) AS allocated ON true
                                WHERE approved_line.job_id = NEW.id
                                    AND approved_line.revision = NEW.current_requirement_revision
                                    AND (allocated.qty > approved_line.required_quantity
                                        OR (allocated.qty < approved_line.required_quantity
                                            AND position.on_hand - position.reserved > 0))
                            )
                            OR (SELECT count(*) FROM ims.reservations WHERE job_id = NEW.id) <> (
                                SELECT count(*)
                                FROM ims.reservation_events AS event
                                JOIN ims.reservations AS reservation ON reservation.id = event.reservation_id
                                WHERE event.operation_receipt_id = revision_row.operation_receipt_id
                                    AND event.kind = 'allocated'
                                    AND reservation.job_id = NEW.id
                            )
                        THEN
                            RAISE EXCEPTION 'Job activation requires a complete exact approved BOM copy and maximum eligible initial allocations without physical movements' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $ims_act_valid$;

                GRANT UPDATE (status, original_approved_revision, current_approved_revision) ON TABLE ims.jobs TO ims_runtime;
                GRANT INSERT (approved_by, approved_at, sign_off_reference) ON TABLE ims.job_requirement_revisions TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $ims_act_down$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.job_requirement_revisions WHERE sign_off_reference IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM control.operation_receipts WHERE action = 'ActivateJob' AND committed_at IS NOT NULL)
                    THEN
                        RAISE EXCEPTION 'Export and review committed job activation history before rolling back runtime activation';
                    END IF;
                END;
                $ims_act_down$;

                REVOKE UPDATE (status, original_approved_revision, current_approved_revision) ON TABLE ims.jobs FROM ims_runtime;
                REVOKE INSERT (approved_by, approved_at, sign_off_reference) ON TABLE ims.job_requirement_revisions FROM ims_runtime;

                CREATE OR REPLACE FUNCTION ims.protect_job_identity() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_act_down_job$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        IF NEW.version <> 0 OR NEW.current_requirement_revision <> 1 OR NEW.status <> 'draft' THEN
                            RAISE EXCEPTION 'A new job must start with its first draft revision' USING ERRCODE = '23514';
                        END IF;
                    ELSIF ROW(NEW.id, NEW.external_reference, NEW.external_reference_key, NEW.title, NEW.created_by, NEW.created_at)
                        IS DISTINCT FROM ROW(OLD.id, OLD.external_reference, OLD.external_reference_key, OLD.title, OLD.created_by, OLD.created_at)
                        OR NEW.version <> OLD.version + 1
                        OR NEW.current_requirement_revision NOT BETWEEN OLD.current_requirement_revision AND OLD.current_requirement_revision + 1
                        OR (OLD.status = 'draft' AND NEW.status = 'draft' AND NEW.current_requirement_revision = OLD.current_requirement_revision)
                        OR (OLD.original_approved_revision IS NOT NULL AND NEW.original_approved_revision IS DISTINCT FROM OLD.original_approved_revision)
                        OR (OLD.current_approved_revision IS NOT NULL AND coalesce(NEW.current_approved_revision, 0) < OLD.current_approved_revision)
                    THEN
                        RAISE EXCEPTION 'Job identity, original approval and revision chronology are protected' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_act_down_job$;

                CREATE OR REPLACE FUNCTION ims.check_job_revision_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_act_down_rev$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts
                        WHERE id = NEW.operation_receipt_id AND actor_id = NEW.created_by AND committed_at IS NULL
                            AND created_at = NEW.created_at
                            AND (current_user <> 'ims_runtime' OR action = CASE WHEN NEW.revision = 1
                                THEN 'CreateJobDraft' ELSE 'SetDraftJobRequirement' END)
                    ) THEN
                        RAISE EXCEPTION 'A job revision requires its pending business operation' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_act_down_rev$;

                CREATE OR REPLACE FUNCTION ims.check_reservation_event_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_act_down_ev$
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
                $ims_act_down_ev$;

                CREATE OR REPLACE FUNCTION ims.require_valid_job_activation() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_act_down_valid$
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
                $ims_act_down_valid$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_job_requirement_revisions_sign_off",
                schema: "ims",
                table: "job_requirement_revisions");

            migrationBuilder.DropColumn(
                name: "sign_off_reference",
                schema: "ims",
                table: "job_requirement_revisions");
        }
    }
}
