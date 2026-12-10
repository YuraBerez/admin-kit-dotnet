DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM pg_namespace WHERE nspname = 'admin') THEN
        CREATE SCHEMA admin;
    END IF;
END $EF$;
CREATE TABLE IF NOT EXISTS admin.__migrations_history (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___migrations_history" PRIMARY KEY ("MigrationId")
);

START TRANSACTION;
DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM pg_namespace WHERE nspname = 'admin') THEN
        CREATE SCHEMA admin;
    END IF;
END $EF$;

CREATE TABLE admin.settings (
    key text NOT NULL,
    value jsonb NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    updated_by text NOT NULL,
    CONSTRAINT pk_settings PRIMARY KEY (key)
);

INSERT INTO admin.__migrations_history ("MigrationId", "ProductVersion")
VALUES ('20261204100703_InitialCreate', '<efversion>');

COMMIT;

START TRANSACTION;
CREATE TABLE admin.admins (
    id uuid NOT NULL,
    email text NOT NULL,
    normalized_email text NOT NULL,
    display_name text NOT NULL,
    password_hash text NOT NULL,
    password_changed_at timestamp with time zone NOT NULL,
    security_stamp text NOT NULL,
    totp_secret bytea,
    totp_pending_secret bytea,
    totp_last_time_step bigint,
    mfa_enabled boolean NOT NULL,
    pending_sign_in_hash bytea,
    pending_sign_in_step text,
    access_failed_count integer NOT NULL,
    lockout_end timestamp with time zone,
    is_active boolean NOT NULL,
    deactivated_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    created_by text NOT NULL,
    last_sign_in_at timestamp with time zone,
    version integer NOT NULL,
    CONSTRAINT pk_admins PRIMARY KEY (id)
);

CREATE TABLE admin.data_protection_keys (
    id integer GENERATED ALWAYS AS IDENTITY,
    friendly_name text,
    xml text NOT NULL,
    CONSTRAINT pk_data_protection_keys PRIMARY KEY (id)
);

CREATE TABLE admin.admin_invitations (
    id uuid NOT NULL,
    email text NOT NULL,
    normalized_email text NOT NULL,
    role_ids uuid[] NOT NULL,
    token_hash bytea NOT NULL,
    created_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    created_by uuid,
    accepted_at timestamp with time zone,
    accepted_admin_id uuid,
    revoked_at timestamp with time zone,
    revoked_by text,
    CONSTRAINT pk_admin_invitations PRIMARY KEY (id),
    CONSTRAINT fk_admin_invitations_admins_created_by FOREIGN KEY (created_by) REFERENCES admin.admins (id) ON DELETE SET NULL
);

CREATE TABLE admin.admin_recovery_codes (
    id uuid NOT NULL,
    admin_id uuid NOT NULL,
    code_hash bytea NOT NULL,
    created_at timestamp with time zone NOT NULL,
    used_at timestamp with time zone,
    CONSTRAINT pk_admin_recovery_codes PRIMARY KEY (id),
    CONSTRAINT fk_admin_recovery_codes_admins_admin_id FOREIGN KEY (admin_id) REFERENCES admin.admins (id) ON DELETE CASCADE
);

CREATE TABLE admin.admin_tokens (
    id uuid NOT NULL,
    purpose text NOT NULL,
    admin_id uuid,
    token_hash bytea NOT NULL,
    created_at timestamp with time zone NOT NULL,
    created_by text NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    used_at timestamp with time zone,
    CONSTRAINT pk_admin_tokens PRIMARY KEY (id),
    CONSTRAINT ck_admin_tokens_purpose CHECK (purpose IN ('setup', 'password_reset')),
    CONSTRAINT fk_admin_tokens_admins_admin_id FOREIGN KEY (admin_id) REFERENCES admin.admins (id) ON DELETE CASCADE
);

CREATE INDEX ix_admin_invitations_created_by ON admin.admin_invitations (created_by);

CREATE UNIQUE INDEX ix_admin_invitations_normalized_email ON admin.admin_invitations (normalized_email) WHERE accepted_at IS NULL AND revoked_at IS NULL;

CREATE UNIQUE INDEX ix_admin_invitations_token_hash ON admin.admin_invitations (token_hash);

