\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;

SELECT current_database() = 'ims_e2e_ui' AND :'control_tag' ~ '^[0-9A-F]{6}$' AS synthetic_database \gset
\if :synthetic_database
\else
DO $$ BEGIN RAISE EXCEPTION 'IMS-022 evidence requires a disposable UI database and a six-character fixture tag'; END $$;
\endif

WITH
expected(scenario, suffix, job_prefix, on_hand, reserved, physical_version, stock_version, movement_count) AS (
    VALUES ('write_off', 'WOF', 'WRITE-OFF-', 7::numeric, 2::numeric, 2, 3, 2),
           ('waste', 'WST', 'WASTE-', 8, 0, 3, 5, 3)
),
materials AS (
    SELECT e.*, m.id AS material_id, m.base_unit_id, j.id AS job_id, j.status AS job_status, p.version,
        p.on_hand AS actual_h, p.reserved AS actual_r, p.physical_version AS actual_p
    FROM expected e LEFT JOIN ims.materials m ON m.code = 'JM-' || :'control_tag' || e.suffix || '-0'
    LEFT JOIN ims.stock_positions p ON p.material_id = m.id
    LEFT JOIN ims.jobs j ON j.external_reference = e.job_prefix || :'control_tag'
),
write_off AS (
    SELECT request.*, decision.outcome, decision.decided_by, decision.decided_at, decision.operation_receipt_id AS decision_receipt,
        decision.resulting_version
    FROM materials m JOIN ims.stock_write_off_requests request ON request.material_id = m.material_id AND m.scenario = 'write_off'
    LEFT JOIN ims.stock_write_off_decisions decision ON decision.request_id = request.id
),
waste AS (
    SELECT request.*, decision.outcome, decision.decided_by, decision.decided_at, decision.operation_receipt_id AS decision_receipt,
        decision.resulting_version
    FROM materials m JOIN ims.post_issue_waste_requests request ON request.material_id = m.material_id AND m.scenario = 'waste'
    LEFT JOIN ims.post_issue_waste_decisions decision ON decision.request_id = request.id
),
expected_operations AS (
    SELECT 'write_off_request' AS target, id, request_operation_id AS operation_id, requested_by AS actor_id,
        'CreateInStockWriteOffRequest' AS action FROM write_off
    UNION ALL SELECT 'write_off_request', id, decision_receipt, decided_by,
        CASE status WHEN 'posted' THEN 'ApproveInStockWriteOffRequest' ELSE 'RejectInStockWriteOffRequest' END FROM write_off
    UNION ALL SELECT 'post_issue_waste_request', id, request_operation_id, requested_by, 'CreatePostIssueWasteRequest' FROM waste
    UNION ALL SELECT 'post_issue_waste_request', id, decision_receipt, decided_by, 'ApprovePostIssueWasteRequest' FROM waste
),
checks AS (
    SELECT scenario || ' projection and physical ledger' AS label,
        m.material_id IS NOT NULL AND m.job_id IS NOT NULL AND m.job_status = 'active' AND m.actual_h = m.on_hand
        AND m.actual_r = m.reserved AND m.actual_h >= m.actual_r AND m.actual_r >= 0
        AND m.actual_h - m.actual_r = m.on_hand - m.reserved AND m.actual_p = m.physical_version AND m.version = m.stock_version
        AND (SELECT count(*) FROM ims.stock_movements x WHERE x.material_id = m.material_id) = m.movement_count
        AND (SELECT sum(x.quantity_delta) FROM ims.stock_movements x WHERE x.material_id = m.material_id) = m.actual_h AS passed
    FROM materials m
    UNION ALL
    SELECT scenario || ' original allocation and reservation ledger',
        (SELECT count(*) FROM ims.reservations r WHERE r.material_id = m.material_id) = 1
        AND (SELECT count(*) FROM ims.reservations r WHERE r.material_id = m.material_id AND r.job_id = m.job_id
            AND r.remaining_quantity = m.reserved) = 1
        AND (SELECT count(*) FROM ims.reservation_events e JOIN ims.reservations r ON r.id = e.reservation_id
            WHERE r.material_id = m.material_id) = CASE WHEN m.scenario = 'write_off' THEN 1 ELSE 2 END
        AND (SELECT sum(CASE WHEN e.kind = 'allocated' THEN e.quantity ELSE -e.quantity END)
            FROM ims.reservation_events e JOIN ims.reservations r ON r.id = e.reservation_id
            WHERE r.material_id = m.material_id) = m.reserved
    FROM materials m
    UNION ALL
    SELECT 'exact write-off proposals and attributed decisions', count(*) = 2
        AND count(*) FILTER (WHERE status = 'posted' AND outcome = 'posted' AND quantity = 1) = 1
        AND count(*) FILTER (WHERE status = 'rejected' AND outcome = 'rejected' AND quantity = 7) = 1
        AND bool_and(version = 1 AND resulting_version = 1 AND requested_by <> decided_by
            AND reviewed_on_hand = 8 AND reviewed_reserved = 2 AND stock_version = 2 AND physical_version = 1
            AND requested_by = (SELECT id FROM identity.users WHERE user_name = 'ims-e2e-ctl-operator')
            AND decided_by = (SELECT id FROM identity.users WHERE user_name = 'ims-e2e-ctl-director'))
    FROM write_off
    UNION ALL
    SELECT 'one exact posted write-off movement and a matching committed replay', count(*) = 1
        AND bool_and(p.kind = 'in_stock_waste' AND p.actor_id = w.decided_by AND p.operation_receipt_id = w.decision_receipt
            AND movement.kind = 'in_stock_waste' AND movement.quantity_delta = -1 AND movement.line_no = 1
            AND movement.material_id = w.material_id AND movement.base_unit_id = w.base_unit_id
            AND movement.position_physical_version = 2 AND receipt.client_operation_id = :'write_off_replay'::uuid)
    FROM write_off w JOIN ims.stock_postings p ON p.write_off_request_id = w.id
    JOIN ims.stock_movements movement ON movement.posting_id = p.id
    JOIN control.operation_receipts receipt ON receipt.id = w.decision_receipt
    WHERE w.status = 'posted'
    UNION ALL
    SELECT 'rejected request has no posting',
        NOT EXISTS (SELECT 1 FROM write_off w JOIN ims.stock_postings p ON p.write_off_request_id = w.id WHERE w.status = 'rejected')
    UNION ALL
    SELECT 'one waste decision bound to the ordinary source and active job', count(*) = 1
        AND bool_and(w.status = 'posted' AND w.outcome = 'posted' AND w.version = 1 AND w.resulting_version = 1
            AND w.quantity = 1 AND w.issued_quantity = 3 AND w.returned_quantity = 1 AND w.waste_quantity = 0
            AND w.requested_by = (SELECT id FROM identity.users WHERE user_name = 'ims-e2e-ctl-operator')
            AND w.decided_by = (SELECT id FROM identity.users WHERE user_name = 'ims-e2e-ctl-director')
            AND w.requested_by <> w.decided_by AND original.kind = 'issue' AND original.issue_source = 'reserved'
            AND original.quantity_delta = -3 AND original.material_id = w.material_id AND original.base_unit_id = w.base_unit_id
            AND original.requirement_id = w.requirement_id AND requirement.job_id = w.job_id AND w.job_id = m.job_id)
    FROM waste w JOIN ims.stock_movements original ON original.id = w.issue_movement_id
    JOIN ims.job_requirements requirement ON requirement.id = w.requirement_id
    JOIN materials m ON m.material_id = w.material_id
    UNION ALL
    SELECT 'one nonphysical waste disposition tied to its single replayable receipt', count(*) = 1
        AND bool_and(d.kind = 'post_issue_waste' AND d.issue_movement_id = w.issue_movement_id AND d.quantity_delta = 1
            AND d.return_movement_id IS NULL AND d.operation_receipt_id = w.decision_receipt AND d.actor_id = w.decided_by
            AND receipt.client_operation_id = :'waste_replay'::uuid
            AND NOT EXISTS (SELECT 1 FROM ims.stock_postings p WHERE p.operation_receipt_id = w.decision_receipt))
    FROM waste w JOIN ims.issue_dispositions d ON d.waste_request_id = w.id
    JOIN control.operation_receipts receipt ON receipt.id = w.decision_receipt
    UNION ALL
    SELECT 'source capacity and net issued quantities', count(*) = 1 AND bool_and(
        (SELECT count(*) FROM ims.issue_dispositions d WHERE d.issue_movement_id = w.issue_movement_id) = 2
        AND (SELECT sum(d.quantity_delta) FROM ims.issue_dispositions d
            WHERE d.issue_movement_id = w.issue_movement_id AND d.kind = 'reusable_return') = 1
        AND (SELECT sum(d.quantity_delta) FROM ims.issue_dispositions d
            WHERE d.issue_movement_id = w.issue_movement_id AND d.kind = 'post_issue_waste') = 1
        AND w.issued_quantity - (SELECT sum(d.quantity_delta) FROM ims.issue_dispositions d WHERE d.issue_movement_id = w.issue_movement_id) = 1
        AND (SELECT sum(-line.quantity_delta) FROM ims.stock_movements line
            WHERE line.requirement_id = w.requirement_id AND line.kind IN ('issue', 'reusable_return')) = 2
        AND NOT EXISTS (SELECT 1 FROM ims.job_closures closure WHERE closure.job_id = w.job_id))
    FROM waste w
    UNION ALL
    SELECT 'six exact committed operation, actor and audit relationships', count(*) = 6
        AND count(DISTINCT e.operation_id) = 6
        AND bool_and(receipt.committed_at IS NOT NULL AND receipt.action = e.action AND receipt.actor_id = e.actor_id
            AND receipt.result_metadata->>'targetId' = e.id::text
            AND (SELECT count(*) FROM control.audit_events a WHERE a.operation_receipt_id = e.operation_id
                AND a.scope = 'business' AND a.action = e.action AND a.target_type = e.target
                AND a.target_id = e.id::text AND a.actor_id = e.actor_id
                AND a.after_data::text NOT LIKE '%PRIVATE-IMS022-%'
                AND a.after_data::text NOT LIKE '%verificationNote%'
                AND a.after_data::text NOT LIKE '%inspectionNote%') = 1)
    FROM expected_operations e LEFT JOIN control.operation_receipts receipt ON receipt.id = e.operation_id
    UNION ALL
    SELECT 'failed write-off and excess return leave no success receipt',
        NOT EXISTS (SELECT 1 FROM control.operation_receipts WHERE client_operation_id IN (:'unsafe_key'::uuid, :'excess_return_key'::uuid))
    UNION ALL
    SELECT 'runtime grant boundaries',
        has_table_privilege('ims_runtime', 'identity.stock_control_appointments', 'SELECT')
        AND NOT has_table_privilege('ims_runtime', 'identity.stock_control_appointments', 'INSERT')
        AND NOT has_table_privilege('ims_runtime', 'identity.stock_control_appointments', 'UPDATE')
        AND has_column_privilege('ims_runtime', 'ims.stock_write_off_requests', 'status', 'UPDATE')
        AND NOT has_column_privilege('ims_runtime', 'ims.stock_write_off_requests', 'quantity', 'UPDATE')
        AND NOT has_table_privilege('ims_runtime', 'ims.post_issue_waste_decisions', 'UPDATE')
),
failures AS (SELECT label FROM checks WHERE passed IS DISTINCT FROM true)
SELECT NOT EXISTS (SELECT 1 FROM failures) AS verified,
    jsonb_build_object('scope', 'IMS-022 write-off and post-issue waste', 'status',
        CASE WHEN EXISTS (SELECT 1 FROM failures) THEN 'FAIL' ELSE 'PASS' END,
        'assertions', (SELECT count(*) FROM checks), 'runTag', :'control_tag',
        'balances', (SELECT jsonb_agg(jsonb_build_object('scenario', scenario, 'onHand', actual_h,
            'reserved', actual_r, 'available', actual_h - actual_r, 'physicalVersion', actual_p) ORDER BY scenario) FROM materials),
        'failures', coalesce((SELECT jsonb_agg(label ORDER BY label) FROM failures), '[]'::jsonb)) AS evidence
\gset
\echo :evidence
\if :verified
COMMIT;
\else
DO $$ BEGIN RAISE EXCEPTION 'IMS-022 independent PostgreSQL reconciliation failed'; END $$;
\endif
