\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;

SELECT current_database() = 'ims_e2e_ui' AND :'reconciliation_tag' ~ '^[0-9A-F]{6}$' AS synthetic_database \gset
\if :synthetic_database
\else
DO $$ BEGIN RAISE EXCEPTION 'Reconciliation evidence requires ims_e2e_ui and a six-character synthetic run tag'; END $$;
\endif

-- The browser supplies only its run tag and the keys of selected attempts.
-- Exact quantities, counts, associations and allowed effects are fixed here.
WITH
cases(scenario, initial_h, final_h, final_r, final_physical_version, precision, movements, observations,
    job_reference, allocated, released, decision, discrepancy, requester) AS (VALUES
    ('A', 10::numeric, 12::numeric, 0::numeric, 2, 0, 2, 1, NULL::text, 0::numeric, 0::numeric, 'posted', 2::numeric, 'ims-e2e-recon-dual'),
    ('B', 12, 4, 3, 2, 0, 2, 1, 'RECON-B-', 5, 2, 'posted', -8, 'ims-e2e-recon-operator'),
    ('C', 6, 6, 0, 3, 0, 3, 1, NULL, 0, 0, 'rejected', -1, 'ims-e2e-recon-operator'),
    ('D', 4, 4, 0, 1, 0, 1, 2, NULL, 0, 0, NULL, NULL, 'ims-e2e-recon-operator'),
    ('E', 10.50, 9.75, 2, 2, 2, 2, 1, 'RECON-E-', 2, 0, 'posted', -0.75, 'ims-e2e-recon-operator')
),
scenario_materials AS (
    SELECT c.*, m.id AS material_id, m.base_unit_id, p.on_hand, p.reserved, p.physical_version, p.opening_established
    FROM cases c
    LEFT JOIN ims.materials m ON m.code = 'JM-' || :'reconciliation_tag' || 'RC' || c.scenario || '-0'
    LEFT JOIN ims.stock_positions p ON p.material_id = m.id
),
counts AS (
    SELECT m.scenario, c.*, u.user_name AS observer
    FROM scenario_materials m JOIN ims.stock_counts c ON c.material_id = m.material_id
    JOIN identity.users u ON u.id = c.counted_by
),
requests AS (
    SELECT c.scenario, a.*, p.id AS posting_id, requester.user_name AS request_actor, reviewer.user_name AS decision_actor
    FROM counts c
    JOIN ims.adjustment_requests a ON a.count_id = c.id
    JOIN identity.users requester ON requester.id = a.requested_by
    LEFT JOIN identity.users reviewer ON reviewer.id = a.decided_by
    LEFT JOIN ims.stock_postings p ON p.adjustment_request_id = a.id
),
observation_expectations(scenario, observed) AS (VALUES
    ('A', 12::numeric), ('B', 4), ('C', 5), ('D', 4), ('D', 0), ('E', 9.75)
),
count_checks AS (
    SELECT e.scenario, 'Recorded count ' || e.observed::text AS assertion,
        count(c.id) = 1 AND bool_and(c.expected_on_hand = m.initial_h AND c.quantity_precision = m.precision
            AND c.base_unit_id = m.base_unit_id AND c.observer = m.requester
            AND c.physical_version_at_count = 1 AND c.recorded_at = c.counted_at
            AND c.notes = CASE WHEN e.scenario = 'D' AND e.observed = 0
                THEN left('Verified synthetic zero observation.' || chr(10) || repeat('evidence', 125), 1000)
                ELSE 'Verified synthetic physical stock.' END) AS passed
    FROM observation_expectations e
    JOIN scenario_materials m USING (scenario)
    LEFT JOIN counts c ON c.scenario = e.scenario AND c.observed_quantity = e.observed
    GROUP BY e.scenario, e.observed
),
cardinality_checks AS (
    SELECT m.scenario, 'Exact observation and request cardinality' AS assertion,
        (SELECT count(*) FROM counts c WHERE c.scenario = m.scenario) = m.observations
        AND (SELECT count(*) FROM requests r WHERE r.scenario = m.scenario) = CASE WHEN m.decision IS NULL THEN 0 ELSE 1 END AS passed
    FROM scenario_materials m
),
decision_checks AS (
    SELECT m.scenario, 'Distinct reviewer and exact terminal decision' AS assertion,
        r.status = m.decision AND r.version = 1 AND r.quantity_delta = m.discrepancy
        AND r.quantity_delta = c.observed_quantity - c.expected_on_hand
        AND r.request_actor = m.requester AND r.decision_actor = 'ims-e2e-recon-reviewer'
        AND r.decided_by <> r.requested_by AND r.decided_at >= r.requested_at
        AND r.reason = CASE WHEN m.scenario = 'E'
            THEN left('Synthetic length discrepancy reviewed.' || chr(10) || repeat('evidence', 125), 1000)
            ELSE 'Synthetic discrepancy reviewed against the physical count.' END
        AND r.decision_reason = CASE m.scenario
            WHEN 'A' THEN 'Reviewed both physical stock and evidence.'
            WHEN 'B' THEN 'Verified the authorized release and physical count.'
            WHEN 'C' THEN 'Physical stock changed after the observation.'
            WHEN 'E' THEN left('Verified the measured decimal count.' || chr(10) || repeat('evidence', 125), 1000) END AS passed
    FROM scenario_materials m
    LEFT JOIN requests r ON r.scenario = m.scenario
    LEFT JOIN counts c ON c.id = r.count_id
    WHERE m.decision IS NOT NULL
),
physical_checks AS (
    SELECT m.scenario, 'Physical ledger, version and available stock' AS assertion,
        m.opening_established AND m.on_hand = m.final_h AND m.reserved = m.final_r
        AND m.on_hand >= m.reserved AND m.reserved >= 0 AND m.on_hand - m.reserved = m.final_h - m.final_r
        AND m.physical_version = m.final_physical_version AND count(s.id) = m.movements
        AND sum(s.quantity_delta) = m.on_hand
        AND count(*) FILTER (WHERE s.kind = 'opening' AND s.quantity_delta = m.initial_h) = 1 AS passed
    FROM scenario_materials m LEFT JOIN ims.stock_movements s ON s.material_id = m.material_id
    GROUP BY m.scenario, m.opening_established, m.on_hand, m.reserved, m.final_h, m.final_r, m.physical_version,
        m.final_physical_version, m.movements, m.initial_h
),
allocation_checks AS (
    SELECT m.scenario, 'Reservation event ledger and original job' AS assertion,
        (SELECT count(*) FROM ims.reservations r WHERE r.material_id = m.material_id) = CASE WHEN m.final_r = 0 THEN 0 ELSE 1 END
        AND coalesce(sum(e.quantity) FILTER (WHERE e.kind = 'allocated'), 0) = m.allocated
        AND coalesce(sum(e.quantity) FILTER (WHERE e.kind = 'released'), 0) = m.released
        AND count(e.id) = (CASE WHEN m.final_r = 0 THEN 0 WHEN m.released > 0 THEN 2 ELSE 1 END)
        AND coalesce(sum(CASE WHEN e.kind = 'allocated' THEN e.quantity ELSE -e.quantity END), 0) = m.final_r
        AND coalesce(bool_and(r.remaining_quantity = m.final_r AND j.external_reference = m.job_reference || :'reconciliation_tag')
            FILTER (WHERE r.id IS NOT NULL), m.final_r = 0) AS passed
    FROM scenario_materials m
    LEFT JOIN ims.reservations r ON r.material_id = m.material_id
    LEFT JOIN ims.reservation_events e ON e.reservation_id = r.id
    LEFT JOIN ims.jobs j ON j.id = r.job_id
    GROUP BY m.scenario, m.material_id, m.final_r, m.allocated, m.released, m.job_reference
),
posting_checks AS (
    SELECT m.scenario, 'Decision posting and signed movement' AS assertion,
        CASE WHEN m.decision = 'rejected' THEN
            r.posting_id IS NULL AND count(p.id) = 0
        ELSE r.posting_id IS NOT NULL AND count(s.id) = 1
            AND bool_and(p.id = r.posting_id AND p.adjustment_request_id = r.id AND p.kind = 'adjustment'
                AND p.actor_id = r.decided_by AND s.kind = 'adjustment' AND s.quantity_delta = m.discrepancy
                AND s.material_id = m.material_id AND s.base_unit_id = m.base_unit_id)
        END AS passed
    FROM scenario_materials m JOIN requests r USING (scenario)
    LEFT JOIN ims.stock_postings p ON p.operation_receipt_id = r.decision_operation_id
    LEFT JOIN ims.stock_movements s ON s.posting_id = p.id
    GROUP BY m.scenario, m.decision, r.posting_id, r.id, r.decided_by, m.discrepancy, m.material_id, m.base_unit_id
),
expected_operations AS (
    SELECT c.scenario, 'RecordStockCount' AS action, 'stock_count' AS target_type, c.id AS target_id, c.counted_by AS actor,
        c.recorded_at AS recorded_at, c.operation_receipt_id AS receipt_id, false AS physical
    FROM counts c
    UNION ALL
    SELECT r.scenario, 'RequestStockAdjustment', 'adjustment_request', r.id, r.requested_by, r.requested_at, r.request_operation_id, false
    FROM requests r
    UNION ALL
    SELECT r.scenario, CASE WHEN r.status = 'posted' THEN 'ApproveStockAdjustment' ELSE 'RejectStockAdjustment' END,
        'adjustment_request', r.id, r.decided_by, r.decided_at, r.decision_operation_id, r.status = 'posted'
    FROM requests r
),
receipt_checks AS (
    SELECT x.scenario, x.action || ' receipt and business audit' AS assertion,
        o.action = x.action AND o.actor_id = x.actor AND o.created_at = x.recorded_at AND o.committed_at >= o.created_at
        AND o.result_metadata->>'targetId' = x.target_id::text
        AND (SELECT count(*) = 1 AND bool_and(a.actor_id = x.actor AND a.target_type = x.target_type
                AND a.target_id = x.target_id::text AND a.recorded_at = x.recorded_at)
            FROM control.audit_events a WHERE a.operation_receipt_id = o.id AND a.scope = 'business' AND a.action = x.action)
        AND (SELECT count(*) FROM ims.stock_postings p WHERE p.operation_receipt_id = o.id) =
            CASE WHEN x.physical THEN 1 ELSE 0 END AS passed
    FROM expected_operations x LEFT JOIN control.operation_receipts o ON o.id = x.receipt_id
),
failed_attempt_checks AS (
    SELECT k.scenario, k.assertion, NOT EXISTS (
        SELECT 1 FROM control.operation_receipts o WHERE o.client_operation_id = k.operation_key AND o.committed_at IS NOT NULL
    ) AS passed
    FROM (VALUES
        ('A', 'Self approval has no success receipt', :'self_key'::uuid),
        ('B', 'Reservation conflict has no success receipt', :'reservation_conflict_key'::uuid),
        ('C', 'Stale approval has no success receipt', :'stale_key'::uuid)
    ) k(scenario, assertion, operation_key)
),
recovery_check AS (
    SELECT 'E' AS scenario, 'Same-key recovery has one successful approval receipt' AS assertion,
        (SELECT count(*) FROM control.operation_receipts o WHERE o.client_operation_id = :'replay_key'::uuid) = 1
        AND EXISTS (SELECT 1 FROM requests r
            JOIN control.operation_receipts o ON o.id = r.decision_operation_id
            WHERE r.scenario = 'E' AND o.action = 'ApproveStockAdjustment'
                AND o.client_operation_id = :'replay_key'::uuid AND o.committed_at IS NOT NULL) AS passed
),
unrelated_allocation AS (
    SELECT 'B' AS scenario, 'Unrelated job allocation and stock are intact' AS assertion, EXISTS (
        SELECT 1 FROM ims.materials m
        JOIN ims.stock_positions p ON p.material_id = m.id
        JOIN ims.reservations r ON r.material_id = m.id
        JOIN ims.jobs j ON j.id = r.job_id
        WHERE m.code = 'JM-' || :'reconciliation_tag' || 'RCB-1'
            AND j.external_reference = 'RECON-B-OTHER-' || :'reconciliation_tag'
            AND p.on_hand = 3 AND p.reserved = 1 AND p.physical_version = 1
            AND r.allocated_quantity = 1 AND r.remaining_quantity = 1
            AND (SELECT count(*) FROM ims.reservations other WHERE other.material_id = m.id) = 1
            AND (SELECT count(*) = 1 AND bool_and(e.kind = 'allocated' AND e.quantity = 1)
                FROM ims.reservation_events e WHERE e.reservation_id = r.id)
    ) AS passed
),
immutable_guards AS (
    SELECT 'schema' AS scenario, guard.name AS assertion, EXISTS (
        SELECT 1 FROM pg_trigger WHERE tgrelid = guard.table_id AND tgname = guard.name AND tgenabled IN ('O', 'A')
    ) AS passed
    FROM (VALUES
        ('ims.stock_counts'::regclass, 'protect_stock_counts'),
        ('ims.stock_counts'::regclass, 'protect_stock_counts_truncate'),
        ('ims.adjustment_requests'::regclass, 'check_adjustment_request_change'),
        ('ims.adjustment_requests'::regclass, 'protect_adjustment_requests_delete'),
        ('ims.adjustment_requests'::regclass, 'protect_adjustment_requests_truncate')
    ) guard(table_id, name)
),
checks AS (
    SELECT * FROM count_checks UNION ALL SELECT * FROM cardinality_checks
    UNION ALL SELECT * FROM decision_checks UNION ALL SELECT * FROM physical_checks
    UNION ALL SELECT * FROM allocation_checks UNION ALL SELECT * FROM posting_checks
    UNION ALL SELECT * FROM receipt_checks UNION ALL SELECT * FROM failed_attempt_checks
    UNION ALL SELECT * FROM recovery_check UNION ALL SELECT * FROM unrelated_allocation UNION ALL SELECT * FROM immutable_guards
),
failures AS (SELECT * FROM checks WHERE passed IS DISTINCT FROM true)
SELECT NOT EXISTS (SELECT 1 FROM failures) AS verified,
    jsonb_build_object(
        'scope', 'IMS-031 count and adjustment increment',
        'status', CASE WHEN EXISTS (SELECT 1 FROM failures) THEN 'FAIL' ELSE 'PASS' END,
        'runTag', :'reconciliation_tag',
        'assertions', (SELECT count(*) FROM checks),
        'balances', (SELECT jsonb_agg(jsonb_build_object('scenario', scenario, 'onHand', on_hand, 'reserved', reserved,
            'available', on_hand - reserved, 'physicalVersion', physical_version) ORDER BY scenario) FROM scenario_materials),
        'checks', (SELECT jsonb_agg(c ORDER BY scenario, assertion) FROM checks c),
        'failures', coalesce((SELECT jsonb_agg(f ORDER BY scenario, assertion) FROM failures f), '[]'::jsonb)
    ) AS evidence \gset
\echo :evidence
\if :verified
COMMIT;
\else
DO $$ BEGIN RAISE EXCEPTION 'IMS-031 reconciliation failed. See failures in the JSON evidence.'; END $$;
\endif