CREATE UNIQUE INDEX ix_admin_recovery_codes_admin_id_code_hash ON admin.admin_recovery_codes (admin_id, code_hash);

CREATE INDEX ix_admin_tokens_admin_id ON admin.admin_tokens (admin_id);

CREATE UNIQUE INDEX ix_admin_tokens_token_hash ON admin.admin_tokens (token_hash);

CREATE UNIQUE INDEX ix_admins_normalized_email ON admin.admins (normalized_email);

INSERT INTO admin.__migrations_history ("MigrationId", "ProductVersion")
VALUES ('20261204110842_Admins', '<efversion>');

COMMIT;

START TRANSACTION;
CREATE TABLE admin.roles (
    id uuid NOT NULL,
    name text NOT NULL,
    normalized_name text NOT NULL,
    description text,
    kind text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    updated_by text NOT NULL,
    version integer NOT NULL,
    code_removed_at timestamp with time zone,
    CONSTRAINT pk_roles PRIMARY KEY (id),
    CONSTRAINT ck_roles_kind CHECK (kind IN ('built_in', 'code', 'custom'))
);

CREATE TABLE admin.admin_roles (
    admin_id uuid NOT NULL,
    role_id uuid NOT NULL,
    assigned_at timestamp with time zone NOT NULL,
    assigned_by text NOT NULL,
    CONSTRAINT pk_admin_roles PRIMARY KEY (admin_id, role_id),
    CONSTRAINT fk_admin_roles_admins_admin_id FOREIGN KEY (admin_id) REFERENCES admin.admins (id) ON DELETE CASCADE,
    CONSTRAINT fk_admin_roles_roles_role_id FOREIGN KEY (role_id) REFERENCES admin.roles (id) ON DELETE RESTRICT
);

CREATE TABLE admin.role_permissions (
    role_id uuid NOT NULL,
    permission text NOT NULL,
    CONSTRAINT pk_role_permissions PRIMARY KEY (role_id, permission),
    CONSTRAINT fk_role_permissions_roles_role_id FOREIGN KEY (role_id) REFERENCES admin.roles (id) ON DELETE CASCADE
);

INSERT INTO admin.roles (id, code_removed_at, created_at, description, kind, name, normalized_name, updated_at, updated_by, version)
VALUES ('00000000-0000-0000-0000-000000000001', NULL, TIMESTAMPTZ '2026-01-01T00:00:00+00:00', 'Every permission.', 'built_in', 'SuperAdmin', 'SUPERADMIN', TIMESTAMPTZ '2026-01-01T00:00:00+00:00', 'system:migrate', 1);

INSERT INTO admin.roles (id, code_removed_at, created_at, description, kind, name, normalized_name, updated_at, updated_by, version)
VALUES ('00000000-0000-0000-0000-000000000002', NULL, TIMESTAMPTZ '2026-01-01T00:00:00+00:00', 'The permissions that modules grant to Admin.', 'built_in', 'Admin', 'ADMIN', TIMESTAMPTZ '2026-01-01T00:00:00+00:00', 'system:migrate', 1);

INSERT INTO admin.roles (id, code_removed_at, created_at, description, kind, name, normalized_name, updated_at, updated_by, version)
VALUES ('00000000-0000-0000-0000-000000000003', NULL, TIMESTAMPTZ '2026-01-01T00:00:00+00:00', 'The permissions that modules grant to Manager.', 'built_in', 'Manager', 'MANAGER', TIMESTAMPTZ '2026-01-01T00:00:00+00:00', 'system:migrate', 1);

INSERT INTO admin.admin_roles (admin_id, role_id, assigned_at, assigned_by)
SELECT a.id, '00000000-0000-0000-0000-000000000001', now(), 'system:migrate'
FROM admin.admins a
WHERE NOT EXISTS (SELECT 1 FROM admin.admin_roles r WHERE r.admin_id = a.id);

CREATE INDEX ix_admin_roles_role_id ON admin.admin_roles (role_id);

CREATE UNIQUE INDEX ix_roles_normalized_name ON admin.roles (normalized_name);

