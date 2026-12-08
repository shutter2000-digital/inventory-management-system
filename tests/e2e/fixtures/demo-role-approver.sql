\set ON_ERROR_STOP on
BEGIN;

DO $$
BEGIN
    IF current_database() <> 'ims_demo' OR (SELECT count(*) FROM identity.users) <> 1
        OR NOT EXISTS (
            SELECT 1 FROM identity.users
            WHERE user_name = 'demo-admin' AND must_change_password AND is_active
        ) THEN
        RAISE EXCEPTION 'Demo role fixture requires a fresh ims_demo database and synthetic demo-admin.';
    END IF;
END $$;

WITH reviewer AS (
    INSERT INTO identity.users (id, user_name, normalized_user_name, display_name, is_active,
        authorization_version, must_change_password, created_at, updated_at, password_hash,
        security_stamp, concurrency_stamp, email_confirmed, phone_number_confirmed, two_factor_enabled,
        lockout_enabled, access_failed_count)
    SELECT gen_random_uuid(), 'demo-approver', 'DEMO-APPROVER', 'Demo Management Approver', true, 1, true,
        now(), now(), password_hash, gen_random_uuid()::text, gen_random_uuid()::text,
        false, false, false, true, 0
    FROM identity.users WHERE user_name = 'demo-admin'
    RETURNING id
)
INSERT INTO identity.user_roles (user_id, role_id)
SELECT reviewer.id, roles.id
FROM reviewer CROSS JOIN identity.roles AS roles
WHERE roles.code = 'MANAGEMENT_APPROVER';

COMMIT;
