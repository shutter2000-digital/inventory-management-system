\set ON_ERROR_STOP on
\pset pager off

-- Read the records created by the Gate 1 browser walkthrough.
BEGIN READ ONLY;
SET LOCAL TIME ZONE 'UTC';
SELECT set_config('ims_verification.gate1_tag', :'gate1_tag', true) AS gate1_tag \gset

DO $gate$
DECLARE
    tag text := current_setting('ims_verification.gate1_tag');
    batch ims.opening_batches%ROWTYPE;
    receipt ims.stock_postings%ROWTYPE;
    manager uuid;
    approver uuid;
    selected_supplier uuid;
    expected record;
    actual record;
BEGIN
    IF current_database() <> 'ims_e2e_ui' OR tag !~ '^[0-9A-F]{6}$' THEN
        RAISE EXCEPTION 'Use the disposable browser database and its six-character synthetic tag';
    END IF;

    SELECT id INTO STRICT manager FROM identity.users WHERE user_name = 'ims-e2e-manager';
    SELECT id INTO STRICT approver FROM identity.users WHERE user_name = 'ims-e2e-reviewer';
    SELECT id INTO STRICT selected_supplier FROM ims.suppliers WHERE reference = 'DEMO-SUP-' || tag;
    SELECT * INTO STRICT batch FROM ims.opening_batches WHERE source_reference = 'Synthetic opening sheet ' || tag;
    SELECT * INTO STRICT receipt FROM ims.stock_postings WHERE delivery_reference = 'DN-' || tag;

    IF batch.prepared_by IS DISTINCT FROM manager OR batch.submitted_by IS DISTINCT FROM manager
        OR batch.decided_by IS DISTINCT FROM approver OR batch.status <> 'posted'
        OR batch.baseline_date <> DATE '2026-06-10' OR batch.sign_off_reference IS DISTINCT FROM 'SYN-SIGN-' || tag THEN
        RAISE EXCEPTION 'Opening approval evidence differs from the walkthrough';
    END IF;
    IF receipt.actor_id <> manager OR receipt.kind <> 'receipt'
        OR receipt.supplier_id IS DISTINCT FROM selected_supplier
        OR receipt.effective_date <> (receipt.recorded_at AT TIME ZONE 'Asia/Colombo')::date THEN
        RAISE EXCEPTION 'Receipt actor, supplier or Colombo business date differs';
    END IF;
    IF (SELECT count(*) FROM ims.opening_lines WHERE batch_id = batch.id) <> 3
        OR (SELECT count(*) FROM ims.stock_postings WHERE opening_batch_id = batch.id AND kind = 'opening') <> 1
        OR (SELECT count(*) FROM ims.stock_movements WHERE posting_id = receipt.id) <> 3 THEN
        RAISE EXCEPTION 'Unexpected opening or receipt posting counts';
    END IF;

    FOR expected IN
        SELECT * FROM (VALUES
            ('DEMO-MOT-', 10::numeric, 5::numeric, 1, 'pcs', 2, 2),
            ('DEMO-SLT-', 250.500,     100.250,    2, 'm',   2, 2),
            ('DEMO-PNT-', 0.000,       2.500,      3, 'L',   1, 2),
            ('DEMO-RAL-', NULL,        NULL,       NULL, 'm', 0, 0)
        ) AS x(prefix, opening, received, line_no, unit, physical_version, projection_version)
    LOOP
        SELECT m.id, m.base_unit_id, u.symbol, p.opening_established, p.on_hand, p.reserved,
            p.physical_version, p.version, l.batch_id, l.quantity AS opening_quantity, e.opening_movement_id,
            e.operation_receipt_id AS approval_receipt, r.base_unit_id AS receipt_unit, r.line_no,
            r.quantity_delta AS received, ledger.quantity AS ledger_quantity, ledger.revisions
        INTO STRICT actual
        FROM ims.materials m
        JOIN ims.units_of_measure u ON u.id = m.base_unit_id
        JOIN ims.stock_positions p ON p.material_id = m.id
        LEFT JOIN ims.opening_establishments e ON e.material_id = m.id
        LEFT JOIN ims.opening_lines l ON l.id = e.opening_line_id
        LEFT JOIN ims.stock_movements r ON r.posting_id = receipt.id AND r.material_id = m.id
        CROSS JOIN LATERAL (
            SELECT coalesce(sum(movement.quantity_delta), 0) AS quantity,
                count(DISTINCT movement.posting_id) AS revisions
            FROM ims.stock_movements movement WHERE movement.material_id = m.id
        ) ledger
        WHERE m.code = expected.prefix || tag;

        IF actual.symbol <> expected.unit
            OR actual.opening_established <> (expected.opening IS NOT NULL)
            OR actual.opening_quantity IS DISTINCT FROM expected.opening
            OR (actual.opening_movement_id IS NOT NULL) <> coalesce(expected.opening > 0, false)
            OR actual.reserved <> 0
            OR actual.reserved <> coalesce((SELECT sum(r.remaining_quantity) FROM ims.reservations r WHERE r.material_id = actual.id AND r.remaining_quantity > 0), 0)
            OR actual.on_hand <> coalesce(expected.opening + expected.received, 0)
            OR actual.on_hand <> actual.ledger_quantity OR actual.physical_version <> actual.revisions
            OR actual.physical_version <> expected.physical_version OR actual.version <> expected.projection_version
            OR actual.received IS DISTINCT FROM expected.received OR actual.line_no IS DISTINCT FROM expected.line_no
            OR (expected.opening IS NOT NULL AND (actual.batch_id IS DISTINCT FROM batch.id
                OR actual.approval_receipt IS DISTINCT FROM batch.decision_operation_id
                OR actual.receipt_unit IS DISTINCT FROM actual.base_unit_id)) THEN
            RAISE EXCEPTION 'Ledger, opening or projection differs for %', expected.prefix || tag;
        END IF;

        IF (SELECT count(*) FROM control.audit_events a
                JOIN control.operation_receipts o ON o.id = a.operation_receipt_id
                WHERE a.target_id = actual.id::text AND a.scope = 'business'
                    AND a.action = 'CreateMaterial' AND o.action = a.action
                    AND a.actor_id = manager AND o.actor_id = manager AND o.committed_at IS NOT NULL) <> 1 THEN
            RAISE EXCEPTION 'Material creation evidence differs for %', expected.prefix || tag;
        END IF;
    END LOOP;

    IF (SELECT count(*) FROM control.audit_events a
            JOIN control.operation_receipts o ON o.id = a.operation_receipt_id
            WHERE a.target_id = batch.id::text AND a.scope = 'business' AND a.action = o.action
                AND a.actor_id = o.actor_id AND o.committed_at IS NOT NULL
                AND ((a.action IN ('CreateOpeningBatch', 'SubmitOpeningBatch') AND a.actor_id = manager)
                    OR (a.action = 'ApproveOpeningBatch' AND a.actor_id = approver AND o.id = batch.decision_operation_id))) <> 3
        OR (SELECT count(*) FROM control.audit_events a
            JOIN control.operation_receipts o ON o.id = a.operation_receipt_id
            WHERE a.target_id = receipt.id::text AND a.scope = 'business' AND a.action = 'PostStockReceipt'
                AND o.action = a.action AND o.id = receipt.operation_receipt_id AND o.committed_at >= receipt.recorded_at
                AND a.actor_id = manager AND o.actor_id = manager) <> 1 THEN
        RAISE EXCEPTION 'Committed opening or receipt audit and durable receipt evidence differs';
    END IF;

    IF (SELECT count(*) FROM control.audit_events a
            JOIN control.operation_receipts o ON o.id = a.operation_receipt_id
            WHERE a.target_id = selected_supplier::text AND a.scope = 'business' AND a.action = 'CreateSupplier'
                AND o.action = a.action AND o.committed_at IS NOT NULL
                AND a.actor_id = manager AND o.actor_id = manager
                AND concat_ws(' ', a.before_data::text, a.after_data::text) NOT LIKE '%gate-verification@example.test%') <> 1 THEN
        RAISE EXCEPTION 'Supplier audit evidence is absent or includes the restricted contact';
    END IF;

    IF has_any_column_privilege('ims_runtime', 'control.audit_events', 'SELECT, UPDATE')
        OR has_table_privilege('ims_runtime', 'control.audit_events', 'DELETE, TRUNCATE')
        OR has_any_column_privilege('ims_runtime', 'ims.stock_movements', 'UPDATE')
        OR has_table_privilege('ims_runtime', 'ims.stock_movements', 'DELETE, TRUNCATE')
        OR has_any_column_privilege('ims_runtime', 'ims.reservation_events', 'UPDATE')
        OR has_table_privilege('ims_runtime', 'ims.reservation_events', 'DELETE, TRUNCATE')
        OR has_table_privilege('ims_runtime', 'ims.reservations', 'DELETE, TRUNCATE')
        OR has_column_privilege('ims_runtime', 'ims.reservations', 'allocated_quantity', 'UPDATE')
        OR has_table_privilege('ims_runtime', 'ims.jobs', 'DELETE, TRUNCATE')
        OR has_column_privilege('ims_runtime', 'ims.jobs', 'external_reference', 'UPDATE')
        OR has_column_privilege('ims_runtime', 'ims.jobs', 'status', 'INSERT')
        OR has_any_column_privilege('ims_runtime', 'ims.job_requirement_revisions', 'UPDATE')
        OR has_table_privilege('ims_runtime', 'ims.job_requirement_revisions', 'DELETE, TRUNCATE')
        OR has_any_column_privilege('ims_runtime', 'ims.job_requirements', 'UPDATE') THEN
        RAISE EXCEPTION 'Runtime can write protected evidence, job identity or immutable revision/reservation history';
    END IF;
END
$gate$;

SELECT current_setting('server_version') AS postgresql, current_database() AS database,
    (SELECT count(*) FROM public."__EFMigrationsHistory") AS migrations;

SELECT m.code, u.symbol, p.on_hand, p.reserved, p.on_hand - p.reserved AS available, p.opening_established,
    p.physical_version, p.version AS projection_version
FROM ims.materials m
JOIN ims.stock_positions p ON p.material_id = m.id
JOIN ims.units_of_measure u ON u.id = m.base_unit_id
WHERE m.code IN ('DEMO-MOT-' || :'gate1_tag', 'DEMO-SLT-' || :'gate1_tag',
    'DEMO-PNT-' || :'gate1_tag', 'DEMO-RAL-' || :'gate1_tag')
ORDER BY m.code;

SELECT p.delivery_reference, p.effective_date, p.recorded_at AS recorded_utc,
    a.action, o.committed_at AS committed_utc
FROM ims.stock_postings p
JOIN control.operation_receipts o ON o.id = p.operation_receipt_id
JOIN control.audit_events a ON a.operation_receipt_id = o.id AND a.scope = 'business'
WHERE p.delivery_reference = 'DN-' || :'gate1_tag';
COMMIT;
