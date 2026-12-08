\set ON_ERROR_STOP on
DO $$
DECLARE
    verified_writes integer;
BEGIN
    IF current_database() <> 'ims_demo' THEN
        RAISE EXCEPTION 'Demo role evidence requires ims_demo.';
    END IF;

    SELECT count(*) INTO verified_writes
    FROM control.audit_events AS applied
    JOIN control.audit_events AS approved
        ON approved.target_id = applied.target_id
        AND approved.related_refs->>'approvalReference' = applied.related_refs->>'approvalReference'
    JOIN control.operation_receipts AS receipt ON receipt.id = applied.operation_receipt_id
    JOIN identity.users AS approver ON approver.id = approved.actor_id AND approver.user_name = 'demo-approver'
    JOIN identity.users AS executor ON executor.id = applied.actor_id AND executor.user_name = 'demo-admin'
    WHERE applied.action = 'ApplyDemoStaffRoles' AND approved.action = 'authorization.demoRoles.approved'
        AND applied.scope = 'security' AND approved.scope = 'security'
        AND receipt.actor_id = executor.id AND receipt.committed_at IS NOT NULL
        AND approved.related_refs->>'approvalReference' = receipt.client_operation_id::text
        AND applied.related_refs->>'approverUsername' = approver.user_name
        AND approved.after_data->'roleCodes' = applied.after_data->'roleCodes'
        AND approved.reason = applied.reason AND approved.recorded_at <= applied.recorded_at;
    IF verified_writes <> 2 THEN
        RAISE EXCEPTION 'Expected two role writes with matched approval and committed receipt, found %.', verified_writes;
    END IF;
END $$;
SELECT 'Verified two independently approved role changes with matching audit and receipts.' AS result;
