namespace Inventory.Infrastructure.Persistence.Migrations;

public partial class ControlledStockDispositions
{
    private const string EffectGuards = """
        CREATE FUNCTION ims.check_write_off_posting() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM control.operation_receipts AS receipt
                JOIN ims.stock_write_off_requests AS request ON request.id = NEW.write_off_request_id
                WHERE receipt.id = NEW.operation_receipt_id AND receipt.action = 'ApproveInStockWriteOffRequest'
                    AND receipt.actor_id = NEW.actor_id AND receipt.created_at = NEW.recorded_at
                    AND receipt.committed_at IS NULL AND request.requested_by <> NEW.actor_id
            ) THEN
                RAISE EXCEPTION 'An in-stock waste posting requires a bound write-off and its pending approval'
                    USING ERRCODE = '23514', CONSTRAINT = 'write_off_posting_claim';
            END IF;
            RETURN NEW;
        END;
        $guard$;
        CREATE TRIGGER check_write_off_posting BEFORE INSERT ON ims.stock_postings
            FOR EACH ROW WHEN (NEW.kind = 'in_stock_waste') EXECUTE FUNCTION ims.check_write_off_posting();

        CREATE FUNCTION ims.check_write_off_movement() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM ims.stock_postings AS posting
                JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
                JOIN ims.stock_write_off_requests AS request ON request.id = posting.write_off_request_id
                WHERE posting.id = NEW.posting_id AND posting.kind = 'in_stock_waste' AND receipt.committed_at IS NULL
                    AND NEW.line_no = 1 AND NEW.material_id = request.material_id AND NEW.base_unit_id = request.base_unit_id
                    AND NEW.quantity_delta = -request.quantity AND NEW.position_physical_version = request.physical_version + 1
            ) THEN
                RAISE EXCEPTION 'A write-off permits only the exact single negative movement'
                    USING ERRCODE = '23514', CONSTRAINT = 'write_off_movement';
            END IF;
            RETURN NEW;
        END;
        $guard$;
        CREATE TRIGGER check_write_off_movement BEFORE INSERT ON ims.stock_movements
            FOR EACH ROW WHEN (NEW.kind = 'in_stock_waste') EXECUTE FUNCTION ims.check_write_off_movement();

        CREATE FUNCTION ims.require_write_off_effect() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM ims.stock_write_off_requests AS request
                JOIN ims.stock_write_off_decisions AS decision ON decision.request_id = request.id
                JOIN ims.stock_movements AS movement ON movement.posting_id = NEW.id
                JOIN ims.stock_positions AS position ON position.material_id = request.material_id
                JOIN control.operation_receipts AS receipt ON receipt.id = decision.operation_receipt_id
                WHERE request.id = NEW.write_off_request_id AND request.status = 'posted' AND decision.outcome = 'posted'
                    AND NEW.actor_id = decision.decided_by AND NEW.recorded_at = decision.decided_at
                    AND NEW.operation_receipt_id = decision.operation_receipt_id AND receipt.committed_at IS NOT NULL
                    AND movement.line_no = 1 AND movement.material_id = request.material_id AND movement.base_unit_id = request.base_unit_id
                    AND movement.quantity_delta = -request.quantity AND movement.position_physical_version = request.physical_version + 1
                    AND position.on_hand = request.reviewed_on_hand - request.quantity AND position.reserved = request.reviewed_reserved
                    AND position.version = request.stock_version + 1 AND position.physical_version = request.physical_version + 1
                    AND receipt.result_metadata->'resultReferences' @> jsonb_build_array(
                        jsonb_build_object('type', 'stock_posting', 'id', NEW.id),
                        jsonb_build_object('type', 'stock_movement', 'id', movement.id))
            ) THEN
                RAISE EXCEPTION 'The write-off posting must match its approved quantity, receipt and stock projection'
                    USING ERRCODE = '23514', CONSTRAINT = 'write_off_effect';
            END IF;
            RETURN NULL;
        END;
        $guard$;
        CREATE CONSTRAINT TRIGGER require_write_off_effect AFTER INSERT ON ims.stock_postings
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.kind = 'in_stock_waste') EXECUTE FUNCTION ims.require_write_off_effect();

        -- Keep the reusable-return source, movement, audit and receipt guards.
        DROP TRIGGER check_issue_disposition_claim ON ims.issue_dispositions;
        DROP TRIGGER require_issue_disposition ON ims.issue_dispositions;
        CREATE TRIGGER check_issue_disposition_claim BEFORE INSERT ON ims.issue_dispositions
            FOR EACH ROW WHEN (NEW.kind = 'reusable_return') EXECUTE FUNCTION ims.check_issue_disposition_claim();
        CREATE CONSTRAINT TRIGGER require_issue_disposition AFTER INSERT ON ims.issue_dispositions
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.kind = 'reusable_return') EXECUTE FUNCTION ims.require_issue_disposition();

        CREATE FUNCTION ims.check_post_issue_waste_claim() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        DECLARE
            request ims.post_issue_waste_requests%ROWTYPE;
            current_job ims.jobs%ROWTYPE;
        BEGIN
            SELECT * INTO request FROM ims.post_issue_waste_requests WHERE id = NEW.waste_request_id;
            IF NOT FOUND THEN
                RAISE EXCEPTION 'Post-issue waste requires a bound request'
                    USING ERRCODE = '23514', CONSTRAINT = 'post_issue_waste_claim';
            END IF;

            -- Share the job-then-position gates with returns, approval, and ordinary closure.
            SELECT * INTO current_job FROM ims.jobs WHERE id = request.job_id FOR NO KEY UPDATE;
            PERFORM 1 FROM ims.stock_positions WHERE material_id = request.material_id FOR NO KEY UPDATE;
            IF current_job.status <> 'active' OR current_job.version <> request.job_version
                OR NEW.issue_movement_id <> request.issue_movement_id OR NEW.quantity_delta <> request.quantity
                OR NEW.event_no <> 1 OR NEW.effective_date <> (NEW.recorded_at AT TIME ZONE 'Asia/Colombo')::date
                OR NOT EXISTS (
                    SELECT 1 FROM ims.stock_control_issue_totals(request.issue_movement_id) AS totals
                    WHERE totals.returned = request.returned_quantity AND totals.waste = request.waste_quantity
                ) OR NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts AS receipt
                    WHERE receipt.id = NEW.operation_receipt_id AND receipt.actor_id = NEW.actor_id
                        AND receipt.action = 'ApprovePostIssueWasteRequest' AND receipt.created_at = NEW.recorded_at
                        AND receipt.committed_at IS NULL AND NEW.actor_id <> request.requested_by
                )
            THEN
                RAISE EXCEPTION 'Post-issue waste requires the original reviewed issue, active job and pending approval'
                    USING ERRCODE = '23514', CONSTRAINT = 'post_issue_waste_claim';
            END IF;
            RETURN NEW;
        END;
        $guard$;
        CREATE TRIGGER check_post_issue_waste_claim BEFORE INSERT ON ims.issue_dispositions
            FOR EACH ROW WHEN (NEW.kind = 'post_issue_waste') EXECUTE FUNCTION ims.check_post_issue_waste_claim();

        CREATE FUNCTION ims.require_shared_issue_capacity() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        DECLARE
            material uuid;
            issued numeric;
        BEGIN
            SELECT material_id, -quantity_delta INTO material, issued
            FROM ims.stock_movements WHERE id = NEW.issue_movement_id AND kind = 'issue';
            PERFORM 1 FROM ims.stock_positions WHERE material_id = material FOR NO KEY UPDATE;
            IF issued IS NULL OR NOT EXISTS (
                SELECT 1 FROM ims.stock_control_issue_totals(NEW.issue_movement_id) AS totals
                WHERE issued >= 0 AND totals.returned >= 0 AND totals.waste >= 0 AND totals.returned + totals.waste <= issued
            ) THEN
                RAISE EXCEPTION 'The original issue disposition capacity was exceeded'
                    USING ERRCODE = '23514', CONSTRAINT = 'issue_disposition_capacity';
            END IF;
            RETURN NULL;
        END;
        $guard$;
        CREATE CONSTRAINT TRIGGER require_shared_issue_capacity AFTER INSERT ON ims.issue_dispositions
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_shared_issue_capacity();

        CREATE FUNCTION ims.require_post_issue_waste_effect() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        BEGIN
            IF EXISTS (SELECT 1 FROM ims.stock_postings WHERE operation_receipt_id = NEW.operation_receipt_id)
                OR NOT EXISTS (
                    SELECT 1 FROM ims.post_issue_waste_requests AS request
                    JOIN ims.post_issue_waste_decisions AS decision ON decision.request_id = request.id
                    JOIN control.operation_receipts AS receipt ON receipt.id = decision.operation_receipt_id
                    WHERE request.id = NEW.waste_request_id AND request.status = 'posted' AND decision.outcome = 'posted'
                        AND decision.decided_by = NEW.actor_id AND decision.decided_at = NEW.recorded_at
                        AND decision.operation_receipt_id = NEW.operation_receipt_id AND receipt.committed_at IS NOT NULL
                        AND request.issue_movement_id = NEW.issue_movement_id AND request.quantity = NEW.quantity_delta
                        AND receipt.result_metadata->'resultReferences' @> jsonb_build_array(
                            jsonb_build_object('type', 'issue_disposition', 'id', NEW.id))
                )
            THEN
                RAISE EXCEPTION 'Approved waste requires its exact nonphysical disposition and committed decision receipt'
                    USING ERRCODE = '23514', CONSTRAINT = 'post_issue_waste_effect';
            END IF;
            RETURN NULL;
        END;
        $guard$;
        CREATE CONSTRAINT TRIGGER require_post_issue_waste_effect AFTER INSERT ON ims.issue_dispositions
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.kind = 'post_issue_waste')
            EXECUTE FUNCTION ims.require_post_issue_waste_effect();

        CREATE FUNCTION ims.effective_post_issue_waste(requirement uuid) RETURNS numeric
        LANGUAGE sql STABLE SET search_path = pg_catalog AS $guard$
            SELECT coalesce(sum(disposition.quantity_delta), 0)
            FROM ims.stock_movements AS source
            JOIN ims.issue_dispositions AS disposition ON disposition.issue_movement_id = source.id
            WHERE source.requirement_id = requirement AND disposition.kind = 'post_issue_waste';
        $guard$;
        REVOKE ALL ON FUNCTION ims.effective_post_issue_waste(uuid) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ims.effective_post_issue_waste(uuid) TO ims_runtime;

        CREATE FUNCTION ims.check_ordinary_closure_waste() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        BEGIN
            -- The existing closure claim trigger holds the same job row.
            IF EXISTS (SELECT 1 FROM ims.job_requirements AS requirement
                WHERE requirement.job_id = NEW.job_id AND ims.effective_post_issue_waste(requirement.id) > 0)
            THEN
                RAISE EXCEPTION 'Unresolved post-issue waste requires exceptional settlement before ordinary closure'
                    USING ERRCODE = '23514', CONSTRAINT = 'job_waste_settlement_required';
            END IF;
            RETURN NEW;
        END;
        $guard$;
        CREATE TRIGGER check_ordinary_closure_waste BEFORE INSERT ON ims.job_closures
            FOR EACH ROW EXECUTE FUNCTION ims.check_ordinary_closure_waste();

        CREATE FUNCTION ims.protect_pending_control_material() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        BEGIN
            IF OLD.is_active AND NOT NEW.is_active AND (
                EXISTS (SELECT 1 FROM ims.stock_write_off_requests WHERE material_id = OLD.id AND status = 'pending')
                OR EXISTS (SELECT 1 FROM ims.post_issue_waste_requests WHERE material_id = OLD.id AND status = 'pending')
            ) THEN
                RAISE EXCEPTION 'A material with a pending stock control request cannot be archived'
                    USING ERRCODE = '23514', CONSTRAINT = 'pending_stock_control_material';
            END IF;
            RETURN NEW;
        END;
        $guard$;
        CREATE TRIGGER protect_pending_control_material BEFORE UPDATE ON ims.materials
            FOR EACH ROW EXECUTE FUNCTION ims.protect_pending_control_material();
        """;

