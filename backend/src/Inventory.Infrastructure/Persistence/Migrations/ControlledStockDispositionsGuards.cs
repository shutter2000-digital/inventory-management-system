namespace Inventory.Infrastructure.Persistence.Migrations;

public partial class ControlledStockDispositions
{
    private const string RequestAndDecisionGuards = """
        REVOKE ALL ON TABLE identity.stock_control_appointments FROM PUBLIC, ims_runtime;
        GRANT SELECT ON TABLE identity.stock_control_appointments TO ims_runtime;
        GRANT SELECT, INSERT ON TABLE ims.stock_write_off_requests, ims.post_issue_waste_requests,
            ims.stock_write_off_decisions, ims.post_issue_waste_decisions TO ims_runtime;
        GRANT UPDATE (status, version) ON TABLE ims.stock_write_off_requests, ims.post_issue_waste_requests TO ims_runtime;

        CREATE FUNCTION ims.protect_stock_control_history() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        BEGIN
            RAISE EXCEPTION 'Stock control evidence is immutable' USING ERRCODE = '23514';
        END;
        $guard$;

        CREATE FUNCTION identity.check_stock_control_appointment() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        BEGIN
            IF TG_OP = 'INSERT' THEN
                IF NEW.revoked_at IS NOT NULL OR NEW.appointed_at > statement_timestamp() OR NOT EXISTS (
                    SELECT 1 FROM identity.users WHERE id = NEW.user_id AND is_active
                ) THEN
                    RAISE EXCEPTION 'An appointment requires a current active named account' USING ERRCODE = '23514';
                END IF;
            ELSIF OLD.revoked_at IS NOT NULL OR NEW.revoked_at IS NULL OR NEW.revoked_at > statement_timestamp()
                OR (to_jsonb(NEW) - ARRAY['revoked_at', 'revocation_reference'])
                    IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['revoked_at', 'revocation_reference'])
            THEN
                RAISE EXCEPTION 'An appointment only allows an attributable revocation' USING ERRCODE = '23514';
            END IF;

            -- The same account row is locked by authorization revalidation on each business write.
            UPDATE identity.users
            SET authorization_version = authorization_version + 1, updated_at = statement_timestamp()
            WHERE id = NEW.user_id AND (TG_OP = 'UPDATE' OR is_active);
            IF NOT FOUND THEN
                RAISE EXCEPTION 'The appointed account changed' USING ERRCODE = '23514';
            END IF;
            RETURN NEW;
        END;
        $guard$;
        CREATE TRIGGER check_stock_control_appointment BEFORE INSERT OR UPDATE ON identity.stock_control_appointments
            FOR EACH ROW EXECUTE FUNCTION identity.check_stock_control_appointment();
        CREATE TRIGGER protect_stock_control_appointment_delete BEFORE DELETE ON identity.stock_control_appointments
            FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_control_history();
        CREATE TRIGGER protect_stock_control_appointment_truncate BEFORE TRUNCATE ON identity.stock_control_appointments
            FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_stock_control_history();

        CREATE FUNCTION ims.stock_control_has_appointment(account_id uuid, capability text) RETURNS boolean
        LANGUAGE sql STABLE SET search_path = pg_catalog AS $guard$
            SELECT EXISTS (
                SELECT 1 FROM identity.stock_control_appointments AS appointment
                JOIN identity.users AS staff ON staff.id = appointment.user_id
                WHERE appointment.user_id = account_id AND appointment.permission_key = capability
                    AND appointment.revoked_at IS NULL AND staff.is_active AND NOT staff.must_change_password
            );
        $guard$;

        CREATE FUNCTION ims.stock_control_issue_totals(source_id uuid) RETURNS TABLE (returned numeric, waste numeric)
        LANGUAGE sql STABLE SET search_path = pg_catalog AS $guard$
            SELECT coalesce(sum(quantity_delta) FILTER (WHERE kind = 'reusable_return'), 0),
                coalesce(sum(quantity_delta) FILTER (WHERE kind = 'post_issue_waste'), 0)
            FROM ims.issue_dispositions WHERE issue_movement_id = source_id;
        $guard$;

        CREATE FUNCTION ims.check_stock_control_request() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        DECLARE
            waste boolean := TG_ARGV[0] = 'waste';
            create_action text := CASE WHEN waste THEN 'CreatePostIssueWasteRequest' ELSE 'CreateInStockWriteOffRequest' END;
            capability text := CASE WHEN waste THEN 'stock.postissuewaste.request' ELSE 'stock.writeoff.request' END;
        BEGIN
            IF TG_OP = 'UPDATE' THEN
                IF OLD.status <> 'pending' OR NEW.status NOT IN ('posted', 'rejected') OR NEW.version <> OLD.version + 1
                    OR (to_jsonb(NEW) - ARRAY['status', 'version']) IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['status', 'version'])
                THEN
                    RAISE EXCEPTION 'A stock control request permits one terminal transition' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END IF;

            IF NEW.status <> 'pending' OR NEW.version <> 0 OR NOT ims.stock_control_has_appointment(NEW.requested_by, capability)
                OR NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts AS receipt
                    WHERE receipt.id = NEW.request_operation_id AND receipt.action = create_action
                        AND receipt.actor_id = NEW.requested_by AND receipt.created_at = NEW.requested_at
                        AND receipt.committed_at IS NULL
                ) OR NOT EXISTS (
                    SELECT 1 FROM ims.materials AS material
                    JOIN ims.stock_positions AS position ON position.material_id = material.id
                    JOIN ims.opening_establishments AS opening ON opening.material_id = material.id
                    WHERE material.id = NEW.material_id AND material.is_active AND position.opening_established
                        AND material.base_unit_id = NEW.base_unit_id AND material.allowed_decimal_places = NEW.quantity_precision
                )
            THEN
                RAISE EXCEPTION 'A stock control request requires the appointed requester, pending operation and eligible material'
                    USING ERRCODE = '23514', CONSTRAINT = 'stock_control_request_claim';
            END IF;
            IF waste THEN
                IF NOT EXISTS (
                    SELECT 1 FROM ims.stock_movements AS source
                    JOIN ims.stock_postings AS posting ON posting.id = source.posting_id
                    JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
                    JOIN ims.job_requirements AS requirement ON requirement.id = source.requirement_id
                    JOIN ims.jobs AS job ON job.id = requirement.job_id
                    CROSS JOIN ims.stock_control_issue_totals(NEW.issue_movement_id) AS totals
                    WHERE source.id = NEW.issue_movement_id AND source.kind = 'issue'
                        AND source.issue_source IN ('reserved', 'unreserved_job')
                        AND source.requirement_id = NEW.requirement_id AND job.id = NEW.job_id AND job.status = 'active'
                        AND source.material_id = NEW.material_id AND source.base_unit_id = NEW.base_unit_id
                        AND receipt.action = 'PostStockIssue' AND receipt.committed_at IS NOT NULL
                        AND -source.quantity_delta = NEW.issued_quantity AND totals.returned = NEW.returned_quantity
                        AND totals.waste = NEW.waste_quantity AND job.version = NEW.job_version
                ) OR (NEW.supersedes_request_id IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM ims.post_issue_waste_requests AS prior
                    WHERE prior.id = NEW.supersedes_request_id AND prior.requested_by = NEW.requested_by
                        AND prior.issue_movement_id = NEW.issue_movement_id AND prior.status = 'rejected'
                )) THEN
                    RAISE EXCEPTION 'Waste request source and reviewed basis must match the ordinary active job issue'
                        USING ERRCODE = '23514', CONSTRAINT = 'post_issue_waste_request_basis';
                END IF;
            ELSIF NOT EXISTS (
                SELECT 1 FROM ims.stock_positions AS position
                WHERE position.material_id = NEW.material_id AND position.on_hand = NEW.reviewed_on_hand
                    AND position.reserved = NEW.reviewed_reserved AND position.version = NEW.stock_version
                    AND position.physical_version = NEW.physical_version
            ) OR (NEW.supersedes_request_id IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM ims.stock_write_off_requests AS prior
                WHERE prior.id = NEW.supersedes_request_id AND prior.requested_by = NEW.requested_by
                    AND prior.material_id = NEW.material_id AND prior.status = 'rejected'
            )) THEN
                RAISE EXCEPTION 'Write-off request requires the exact reviewed position and an eligible predecessor'
                    USING ERRCODE = '23514', CONSTRAINT = 'write_off_request_basis';
            END IF;
            RETURN NEW;
        END;
        $guard$;

        CREATE FUNCTION ims.stock_control_decision_action(waste boolean, outcome text) RETURNS text
        LANGUAGE sql IMMUTABLE SET search_path = pg_catalog AS $guard$
            SELECT CASE WHEN waste AND outcome = 'posted' THEN 'ApprovePostIssueWasteRequest'
                WHEN waste AND outcome = 'rejected' THEN 'RejectPostIssueWasteRequest'
                WHEN NOT waste AND outcome = 'posted' THEN 'ApproveInStockWriteOffRequest'
                WHEN NOT waste AND outcome = 'rejected' THEN 'RejectInStockWriteOffRequest' END;
        $guard$;

        CREATE FUNCTION ims.check_stock_control_decision() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog AS $guard$
        DECLARE
            waste boolean := TG_ARGV[0] = 'waste';
            requester uuid;
            requested_at timestamptz;
        BEGIN
            IF waste THEN
                SELECT header.requested_by, header.requested_at INTO requester, requested_at
                FROM ims.post_issue_waste_requests AS header WHERE header.id = NEW.request_id;
            ELSE
                SELECT header.requested_by, header.requested_at INTO requester, requested_at
                FROM ims.stock_write_off_requests AS header WHERE header.id = NEW.request_id;
            END IF;
            IF requester IS NULL OR requester = NEW.decided_by OR NEW.decided_at < requested_at
                OR NOT ims.stock_control_has_appointment(NEW.decided_by, 'controls.director.decide')
                OR NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts AS receipt
                    WHERE receipt.id = NEW.operation_receipt_id AND receipt.actor_id = NEW.decided_by
                        AND receipt.created_at = NEW.decided_at AND receipt.committed_at IS NULL
                        AND receipt.action = ims.stock_control_decision_action(waste, NEW.outcome)
                )
            THEN
                RAISE EXCEPTION 'A stock control decision requires an independent appointed Director and its pending operation'
                    USING ERRCODE = '23514', CONSTRAINT = 'stock_control_decision_claim';
            END IF;
            RETURN NEW;
        END;
        $guard$;

        CREATE FUNCTION ims.stock_control_has_commit(operation_id uuid, actor uuid, action_name text,
            target_kind text, target_key uuid, recorded timestamptz) RETURNS boolean
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog AS $guard$
            SELECT EXISTS (
                SELECT 1 FROM control.operation_receipts AS receipt
                JOIN control.audit_events AS audit ON audit.operation_receipt_id = receipt.id
                WHERE receipt.id = operation_id AND receipt.action = action_name AND receipt.actor_id = actor
                    AND receipt.created_at = recorded AND receipt.committed_at IS NOT NULL
                    AND receipt.result_metadata->>'targetId' = target_key::text
                    AND audit.scope = 'business' AND audit.action = action_name AND audit.actor_id = actor
                    AND audit.target_type = target_kind AND audit.target_id = target_key::text AND audit.recorded_at = recorded
            );
        $guard$;
        REVOKE ALL ON FUNCTION ims.stock_control_has_commit(uuid, uuid, text, text, uuid, timestamptz) FROM PUBLIC;

        CREATE FUNCTION ims.require_stock_control_submission() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $guard$
        DECLARE
            waste boolean := TG_ARGV[0] = 'waste';
        BEGIN
            IF NOT ims.stock_control_has_commit(NEW.request_operation_id, NEW.requested_by,
                CASE WHEN waste THEN 'CreatePostIssueWasteRequest' ELSE 'CreateInStockWriteOffRequest' END,
                CASE WHEN waste THEN 'post_issue_waste_request' ELSE 'write_off_request' END, NEW.id, NEW.requested_at)
            THEN
                RAISE EXCEPTION 'A stock control request requires committed operation and business audit evidence'
                    USING ERRCODE = '23514', CONSTRAINT = 'stock_control_request_evidence';
            END IF;
            RETURN NULL;
        END;
        $guard$;
        REVOKE ALL ON FUNCTION ims.require_stock_control_submission() FROM PUBLIC;

        CREATE FUNCTION ims.require_stock_control_decision() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $guard$
        DECLARE
            waste boolean := TG_ARGV[0] = 'waste';
            request_key uuid;
            decision record;
            request_status text;
            request_version bigint;
            effects int;
        BEGIN
            IF TG_ARGV[1] = 'header' THEN request_key := NEW.id;
            ELSE request_key := NEW.request_id;
            END IF;

            IF waste THEN
                SELECT header.status, header.version INTO request_status, request_version
                FROM ims.post_issue_waste_requests AS header WHERE header.id = request_key;
                SELECT * INTO decision FROM ims.post_issue_waste_decisions WHERE request_id = request_key;
                SELECT count(*) INTO effects FROM ims.issue_dispositions WHERE waste_request_id = request_key;
            ELSE
                SELECT header.status, header.version INTO request_status, request_version
                FROM ims.stock_write_off_requests AS header WHERE header.id = request_key;
                SELECT * INTO decision FROM ims.stock_write_off_decisions WHERE request_id = request_key;
                SELECT count(*) INTO effects FROM ims.stock_postings WHERE write_off_request_id = request_key;
            END IF;
            IF decision.request_id IS NULL OR request_status IS DISTINCT FROM decision.outcome
                OR request_version IS DISTINCT FROM decision.resulting_version
                OR effects <> (CASE WHEN decision.outcome = 'posted' THEN 1 ELSE 0 END)
                OR NOT ims.stock_control_has_commit(decision.operation_receipt_id, decision.decided_by,
                    ims.stock_control_decision_action(waste, decision.outcome),
                    CASE WHEN waste THEN 'post_issue_waste_request' ELSE 'write_off_request' END,
                    request_key, decision.decided_at)
            THEN
                RAISE EXCEPTION 'A stock control decision requires its exact terminal state, effect, audit and receipt'
                    USING ERRCODE = '23514', CONSTRAINT = 'stock_control_decision_evidence';
            END IF;
            RETURN NULL;
        END;
        $guard$;
        REVOKE ALL ON FUNCTION ims.require_stock_control_decision() FROM PUBLIC;

        CREATE TRIGGER check_write_off_request BEFORE INSERT OR UPDATE ON ims.stock_write_off_requests
            FOR EACH ROW EXECUTE FUNCTION ims.check_stock_control_request('write_off');
        CREATE TRIGGER check_waste_request BEFORE INSERT OR UPDATE ON ims.post_issue_waste_requests
            FOR EACH ROW EXECUTE FUNCTION ims.check_stock_control_request('waste');
        CREATE TRIGGER protect_write_off_request BEFORE DELETE ON ims.stock_write_off_requests
            FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_control_history();
        CREATE TRIGGER protect_waste_request BEFORE DELETE ON ims.post_issue_waste_requests
            FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_control_history();
        CREATE TRIGGER protect_write_off_request_truncate BEFORE TRUNCATE ON ims.stock_write_off_requests
            FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_stock_control_history();
        CREATE TRIGGER protect_waste_request_truncate BEFORE TRUNCATE ON ims.post_issue_waste_requests
            FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_stock_control_history();
        CREATE TRIGGER check_write_off_decision BEFORE INSERT ON ims.stock_write_off_decisions
            FOR EACH ROW EXECUTE FUNCTION ims.check_stock_control_decision('write_off');
        CREATE TRIGGER check_waste_decision BEFORE INSERT ON ims.post_issue_waste_decisions
            FOR EACH ROW EXECUTE FUNCTION ims.check_stock_control_decision('waste');
        CREATE TRIGGER protect_write_off_decision BEFORE UPDATE OR DELETE ON ims.stock_write_off_decisions
            FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_control_history();
        CREATE TRIGGER protect_waste_decision BEFORE UPDATE OR DELETE ON ims.post_issue_waste_decisions
            FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_control_history();
        CREATE TRIGGER protect_write_off_decision_truncate BEFORE TRUNCATE ON ims.stock_write_off_decisions
            FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_stock_control_history();
        CREATE TRIGGER protect_waste_decision_truncate BEFORE TRUNCATE ON ims.post_issue_waste_decisions
            FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_stock_control_history();

        CREATE CONSTRAINT TRIGGER require_write_off_submission AFTER INSERT ON ims.stock_write_off_requests
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_stock_control_submission('write_off');
        CREATE CONSTRAINT TRIGGER require_waste_submission AFTER INSERT ON ims.post_issue_waste_requests
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_stock_control_submission('waste');
        CREATE CONSTRAINT TRIGGER require_write_off_header_decision AFTER UPDATE ON ims.stock_write_off_requests
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_stock_control_decision('write_off', 'header');
        CREATE CONSTRAINT TRIGGER require_waste_header_decision AFTER UPDATE ON ims.post_issue_waste_requests
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_stock_control_decision('waste', 'header');
        CREATE CONSTRAINT TRIGGER require_write_off_decision AFTER INSERT ON ims.stock_write_off_decisions
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_stock_control_decision('write_off', 'decision');
        CREATE CONSTRAINT TRIGGER require_waste_decision AFTER INSERT ON ims.post_issue_waste_decisions
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_stock_control_decision('waste', 'decision');
        """;
}
