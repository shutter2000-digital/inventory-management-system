\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;

SELECT current_database() = 'ims_e2e_ui' AND :'gate2_tag' ~ '^[0-9A-F]{6}$' AS synthetic_database \gset
\if :synthetic_database
\else
DO $$ BEGIN RAISE EXCEPTION 'Gate 2 evidence requires ims_e2e_ui and a six-character synthetic run tag'; END $$;
\endif

-- The browser supplies only the run tag and the keys of attempts under test.
-- The expected amounts below are fixed independently of every API response.
WITH
cases(scenario, suffix, opening_quantity, precision) AS (VALUES
    ('length', '', 2::numeric, 2), ('pieces', 'P', 0, 0),
    ('recovery', 'R', 4, 0), ('stale', 'C', 4, 0)
),
materials AS (
    SELECT c.*, m.id, m.code, m.category_id, m.base_unit_id, m.allowed_decimal_places, u.symbol,
        u.max_decimal_places AS unit_precision, p.on_hand, p.reserved, p.physical_version, p.opening_established
    FROM cases c
    JOIN ims.materials m ON m.code = 'JM-' || :'gate2_tag' || c.suffix || '-0'
    JOIN ims.units_of_measure u ON u.id = m.base_unit_id
    LEFT JOIN ims.stock_positions p ON p.material_id = m.id
),
job_specs(scenario, slot, reference_prefix, suffix, final_status, approved, draft_quantity) AS (VALUES
    ('length', 'A', 'FUL-A-', '', 'completed', 10::numeric, 9::numeric),
    ('length', 'B', 'FUL-B-', '', 'cancelled', 3, 3),
    ('pieces', 'P', 'FUL-INT-', 'P', 'active', 3, 3),
    ('stale', 'C', 'CANCEL-REVIEW-', 'C', 'cancelled', 3, 3),
    ('stale', 'D', 'DRAFT-CANCEL-', 'C', 'cancelled', NULL, NULL)
),
jobs AS (
    SELECT s.*, j.id, j.external_reference, j.status, j.original_approved_revision,
        j.current_approved_revision, j.current_requirement_revision
    FROM job_specs s
    JOIN ims.jobs j ON j.external_reference = s.reference_prefix || :'gate2_tag' || s.suffix
),
openings AS (
    SELECT m.scenario, m.id AS material_id, m.opening_quantity AS expected_quantity,
        l.id AS line_id, l.quantity, l.base_unit_id, l.batch_id, e.opening_movement_id, e.operation_receipt_id,
        b.status, b.source_reference, b.prepared_by, b.decided_by, b.decision_operation_id, b.sign_off_reference
    FROM materials m
    JOIN ims.opening_establishments e ON e.material_id = m.id
    JOIN ims.opening_lines l ON l.id = e.opening_line_id AND l.material_id = m.id
    JOIN ims.opening_batches b ON b.id = l.batch_id
),
movements AS (
    SELECT m.scenario, m.code, s.*, p.operation_receipt_id, p.actor_id, p.delivery_reference,
        p.issue_reference, p.supplier_id, j.slot, r.job_id
    FROM materials m
    JOIN ims.stock_movements s ON s.material_id = m.id
    JOIN ims.stock_postings p ON p.id = s.posting_id
    LEFT JOIN ims.job_requirements r ON r.id = s.requirement_id
    LEFT JOIN jobs j ON j.id = r.job_id
),
reservation_events AS (
    SELECT m.scenario, r.job_id, r.material_id, r.requirement_id, j.slot, e.*,
        CASE WHEN e.kind = 'allocated' THEN e.quantity ELSE -e.quantity END AS net_quantity
    FROM materials m
    JOIN ims.reservations r ON r.material_id = m.id
    JOIN ims.reservation_events e ON e.reservation_id = r.id
    LEFT JOIN jobs j ON j.id = r.job_id
),
dispositions AS (
    SELECT original.scenario, original.job_id, original.slot, d.*, original.quantity_delta AS issued_delta,
        original.posting_id AS issue_posting, returned.posting_id AS return_posting,
        returned.quantity_delta AS returned_delta, returned.kind AS return_kind, returned.actor_id AS return_actor,
        returned.operation_receipt_id AS return_operation, returned.material_id AS returned_material,
        original.material_id AS issued_material, returned.base_unit_id AS return_unit, original.base_unit_id AS issue_unit
    FROM movements original
    JOIN ims.issue_dispositions d ON d.issue_movement_id = original.id
    LEFT JOIN movements returned ON returned.id = d.return_movement_id
),
-- Each checkpoint is an immutable command receipt. The job audit supplies the
-- anchor for zero allocation, reallocation and closure with no physical move.
operation_targets AS (
    SELECT scenario, operation_receipt_id, 'opening_batch' AS target_type, batch_id AS target_id, NULL::text AS slot
    FROM openings
    UNION
    SELECT scenario, operation_receipt_id, 'stock_posting', posting_id, NULL
    FROM movements WHERE kind <> 'opening'
    UNION
    SELECT j.scenario, a.operation_receipt_id, 'job', j.id, j.slot
    FROM jobs j
    JOIN control.audit_events a ON a.target_id = j.id::text AND a.scope = 'business' AND a.target_type = 'job'
    WHERE j.slot <> 'D' AND a.action IN ('ActivateJob', 'ReserveJobStock', 'ReallocateJobStock',
        'ReleaseJobReservation', 'CompleteJob', 'CancelJob')
),
effects AS (
    SELECT t.*, o.action, o.committed_at, o.actor_id, o.client_operation_id,
        u.user_name AS actor, o.result_metadata->>'targetId' AS receipt_target,
        ROW_NUMBER() OVER (PARTITION BY t.scenario ORDER BY o.committed_at, o.id) AS stage,
        coalesce(physical.delta, 0) AS physical_delta, physical.count AS physical_count,
        coalesce(reserved.delta, 0) AS reserved_delta, reserved.count AS reservation_count,
        physical.ids AS movement_ids, reserved.ids AS reservation_event_ids
    FROM operation_targets t
    JOIN control.operation_receipts o ON o.id = t.operation_receipt_id
    LEFT JOIN identity.users u ON u.id = o.actor_id
    CROSS JOIN LATERAL (
        SELECT sum(m.quantity_delta) AS delta, count(*) AS count, jsonb_agg(m.id ORDER BY m.line_no) AS ids
        FROM movements m WHERE m.scenario = t.scenario AND m.operation_receipt_id = o.id
    ) physical
    CROSS JOIN LATERAL (
        SELECT sum(e.net_quantity) AS delta, count(*) AS count, jsonb_agg(e.id ORDER BY e.id) AS ids
        FROM reservation_events e WHERE e.scenario = t.scenario AND e.operation_receipt_id = o.id
    ) reserved
),
checkpoints AS (
    SELECT e.*, sum(physical_delta) OVER timeline AS on_hand, sum(reserved_delta) OVER timeline AS reserved
    FROM effects e
    WINDOW timeline AS (PARTITION BY scenario ORDER BY stage ROWS UNBOUNDED PRECEDING)
),
expected(scenario, stage, label, action, slot, h, r, movements, events) AS (VALUES
    ('length',  1, 'Independently establish 2.00', 'ApproveOpeningBatch', NULL::text,  2::numeric, 0::numeric, 1, 0),
    ('length',  2, 'Receive 2.00',                  'PostStockReceipt',          NULL,  4, 0, 1, 0),
    ('length',  3, 'Activate A, allocate 4.00',    'ActivateJob',               'A',   4, 4, 0, 1),
    ('length',  4, 'Activate B, allocate zero',    'ActivateJob',               'B',   4, 4, 0, 0),
    ('length',  5, 'Receive 8.00',                  'PostStockReceipt',          NULL, 12, 4, 1, 0),
    ('length',  6, 'Reserve 2.00 for B',           'ReserveJobStock',          'B',  12, 6, 0, 1),
    ('length',  7, 'Reallocate 1.00 from B to A',  'ReallocateJobStock',        'B',  12, 6, 0, 2),
    ('length',  8, 'Release 1.00 from A',         'ReleaseJobReservation',     'A',  12, 5, 0, 1),
    ('length',  9, 'Mixed issue 3.00 and 4.00',    'PostStockIssue',             NULL,  5, 2, 2, 1),
    ('length', 10, 'Return 1.00 unreserved',      'PostStockReturn',            NULL,  6, 2, 1, 0),
    ('length', 11, 'Mixed issue 1.00 and 3.00',    'PostStockIssue',             NULL,  2, 1, 2, 1),
    ('length', 12, 'Complete A',                  'CompleteJob',               'A',   2, 1, 0, 0),
    ('length', 13, 'Cancel B and release 1.00',   'CancelJob',                 'B',   2, 0, 0, 1),
    ('length', 14, 'Return 1.00 after closure',   'PostStockReturn',            NULL,  3, 0, 1, 0),
    ('length', 15, 'Issue 1.00 to workshop',      'PostStockIssue',             NULL,  2, 0, 1, 0),
    ('length', 16, 'Return 1.00 from workshop',   'PostStockReturn',            NULL,  3, 0, 1, 0),
    ('pieces',  1, 'Independently establish zero','ApproveOpeningBatch',        NULL,  0, 0, 0, 0),
    ('pieces',  2, 'Receive 10',                   'PostStockReceipt',          NULL, 10, 0, 1, 0),
    ('pieces',  3, 'Reserve 3 on activation',      'ActivateJob',               'P',  10, 3, 0, 1),
    ('pieces',  4, 'Issue reserved 3',            'PostStockIssue',             NULL,  7, 0, 1, 1),
    ('pieces',  5, 'Return reusable 1',           'PostStockReturn',            NULL,  8, 0, 1, 0),
    ('recovery',1, 'Independently establish 4',    'ApproveOpeningBatch',        NULL,  4, 0, 1, 0),
    ('recovery',2, 'Non-job issue 2 and 1',        'PostStockIssue',             NULL,  1, 0, 2, 0),
    ('recovery',3, 'Competing usable return 1',    'PostStockReturn',            NULL,  2, 0, 1, 0),
    ('recovery',4, 'Recovered usable return 1',    'PostStockReturn',            NULL,  3, 0, 1, 0),
    ('stale',   1, 'Independently establish 4',    'ApproveOpeningBatch',        NULL,  4, 0, 1, 0),
    ('stale',   2, 'Activate and reserve 3',       'ActivateJob',               'C',   4, 3, 0, 1),
    ('stale',   3, 'Issue reserved 1',            'PostStockIssue',             NULL,  3, 2, 1, 1),
    ('stale',   4, 'Return full net issue',       'PostStockReturn',            NULL,  4, 2, 1, 0),
    ('stale',   5, 'Intervening release 1',       'ReleaseJobReservation',     'C',   4, 1, 0, 1),
    ('stale',   6, 'Cancel after renewed review', 'CancelJob',                 'C',   4, 0, 0, 1)
),
step_checks AS (
    SELECT coalesce(x.scenario, p.scenario) AS scenario, coalesce(x.stage, p.stage) AS stage, x.label,
        x.h AS expected_h, x.r AS expected_r, x.h - x.r AS expected_a,
        p.on_hand AS observed_h, p.reserved AS observed_r, p.on_hand - p.reserved AS observed_a,
        x.action AS expected_action, p.action, p.slot, p.actor, p.operation_receipt_id, p.target_id,
        p.movement_ids, p.reservation_event_ids, p.committed_at,
        coalesce(x.action = p.action AND x.slot IS NOT DISTINCT FROM p.slot
            AND (x.h, x.r, x.movements, x.events) = (p.on_hand, p.reserved, p.physical_count, p.reservation_count)
            AND p.on_hand >= p.reserved AND p.reserved >= 0 AND p.committed_at IS NOT NULL
            AND p.receipt_target = p.target_id::text AND p.actor = CASE
                WHEN x.stage = 1 THEN 'ims-e2e-reviewer'
                WHEN (x.scenario = 'recovery' AND x.stage > 1) OR (x.scenario = 'length' AND x.stage >= 15) THEN 'ims-e2e-non-job'
                ELSE 'ims-e2e-manager' END, false) AS passed
    FROM expected x FULL JOIN checkpoints p USING (scenario, stage)
),
issue_expectations(scenario, stage, line_no, source, slot, quantity) AS (VALUES
    ('length', 9, 1, 'reserved', 'A', 3::numeric), ('length', 9, 2, 'unreserved_job', 'A', 4),
    ('length', 11, 1, 'reserved', 'A', 1), ('length', 11, 2, 'unreserved_job', 'A', 3),
    ('length', 15, 1, 'non_job', NULL, 1), ('pieces', 4, 1, 'reserved', 'P', 3),
    ('recovery', 2, 1, 'non_job', NULL, 2), ('recovery', 2, 2, 'non_job', NULL, 1),
    ('stale', 3, 1, 'reserved', 'C', 1)
),
issues AS (
    SELECT m.*, p.stage
    FROM movements m JOIN checkpoints p USING (scenario, operation_receipt_id)
    WHERE m.kind = 'issue'
),
issue_checks AS (
    SELECT coalesce(x.scenario, i.scenario) AS scenario, coalesce(x.stage, i.stage) AS stage,
        coalesce(x.line_no, i.line_no) AS line_no, i.id AS movement_id, i.posting_id, i.issue_source,
        i.quantity_delta, i.requirement_id, i.slot,
        coalesce(x.source = i.issue_source AND x.slot IS NOT DISTINCT FROM i.slot AND x.quantity = -i.quantity_delta
            AND CASE WHEN x.source = 'non_job' THEN i.requirement_id IS NULL AND length(trim(i.non_job_purpose)) > 0
                ELSE i.requirement_id IS NOT NULL AND i.non_job_purpose IS NULL END
            AND CASE WHEN x.source = 'reserved' THEN EXISTS (
                SELECT 1 FROM reservation_events e WHERE e.issue_movement_id = i.id
                    AND e.kind = 'consumed' AND e.quantity = x.quantity AND e.job_id = i.job_id
                    AND e.requirement_id = i.requirement_id AND e.operation_receipt_id = i.operation_receipt_id)
                ELSE NOT EXISTS (SELECT 1 FROM reservation_events e WHERE e.issue_movement_id = i.id) END, false) AS passed
    FROM issue_expectations x FULL JOIN issues i USING (scenario, stage, line_no)
),
return_expectations(scenario, stage, source_stage, source_line, capacity) AS (VALUES
    ('length', 10, 9, 2, 3::numeric), ('length', 14, 9, 1, 2), ('length', 16, 15, 1, 0),
    ('pieces', 5, 4, 1, 2), ('recovery', 3, 2, 1, 1), ('recovery', 4, 2, 1, 0), ('stale', 4, 3, 1, 0)
),
returns AS (
    -- A disposition line number starts at one for each operation.
    SELECT d.*, p.stage, original.stage AS source_stage, original.line_no AS source_line,
        -d.issued_delta - sum(d.quantity_delta) OVER (
            PARTITION BY d.issue_movement_id ORDER BY p.stage, d.event_no ROWS UNBOUNDED PRECEDING) AS capacity
    FROM dispositions d
    JOIN checkpoints p USING (scenario, operation_receipt_id)
    JOIN issues original ON original.id = d.issue_movement_id
),
return_checks AS (
    SELECT coalesce(x.scenario, d.scenario) AS scenario, coalesce(x.stage, d.stage) AS stage,
        d.id AS disposition_id, d.issue_movement_id, d.return_movement_id, d.capacity, d.quantity_delta, d.slot,
        coalesce((x.source_stage, x.source_line, x.capacity) = (d.source_stage, d.source_line, d.capacity)
            AND d.kind = 'reusable_return' AND d.return_kind = 'reusable_return' AND d.quantity_delta = 1
            AND d.returned_delta = 1 AND d.returned_material = d.issued_material AND d.return_unit = d.issue_unit
            AND d.return_operation = d.operation_receipt_id AND d.return_actor = d.actor_id
            AND d.capacity >= 0 AND length(trim(d.reason)) > 0, false) AS passed
    FROM return_expectations x FULL JOIN returns d USING (scenario, stage)
),
material_checks AS (
    SELECT c.scenario, m.code, m.symbol, m.precision, m.on_hand, m.reserved, m.physical_version,
        coalesce(m.opening_established AND m.allowed_decimal_places = c.precision AND m.unit_precision = c.precision
            AND (m.on_hand, m.reserved) = (p.on_hand, p.reserved)
            AND m.physical_version = coalesce(
                (SELECT max(g.position_physical_version) FROM movements g WHERE g.scenario = c.scenario), 0)
            AND m.reserved = (SELECT coalesce(sum(r.remaining_quantity), 0) FROM ims.reservations r WHERE r.material_id = m.id)
            AND NOT EXISTS (SELECT 1 FROM movements g WHERE g.scenario = c.scenario AND
                (g.base_unit_id <> m.base_unit_id OR trunc(g.quantity_delta, c.precision) <> g.quantity_delta)),
            false) AS passed
    FROM cases c LEFT JOIN materials m USING (scenario)
    LEFT JOIN LATERAL (
        SELECT on_hand, reserved FROM checkpoints p WHERE p.scenario = c.scenario ORDER BY stage DESC LIMIT 1
    ) p ON true
),
opening_checks AS (
    SELECT m.scenario, o.batch_id, o.line_id, o.opening_movement_id, o.operation_receipt_id,
        o.status, o.quantity, m.opening_quantity AS expected_quantity,
        coalesce(o.status = 'posted' AND o.quantity = m.opening_quantity
            AND o.base_unit_id = m.base_unit_id AND o.source_reference = 'Job test count ' || :'gate2_tag' || m.suffix
            AND o.sign_off_reference = 'COUNT-' || :'gate2_tag' || m.suffix
            AND o.prepared_by = manager.id AND o.decided_by = reviewer.id AND o.prepared_by <> o.decided_by
            AND o.operation_receipt_id = o.decision_operation_id
            AND CASE WHEN m.opening_quantity = 0 THEN o.opening_movement_id IS NULL
                ELSE g.kind = 'opening' AND g.opening_line_id = o.line_id AND g.quantity_delta = o.quantity
                    AND g.operation_receipt_id = o.operation_receipt_id END, false) AS passed
    FROM materials m LEFT JOIN openings o ON o.material_id = m.id
    LEFT JOIN movements g ON g.id = o.opening_movement_id
    JOIN identity.users manager ON manager.user_name = 'ims-e2e-manager'
    JOIN identity.users reviewer ON reviewer.user_name = 'ims-e2e-reviewer'
),
delivery_expectations(scenario, stage, suffix, reference_suffix, quantity) AS (VALUES
    ('length', 2, '', '-A', 2::numeric), ('length', 5, '', '-B', 8), ('pieces', 2, 'P', '-A', 10)
),
delivery_checks AS (
    SELECT x.scenario, x.stage, p.target_id, g.delivery_reference, s.reference AS supplier_reference,
        coalesce(g.kind = 'receipt' AND g.quantity_delta = x.quantity
            AND g.delivery_reference = 'FUL-' || :'gate2_tag' || x.suffix || x.reference_suffix
            AND s.reference = 'FUL-' || :'gate2_tag' || x.suffix AND g.actor_id = p.actor_id, false) AS passed
    FROM delivery_expectations x
    LEFT JOIN checkpoints p USING (scenario, stage)
    LEFT JOIN movements g ON g.operation_receipt_id = p.operation_receipt_id AND g.scenario = p.scenario
    LEFT JOIN ims.suppliers s ON s.id = g.supplier_id
),
reservation_balances AS (
    SELECT m.scenario, j.slot, r.id AS reservation_id, r.allocated_quantity, r.remaining_quantity, history.event_ids,
        history.allocated AS event_allocated, history.remaining AS event_remaining, history.min_running AS smallest_running,
        coalesce(r.allocated_quantity = history.allocated AND r.remaining_quantity = history.remaining
            AND history.min_running >= 0 AND r.remaining_quantity >= 0
            AND (q.job_id, q.material_id) = (r.job_id, r.material_id)
            AND (j.status = 'active' OR r.remaining_quantity = 0), false) AS passed
    FROM materials m
    JOIN ims.reservations r ON r.material_id = m.id
    JOIN ims.job_requirements q ON q.id = r.requirement_id
    LEFT JOIN jobs j ON j.id = r.job_id
    CROSS JOIN LATERAL (
        SELECT sum(quantity) FILTER (WHERE kind = 'allocated') AS allocated, sum(net_quantity) AS remaining,
            min(running) AS min_running, jsonb_agg(id ORDER BY position_version, event_no) AS event_ids
        FROM (SELECT e.*, sum(net_quantity) OVER (ORDER BY position_version, event_no ROWS UNBOUNDED PRECEDING) AS running
            FROM reservation_events e WHERE e.reservation_id = r.id) e
    ) history
),
transfer_check AS (
    SELECT jsonb_agg(jsonb_build_object('id', e.id, 'job', e.slot, 'kind', e.kind, 'quantity', e.quantity)
        ORDER BY e.slot) AS events,
        coalesce(array_agg(e.slot || ':' || e.kind || ':' || trim_scale(e.quantity)::text ORDER BY e.slot)
            = ARRAY['A:allocated:1','B:released:1'] AND count(DISTINCT e.position_version) = 1, false) AS passed
    FROM checkpoints p JOIN reservation_events e ON e.operation_receipt_id = p.operation_receipt_id
    WHERE p.scenario = 'length' AND p.stage = 7
),
job_basis AS (
    SELECT j.*, r.id AS requirement_id, approved.required_quantity, original.required_quantity AS original_quantity,
        q.approved_by, q.operation_receipt_id AS approval_receipt,
        (SELECT array_agg(l.required_quantity ORDER BY l.revision) FROM ims.job_requirement_revision_lines l
            WHERE l.job_id = j.id AND l.requirement_id = r.id) AS revisions
    FROM jobs j
    LEFT JOIN materials m USING (scenario)
    LEFT JOIN ims.job_requirements r ON r.job_id = j.id AND r.material_id = m.id
    LEFT JOIN ims.job_requirement_revisions q ON q.job_id = j.id AND q.revision = j.current_approved_revision
    LEFT JOIN ims.job_requirement_revision_lines approved
        ON approved.job_id = j.id AND approved.revision = j.current_approved_revision AND approved.requirement_id = r.id
    LEFT JOIN ims.job_requirement_revision_lines original
        ON original.job_id = j.id AND original.revision = j.original_approved_revision AND original.requirement_id = r.id
),
revision_checks AS (
    SELECT s.slot, j.external_reference, j.status, j.current_approved_revision, j.original_approved_revision, j.revisions,
        coalesce(j.status = s.final_status AND CASE WHEN s.slot = 'D' THEN
            j.current_approved_revision IS NULL AND j.original_approved_revision IS NULL AND j.requirement_id IS NULL
            ELSE (j.required_quantity, j.original_quantity) = (s.approved, s.approved)
                AND j.current_approved_revision = j.original_approved_revision
                AND j.current_approved_revision = j.current_requirement_revision
                AND j.revisions = CASE WHEN s.slot = 'A' THEN ARRAY[s.draft_quantity, s.approved, s.approved]
                    ELSE ARRAY[s.draft_quantity, s.approved] END
                AND j.approved_by = op.actor_id AND op.action = 'ActivateJob' AND op.committed_at IS NOT NULL
                AND op.result_metadata->>'targetId' = j.id::text END, false) AS passed
    FROM job_specs s LEFT JOIN job_basis j USING (scenario, slot)
    LEFT JOIN control.operation_receipts op ON op.id = j.approval_receipt
),
-- Q, gross issues, usable returns and job-owned reservations at selected
-- checkpoints. Net issued and demand below are derived from these histories.
job_expectations(scenario, stage, slot, q, g, t, s) AS (VALUES
    ('length', 3, 'A', 10::numeric, 0::numeric, 0::numeric, 4::numeric),
    ('length', 4, 'B', 3, 0, 0, 0), ('length', 5, 'B', 3, 0, 0, 0),
    ('length', 6, 'B', 3, 0, 0, 2), ('length', 7, 'A', 10, 0, 0, 5), ('length', 7, 'B', 3, 0, 0, 1),
    ('length', 8, 'A', 10, 0, 0, 4), ('length', 9, 'A', 10, 7, 0, 1), ('length', 9, 'B', 3, 0, 0, 1),
    ('length',10, 'A', 10, 7, 1, 1), ('length',11, 'A', 10, 11, 1, 0), ('length',11, 'B', 3, 0, 0, 1),
    ('length',12, 'A', 10, 11, 1, 0), ('length',13, 'B', 3, 0, 0, 0),
    ('length',14, 'A', 10, 11, 2, 0), ('length',16, 'A', 10, 11, 2, 0),
    ('pieces', 3, 'P', 3, 0, 0, 3), ('pieces', 4, 'P', 3, 3, 0, 0), ('pieces', 5, 'P', 3, 3, 1, 0),
    ('stale', 3, 'C', 3, 1, 0, 2), ('stale', 4, 'C', 3, 1, 1, 2), ('stale', 6, 'C', 3, 1, 1, 0)
),
job_quantities AS (
    SELECT x.scenario, x.stage, x.slot, j.external_reference, x.q AS expected_q, x.g AS expected_g,
        x.t AS expected_t, x.s AS expected_s, j.required_quantity AS q,
        coalesce((SELECT sum(-i.quantity_delta) FROM issues i WHERE i.job_id = j.id AND i.stage <= x.stage), 0) AS g,
        coalesce((SELECT sum(r.quantity_delta) FROM returns r WHERE r.job_id = j.id AND r.stage <= x.stage), 0) AS t,
        coalesce((SELECT sum(e.net_quantity) FROM reservation_events e
            JOIN checkpoints p USING (scenario, operation_receipt_id) WHERE e.job_id = j.id AND p.stage <= x.stage), 0) AS s
    FROM job_expectations x LEFT JOIN job_basis j USING (scenario, slot)
),
readiness_checks AS (
    SELECT j.*, g - t AS net_issued, greatest(0, q - g + t - s) AS unallocated, greatest(0, q - g + t) AS still_to_issue,
        coalesce((q, g, t, s) = (expected_q, expected_g, expected_t, expected_s), false) AS passed
    FROM job_quantities j
),
closure_checks AS (
    SELECT j.slot, j.external_reference, c.id AS closure_id, c.operation_receipt_id, c.outcome, c.previous_status,
        c.reviewed_materials->0->>'effectiveNetIssued' AS reviewed_net,
        c.reviewed_materials->0->>'outstandingReserved' AS reviewed_reserved,
        coalesce(CASE
            WHEN j.slot = 'P' THEN c.id IS NULL
            WHEN j.slot = 'D' THEN c.previous_status = 'draft' AND c.outcome = 'cancelled'
                AND c.approved_revision IS NULL AND c.reviewed_materials = '[]'::jsonb
            ELSE c.previous_status = 'active' AND c.outcome = j.final_status AND c.approved_revision = j.current_approved_revision
                AND jsonb_array_length(c.reviewed_materials) = 1 AND c.reviewed_materials->0->>'requirementId' = j.requirement_id::text
                AND (c.reviewed_materials->0->>'approvedQuantity')::numeric = j.approved
                AND CASE WHEN j.slot = 'A' THEN c.installation_confirmed AND c.customer_handover_confirmed
                    AND c.material_reconciliation_confirmed AND length(trim(c.supervisor_confirmation)) > 0
                    AND (c.reviewed_materials->0->>'effectiveNetIssued')::numeric = 10
                    AND (c.reviewed_materials->0->>'outstandingReserved')::numeric = 0
                ELSE (c.reviewed_materials->0->>'effectiveNetIssued')::numeric = 0
                    AND (c.reviewed_materials->0->>'outstandingReserved')::numeric = 1 END END, false) AS passed
    FROM job_basis j LEFT JOIN ims.job_closures c ON c.job_id = j.id
),
-- Each of these commands stages one business audit with its receipt. For
-- reallocation the audit target is the source job and the destination is a
-- related reference. In-transaction events and movements have their own IDs.
audit_expectations(scenario, target_type, target_id, action, actor, receipt_id) AS (
    SELECT scenario, target_type, target_id, action, actor, operation_receipt_id FROM checkpoints
    UNION ALL SELECT scenario, 'material', id, 'CreateMaterial', 'ims-e2e-manager', NULL FROM materials
    UNION ALL SELECT scenario, 'material_category', category_id, 'CreateMaterialCategory', 'ims-e2e-manager', NULL FROM materials
    UNION ALL SELECT scenario, 'unit_of_measure', base_unit_id, 'CreateUnitOfMeasure', 'ims-e2e-manager', NULL FROM materials
    UNION ALL SELECT m.scenario, 'supplier', s.id, 'CreateSupplier', 'ims-e2e-manager', NULL
        FROM materials m JOIN ims.suppliers s ON s.reference = 'FUL-' || :'gate2_tag' || m.suffix
        WHERE m.scenario IN ('length', 'pieces')
    UNION ALL SELECT scenario, 'opening_batch', batch_id, 'CreateOpeningBatch', 'ims-e2e-manager', NULL FROM openings
    UNION ALL SELECT scenario, 'opening_batch', batch_id, 'SubmitOpeningBatch', 'ims-e2e-manager', NULL FROM openings
    UNION ALL SELECT scenario, 'job', id, 'CreateJobDraft', 'ims-e2e-manager', NULL FROM jobs
    UNION ALL SELECT scenario, 'job', id, 'SetDraftJobRequirement', 'ims-e2e-manager', NULL FROM jobs WHERE slot = 'A'
    UNION ALL SELECT j.scenario, 'job', j.id, 'CancelJob', 'ims-e2e-manager', c.operation_receipt_id
        FROM jobs j JOIN ims.job_closures c ON c.job_id = j.id WHERE j.slot = 'D'
),
audit_checks AS (
    SELECT x.scenario, x.action, x.target_id, x.actor, audit.audit_ids, audit.receipt_ids,
        audit.count = 1 AND audit.matching = 1 AS passed
    FROM audit_expectations x
    CROSS JOIN LATERAL (
        SELECT count(*) AS count, jsonb_agg(a.id) AS audit_ids, jsonb_agg(o.id) AS receipt_ids,
            count(*) FILTER (WHERE o.action = a.action AND o.actor_id = a.actor_id AND u.user_name = x.actor
                AND o.committed_at >= a.recorded_at AND o.result_metadata->>'targetId' = x.target_id::text
                AND (x.receipt_id IS NULL OR x.receipt_id = o.id)
                AND (SELECT count(*) FROM control.audit_events e WHERE e.scope = 'business' AND e.operation_receipt_id = o.id) = 1
            ) AS matching
        FROM control.audit_events a
        LEFT JOIN control.operation_receipts o ON o.id = a.operation_receipt_id
        LEFT JOIN identity.users u ON u.id = a.actor_id
        WHERE a.target_type = x.target_type AND a.target_id = x.target_id::text AND a.action = x.action AND a.scope = 'business'
    ) audit
),
failed_keys(check_name, operation_key) AS (VALUES
    ('Rejected mixed issue', :'rejected_issue_key'::uuid),
    ('Rejected return capacity', :'rejected_return_key'::uuid),
    ('Rejected stale closure', :'rejected_closure_key'::uuid)
),
operation_checks AS (
    SELECT check_name, operation_key, operation_key IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM control.operation_receipts o WHERE o.client_operation_id = operation_key) AS passed
    FROM failed_keys
    UNION ALL
    SELECT 'Recovered return committed exactly once', :'replayed_return_key'::uuid,
        (SELECT count(*) = 1 FROM control.operation_receipts o
            WHERE o.client_operation_id = :'replayed_return_key'::uuid)
        AND EXISTS (SELECT 1 FROM effects e
            WHERE e.scenario = 'recovery' AND e.stage = 4 AND e.action = 'PostStockReturn'
                AND e.client_operation_id = :'replayed_return_key'::uuid AND e.physical_count = 1 AND e.reservation_count = 0)
),
link_checks(check_name, passed) AS (
    SELECT 'Movement actor and receipt', NOT EXISTS (
        SELECT 1 FROM movements g LEFT JOIN effects e USING (scenario, operation_receipt_id)
        WHERE e.operation_receipt_id IS NULL OR e.actor_id IS DISTINCT FROM g.actor_id)
    UNION ALL SELECT 'Reservation event actor and receipt', NOT EXISTS (
        SELECT 1 FROM reservation_events r LEFT JOIN effects e USING (scenario, operation_receipt_id)
        WHERE e.operation_receipt_id IS NULL OR e.actor_id IS DISTINCT FROM r.actor_id)
    UNION ALL SELECT 'Closure actor and receipt', NOT EXISTS (
        SELECT 1 FROM jobs j JOIN ims.job_closures c ON c.job_id = j.id
        LEFT JOIN control.operation_receipts o ON o.id = c.operation_receipt_id
        WHERE o.actor_id IS DISTINCT FROM c.actor_id OR o.committed_at IS NULL
            OR o.action IS DISTINCT FROM CASE WHEN c.outcome = 'completed' THEN 'CompleteJob' ELSE 'CancelJob' END)
    UNION ALL SELECT 'Reallocation event pair at one position revision', passed FROM transfer_check
    UNION ALL SELECT 'No rejected posting header', NOT EXISTS (
        SELECT 1 FROM ims.stock_postings WHERE issue_reference = 'REJECTED-' || :'gate2_tag')
),
all_checks(area, evidence) AS (
    SELECT 'checkpoint', to_jsonb(c) FROM step_checks c
    UNION ALL SELECT 'material', to_jsonb(c) FROM material_checks c
    UNION ALL SELECT 'opening', to_jsonb(c) FROM opening_checks c
    UNION ALL SELECT 'delivery', to_jsonb(c) FROM delivery_checks c
    UNION ALL SELECT 'reservation', to_jsonb(c) FROM reservation_balances c
    UNION ALL SELECT 'revision', to_jsonb(c) FROM revision_checks c
    UNION ALL SELECT 'readiness', to_jsonb(c) FROM readiness_checks c
    UNION ALL SELECT 'closure', to_jsonb(c) FROM closure_checks c
    UNION ALL SELECT 'issue', to_jsonb(c) FROM issue_checks c
    UNION ALL SELECT 'disposition', to_jsonb(c) FROM return_checks c
    UNION ALL SELECT 'audit', to_jsonb(c) FROM audit_checks c
    UNION ALL SELECT 'operation', to_jsonb(c) FROM operation_checks c
    UNION ALL SELECT 'link', to_jsonb(c) FROM link_checks c
),
failures AS (SELECT area, evidence FROM all_checks WHERE evidence->>'passed' IS DISTINCT FROM 'true')
SELECT NOT EXISTS (SELECT 1 FROM failures) AS verified,
    jsonb_pretty(jsonb_build_object(
        'runTag', :'gate2_tag',
        'scope', 'supported fulfillment',
        'database', current_database(),
        'postgresql', current_setting('server_version'),
        'migrations', (SELECT count(*) FROM public."__EFMigrationsHistory"),
        'status', CASE WHEN NOT EXISTS (SELECT 1 FROM failures) THEN 'PASS' ELSE 'FAIL' END,
        'checkCounts', (SELECT jsonb_object_agg(area, n)
            FROM (SELECT area, count(*) AS n FROM all_checks GROUP BY area) counts),
        'checkpoints', (SELECT jsonb_agg(c ORDER BY scenario, stage) FROM step_checks c),
        'materials', (SELECT jsonb_agg(c ORDER BY scenario) FROM material_checks c),
        'openings', (SELECT jsonb_agg(c ORDER BY scenario) FROM opening_checks c),
        'deliveries', (SELECT jsonb_agg(c ORDER BY scenario, stage) FROM delivery_checks c),
        'reservationBalances', (SELECT jsonb_agg(c ORDER BY scenario, slot, reservation_id) FROM reservation_balances c),
        'reallocation', (SELECT events FROM transfer_check),
        'revisions', (SELECT jsonb_agg(c ORDER BY slot) FROM revision_checks c),
        'readiness', (SELECT jsonb_agg(c ORDER BY scenario, stage, slot) FROM readiness_checks c),
        'closures', (SELECT jsonb_agg(c ORDER BY slot) FROM closure_checks c),
        'issues', (SELECT jsonb_agg(c ORDER BY scenario, stage, line_no) FROM issue_checks c),
        'dispositions', (SELECT jsonb_agg(c ORDER BY scenario, stage) FROM return_checks c),
        'audits', (SELECT jsonb_agg(c ORDER BY scenario, action, target_id) FROM audit_checks c),
        'operationChecks', (SELECT jsonb_agg(c ORDER BY check_name) FROM operation_checks c),
        'failures', coalesce((SELECT jsonb_agg(f ORDER BY area) FROM failures f), '[]'::jsonb)
    )) AS evidence \gset
\echo :evidence
\if :verified
COMMIT;
\else
DO $$ BEGIN RAISE EXCEPTION 'Gate 2 supported-workflow reconciliation failed. See failures in the JSON evidence.'; END $$;
\endif