    private const string RemoveControlGuards = """
        DO $guard$ BEGIN
            IF EXISTS (SELECT 1 FROM ims.stock_write_off_requests)
                OR EXISTS (SELECT 1 FROM ims.post_issue_waste_requests)
                OR EXISTS (SELECT 1 FROM ims.stock_write_off_decisions)
                OR EXISTS (SELECT 1 FROM ims.post_issue_waste_decisions)
                OR EXISTS (SELECT 1 FROM identity.stock_control_appointments)
            THEN
                RAISE EXCEPTION 'Cannot downgrade while stock control history or appointment evidence exists'
                    USING ERRCODE = '23514';
            END IF;
        END $guard$;

        DROP TRIGGER protect_pending_control_material ON ims.materials;
        DROP TRIGGER check_ordinary_closure_waste ON ims.job_closures;
        DROP TRIGGER require_post_issue_waste_effect ON ims.issue_dispositions;
        DROP TRIGGER require_shared_issue_capacity ON ims.issue_dispositions;
        DROP TRIGGER check_post_issue_waste_claim ON ims.issue_dispositions;
        DROP TRIGGER check_issue_disposition_claim ON ims.issue_dispositions;
        DROP TRIGGER require_issue_disposition ON ims.issue_dispositions;
        CREATE TRIGGER check_issue_disposition_claim BEFORE INSERT ON ims.issue_dispositions
            FOR EACH ROW EXECUTE FUNCTION ims.check_issue_disposition_claim();
        CREATE CONSTRAINT TRIGGER require_issue_disposition AFTER INSERT ON ims.issue_dispositions
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_issue_disposition();

        DROP TRIGGER require_write_off_effect ON ims.stock_postings;
        DROP TRIGGER check_write_off_movement ON ims.stock_movements;
        DROP TRIGGER check_write_off_posting ON ims.stock_postings;
        DROP TRIGGER require_write_off_decision ON ims.stock_write_off_decisions;
        DROP TRIGGER require_waste_decision ON ims.post_issue_waste_decisions;
        DROP TRIGGER require_write_off_header_decision ON ims.stock_write_off_requests;
        DROP TRIGGER require_waste_header_decision ON ims.post_issue_waste_requests;
        DROP TRIGGER require_write_off_submission ON ims.stock_write_off_requests;
        DROP TRIGGER require_waste_submission ON ims.post_issue_waste_requests;
        DROP TRIGGER check_write_off_request ON ims.stock_write_off_requests;
        DROP TRIGGER check_waste_request ON ims.post_issue_waste_requests;
        DROP TRIGGER check_write_off_decision ON ims.stock_write_off_decisions;
        DROP TRIGGER check_waste_decision ON ims.post_issue_waste_decisions;
        DROP TRIGGER check_stock_control_appointment ON identity.stock_control_appointments;
        DROP TRIGGER protect_stock_control_appointment_delete ON identity.stock_control_appointments;
        DROP TRIGGER protect_stock_control_appointment_truncate ON identity.stock_control_appointments;
        DROP TRIGGER protect_write_off_request ON ims.stock_write_off_requests;
        DROP TRIGGER protect_waste_request ON ims.post_issue_waste_requests;
        DROP TRIGGER protect_write_off_request_truncate ON ims.stock_write_off_requests;
        DROP TRIGGER protect_waste_request_truncate ON ims.post_issue_waste_requests;
        DROP TRIGGER protect_write_off_decision ON ims.stock_write_off_decisions;
        DROP TRIGGER protect_waste_decision ON ims.post_issue_waste_decisions;
        DROP TRIGGER protect_write_off_decision_truncate ON ims.stock_write_off_decisions;
        DROP TRIGGER protect_waste_decision_truncate ON ims.post_issue_waste_decisions;

        DROP FUNCTION ims.protect_pending_control_material();
        DROP FUNCTION ims.check_ordinary_closure_waste();
        DROP FUNCTION ims.effective_post_issue_waste(uuid);
        DROP FUNCTION ims.require_post_issue_waste_effect();
        DROP FUNCTION ims.require_shared_issue_capacity();
        DROP FUNCTION ims.check_post_issue_waste_claim();
        DROP FUNCTION ims.require_write_off_effect();
        DROP FUNCTION ims.check_write_off_movement();
        DROP FUNCTION ims.check_write_off_posting();
        DROP FUNCTION ims.require_stock_control_decision();
        DROP FUNCTION ims.require_stock_control_submission();
        DROP FUNCTION ims.stock_control_has_commit(uuid, uuid, text, text, uuid, timestamptz);
        DROP FUNCTION ims.check_stock_control_decision();
        DROP FUNCTION ims.stock_control_decision_action(boolean, text);
        DROP FUNCTION ims.check_stock_control_request();
        DROP FUNCTION ims.stock_control_issue_totals(uuid);
        DROP FUNCTION ims.stock_control_has_appointment(uuid, text);
        DROP FUNCTION identity.check_stock_control_appointment();
        DROP FUNCTION ims.protect_stock_control_history();
        """;
}
