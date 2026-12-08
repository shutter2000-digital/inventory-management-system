\set ON_ERROR_STOP on
BEGIN;

DO $$
BEGIN
    IF current_database() <> 'ims_e2e_ui' OR
        (SELECT count(*) FROM identity.users) <> 1 OR NOT EXISTS (
            SELECT 1 FROM identity.users
            WHERE user_name = 'ims-e2e-admin' AND must_change_password AND is_active
        ) THEN
        RAISE EXCEPTION 'This fixture requires a fresh disposable IMS UI database and the synthetic bootstrap account.';
    END IF;
END $$;

-- Use the existing synthetic bootstrap hash so the test operator supplies only one temporary password.
INSERT INTO identity.users (id, user_name, normalized_user_name, display_name, is_active,
    authorization_version, must_change_password, created_at, updated_at, password_hash,
    security_stamp, concurrency_stamp, email_confirmed, phone_number_confirmed, two_factor_enabled,
    lockout_enabled, access_failed_count)
SELECT gen_random_uuid(), fixture.user_name, upper(fixture.user_name), fixture.display_name, true,
    1, false, now(), now(), bootstrap.password_hash, gen_random_uuid()::text, gen_random_uuid()::text,
    false, false, false, true, 0
FROM identity.users AS bootstrap
CROSS JOIN (VALUES
    ('ims-e2e-operational', 'Synthetic Operational Viewer'),
    ('ims-e2e-combined', 'Synthetic Combined Viewer'),
    ('ims-e2e-manager', 'Synthetic Factory Manager'),
    ('ims-e2e-viewer', 'Synthetic Staff Viewer'),
    ('ims-e2e-reviewer', 'Synthetic Management Approver'),
    ('ims-e2e-non-job', 'Synthetic Internal Stock Operator'),
    ('ims-e2e-dual', 'Synthetic Preparer and Approver'),
    ('ims-e2e-recon-operator', 'Synthetic Reconciliation Operator'),
    ('ims-e2e-recon-reviewer', 'Synthetic Reconciliation Reviewer'),
    ('ims-e2e-recon-dual', 'Synthetic Reconciliation Preparer and Approver'),
    ('ims-e2e-ctl-operator', 'Synthetic Stock Control Operator'),
    ('ims-e2e-ctl-director', 'Synthetic Appointed Stock Control Reviewer'),
    ('ims-e2e-inventory-admin', 'Synthetic Inventory Access Administrator')
) AS fixture(user_name, display_name)
WHERE bootstrap.user_name = 'ims-e2e-admin';

INSERT INTO identity.user_roles (user_id, role_id)
SELECT staff.id, assigned_role.id
FROM (VALUES
    ('ims-e2e-operational', 'OPERATIONAL_VIEWER'),
    ('ims-e2e-combined', 'OPERATIONAL_VIEWER'),
    ('ims-e2e-combined', 'STAFF_VIEWER'),
    ('ims-e2e-manager', 'FACTORY_MANAGER'),
    ('ims-e2e-viewer', 'STAFF_VIEWER'),
    ('ims-e2e-reviewer', 'MANAGEMENT_APPROVER'),
    ('ims-e2e-non-job', 'MANAGEMENT_APPROVER'),
    ('ims-e2e-dual', 'FACTORY_MANAGER'),
    ('ims-e2e-dual', 'MANAGEMENT_APPROVER'),
    ('ims-e2e-recon-operator', 'FACTORY_MANAGER'),
    ('ims-e2e-recon-reviewer', 'MANAGEMENT_APPROVER'),
    ('ims-e2e-recon-dual', 'FACTORY_MANAGER'),
    ('ims-e2e-recon-dual', 'MANAGEMENT_APPROVER'),
    ('ims-e2e-ctl-operator', 'FACTORY_MANAGER'),
    ('ims-e2e-ctl-director', 'MANAGEMENT_APPROVER'),
    ('ims-e2e-ctl-director', 'STAFF_VIEWER'),
    ('ims-e2e-inventory-admin', 'SYSTEM_ADMIN')
) AS fixture(user_name, role_code)
JOIN identity.users AS staff ON staff.user_name = fixture.user_name
JOIN identity.roles AS assigned_role ON assigned_role.code = fixture.role_code;

INSERT INTO identity.stock_control_appointments (id, user_id, permission_key, authority_reference, appointed_at)
SELECT gen_random_uuid(), staff.id, fixture.permission_key, 'Synthetic IMS-022 engineering fixture', statement_timestamp()
FROM (VALUES
    ('ims-e2e-ctl-operator', 'stock.writeoff.request'),
    ('ims-e2e-ctl-operator', 'stock.postissuewaste.request'),
    ('ims-e2e-ctl-director', 'controls.director.decide')
) AS fixture(user_name, permission_key)
JOIN identity.users AS staff ON staff.user_name = fixture.user_name;

-- Exercise standard stock writes without job visibility on this disposable fixture only.
DELETE FROM identity.role_permissions AS grant_row
USING identity.roles AS role
WHERE grant_row.role_id = role.id AND role.code = 'MANAGEMENT_APPROVER' AND grant_row.permission_key = 'jobs.read';

INSERT INTO identity.role_permissions (role_id, permission_key)
SELECT role.id, permission.key
FROM identity.roles AS role
CROSS JOIN (VALUES ('stock.issue.post'), ('stock.return.post')) AS permission(key)
WHERE role.code = 'MANAGEMENT_APPROVER'
ON CONFLICT DO NOTHING;

COMMIT;