INSERT INTO admin.__migrations_history ("MigrationId", "ProductVersion")
VALUES ('20261204121035_Roles', '<efversion>');

COMMIT;

START TRANSACTION;
CREATE TABLE admin.code_role_sync (
    id integer NOT NULL,
    process_started_at timestamp with time zone NOT NULL,
    roles_hash text NOT NULL,
    synced_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_code_role_sync PRIMARY KEY (id),
    CONSTRAINT ck_code_role_sync_single_row CHECK (id = 1)
);

INSERT INTO admin.__migrations_history ("MigrationId", "ProductVersion")
VALUES ('20261204124542_CodeRoleSync', '<efversion>');

COMMIT;

START TRANSACTION;
CREATE TABLE admin.audit_entries (
    id bigint GENERATED ALWAYS AS IDENTITY,
    occurred_at timestamp with time zone NOT NULL DEFAULT (now()),
    actor_kind character varying(10) NOT NULL,
    actor_id character varying(200) NOT NULL,
    actor_name character varying(200) NOT NULL,
    ip inet,
    action character varying(100) NOT NULL,
    module character varying(50) NOT NULL,
    target_type character varying(100) NOT NULL,
    target_id character varying(200),
    outcome character varying(10) NOT NULL,
    attempt_id bigint,
    before jsonb,
    after jsonb,
    reason character varying(1000),
    correlation_id character varying(100) NOT NULL,
    CONSTRAINT pk_audit_entries PRIMARY KEY (id),
    CONSTRAINT ck_audit_entries_action CHECK (action ~ '^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*){1,3}$'),
    CONSTRAINT ck_audit_entries_actor_kind CHECK (actor_kind IN ('admin', 'system', 'anonymous')),
    CONSTRAINT ck_audit_entries_outcome CHECK (outcome IN ('succeeded', 'failed', 'attempted'))
);

CREATE INDEX ix_audit_entries_actor_id_id ON admin.audit_entries (actor_id, id);

CREATE INDEX ix_audit_entries_attempt_id ON admin.audit_entries (attempt_id) WHERE attempt_id IS NOT NULL;

CREATE INDEX ix_audit_entries_correlation_id ON admin.audit_entries (correlation_id);

CREATE INDEX ix_audit_entries_module_action_id ON admin.audit_entries (module, action, id);

CREATE INDEX ix_audit_entries_occurred_at_id ON admin.audit_entries (occurred_at, id);

CREATE INDEX ix_audit_entries_target_type_target_id_id ON admin.audit_entries (target_type, target_id, id);

CREATE FUNCTION admin.audit_entries_guard() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    NEW.id := nextval(pg_get_serial_sequence('admin.audit_entries', 'id'));
    NEW.occurred_at := now();
    RETURN NEW;
  ELSIF TG_OP = 'UPDATE' THEN
    RAISE EXCEPTION 'admin.audit_entries is append-only: UPDATE is not allowed'
      USING ERRCODE = '42501';
  ELSIF TG_OP = 'DELETE' THEN
    IF OLD.occurred_at > now() - interval '90 days' THEN
      RAISE EXCEPTION 'admin.audit_entries: an entry newer than 90 days cannot be deleted'
        USING ERRCODE = '42501';
    END IF;
    RETURN OLD;
  ELSE
    RAISE EXCEPTION 'admin.audit_entries is append-only: TRUNCATE is not allowed'
      USING ERRCODE = '42501';
  END IF;
END $$;

CREATE TRIGGER audit_entries_insert BEFORE INSERT ON admin.audit_entries
  FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
CREATE TRIGGER audit_entries_update BEFORE UPDATE ON admin.audit_entries
  FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
CREATE TRIGGER audit_entries_delete BEFORE DELETE ON admin.audit_entries
  FOR EACH ROW EXECUTE FUNCTION admin.audit_entries_guard();
CREATE TRIGGER audit_entries_truncate BEFORE TRUNCATE ON admin.audit_entries
  FOR EACH STATEMENT EXECUTE FUNCTION admin.audit_entries_guard();

INSERT INTO admin.__migrations_history ("MigrationId", "ProductVersion")
VALUES ('20261204130916_Audit', '<efversion>');

COMMIT;

