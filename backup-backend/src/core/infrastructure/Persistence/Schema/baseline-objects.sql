SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET transaction_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;

SET search_path = public;

SET default_tablespace = '';

SET default_table_access_method = heap;




CREATE TABLE public.agent_logs (
    "Id" uuid NOT NULL,
    "TenantId" uuid NOT NULL,
    "AgentId" uuid NOT NULL,
    "Timestamp" timestamp with time zone NOT NULL,
    "ReceivedAt" timestamp with time zone DEFAULT now() NOT NULL,
    "Code" character varying(40) NOT NULL,
    "Message" character varying(100) NOT NULL,
    "Level" character varying(20) NOT NULL,
    "JobId" uuid,
    "RunId" uuid
);


ALTER TABLE public.agent_logs OWNER TO backup_platform_owner;

CREATE TABLE public.central_upload_sessions (
    "Id" uuid NOT NULL,
    "TenantId" uuid NOT NULL,
    "AttemptId" uuid NOT NULL,
    "ReservationId" uuid NOT NULL,
    "State" text NOT NULL,
    "TemporaryKey" text NOT NULL,
    "FinalKey" text NOT NULL,
    "BytesWritten" bigint DEFAULT 0 NOT NULL,
    "Checksum" text,
    "SizeBytes" bigint,
    "LeaseUntil" timestamp with time zone NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "UpdatedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "central_upload_sessions_BytesWritten_check" CHECK (("BytesWritten" >= 0)),
    CONSTRAINT "central_upload_sessions_State_check" CHECK (("State" = ANY (ARRAY['Open'::text, 'Publishing'::text, 'Published'::text, 'Aborted'::text, 'Expired'::text]))),
    CONSTRAINT ck_central_upload_evidence CHECK (((("State" = 'Published'::text) AND ("SizeBytes" IS NOT NULL) AND ("SizeBytes" > 0) AND ("Checksum" IS NOT NULL) AND ("Checksum" ~ '^[0-9a-f]{64}$'::text)) OR (("State" <> 'Published'::text) AND ("SizeBytes" IS NULL) AND ("Checksum" IS NULL))))
);


ALTER TABLE public.central_upload_sessions OWNER TO backup_platform_owner;



CREATE UNIQUE INDEX IF NOT EXISTS ux_tenants_name ON public.tenants USING btree (lower("Name"));

CREATE UNIQUE INDEX IF NOT EXISTS ux_central_upload_reservation_identity ON public.quota_reservations USING btree ("RunId", "TenantId");

CREATE UNIQUE INDEX IF NOT EXISTS ux_central_upload_attempt_identity ON public.backup_run_attempts USING btree ("Id", "TenantId", "RunId");

ALTER TABLE ONLY public.agent_logs
    ADD CONSTRAINT agent_logs_pkey PRIMARY KEY ("TenantId", "AgentId", "Id");

ALTER TABLE ONLY public.central_upload_sessions
    ADD CONSTRAINT central_upload_sessions_pkey PRIMARY KEY ("Id");

CREATE INDEX IF NOT EXISTS "IX_agent_logs_received" ON public.agent_logs USING btree ("ReceivedAt");

CREATE INDEX IF NOT EXISTS "IX_agent_logs_tenant_time" ON public.agent_logs USING btree ("TenantId", "Timestamp" DESC);

CREATE INDEX IF NOT EXISTS ix_backup_run_attempts_capacity_lease ON public.backup_run_attempts USING btree ("LeaseExpiresAt") WHERE ("Status" = ANY (ARRAY[2, 3]));

CREATE INDEX IF NOT EXISTS ix_central_upload_recovery ON public.central_upload_sessions USING btree ("LeaseUntil") WHERE ("State" = ANY (ARRAY['Open'::text, 'Publishing'::text]));

CREATE UNIQUE INDEX IF NOT EXISTS ux_central_upload_active_reservation ON public.central_upload_sessions USING btree ("ReservationId") WHERE ("State" = ANY (ARRAY['Open'::text, 'Publishing'::text]));

CREATE UNIQUE INDEX IF NOT EXISTS ux_central_upload_published_attempt ON public.central_upload_sessions USING btree ("AttemptId") WHERE ("State" = 'Published'::text);

ALTER TABLE ONLY public.backup_chains
    ADD CONSTRAINT "FK_backup_chains_agents_AgentId_TenantId" FOREIGN KEY ("AgentId", "TenantId") REFERENCES public.agents("Id", "TenantId") ON DELETE RESTRICT;

ALTER TABLE ONLY public.backup_destination_outcomes
    ADD CONSTRAINT "FK_backup_destination_outcomes_backup_runs_RunId_TenantId" FOREIGN KEY ("RunId", "TenantId") REFERENCES public.backup_runs("Id", "TenantId") ON DELETE RESTRICT;

ALTER TABLE ONLY public.backup_replicas
    ADD CONSTRAINT "FK_backup_replicas_agents_OwningAgentId_TenantId" FOREIGN KEY ("OwningAgentId", "TenantId") REFERENCES public.agents("Id", "TenantId") ON DELETE RESTRICT;

ALTER TABLE ONLY public.central_upload_sessions
    ADD CONSTRAINT "central_upload_sessions_TenantId_fkey" FOREIGN KEY ("TenantId") REFERENCES public.tenants("Id") ON DELETE RESTRICT;

ALTER TABLE ONLY public.central_upload_sessions
    ADD CONSTRAINT fk_central_upload_attempt FOREIGN KEY ("AttemptId", "TenantId", "ReservationId") REFERENCES public.backup_run_attempts("Id", "TenantId", "RunId") ON DELETE RESTRICT;

ALTER TABLE ONLY public.central_upload_sessions
    ADD CONSTRAINT fk_central_upload_reservation FOREIGN KEY ("ReservationId", "TenantId") REFERENCES public.quota_reservations("RunId", "TenantId") ON DELETE RESTRICT;

ALTER TABLE ONLY public.notification_deliveries
    ADD CONSTRAINT fk_notification_delivery_event_tenant FOREIGN KEY ("EventId", "TenantId") REFERENCES public.notification_events("Id", "TenantId") ON DELETE CASCADE;

ALTER TABLE ONLY public.user_notifications
    ADD CONSTRAINT fk_user_notification_event_tenant FOREIGN KEY ("EventId", "TenantId") REFERENCES public.notification_events("Id", "TenantId") ON DELETE CASCADE;






ALTER TABLE ONLY public."notification_events" ADD CONSTRAINT ck_notification_events_id CHECK (("Id" <> '00000000-0000-0000-0000-000000000000'::uuid));

ALTER TABLE ONLY public."notification_events" ADD CONSTRAINT ck_notification_events_tenant CHECK ((("TenantId" IS NULL) OR ("TenantId" <> '00000000-0000-0000-0000-000000000000'::uuid)));

ALTER TABLE ONLY public."restore_replica_pins" ADD CONSTRAINT ck_restore_replica_pins_ordinal CHECK (("Ordinal" >= 1));



ALTER TABLE ONLY public.login_throttle_entries ALTER COLUMN "Kind" SET DEFAULT ''::character varying;

ALTER TABLE ONLY public.login_throttle_entries ALTER COLUMN "LastFailureAt" SET DEFAULT '-infinity'::timestamp with time zone;

ALTER TABLE ONLY public.login_throttle_entries ALTER COLUMN "Scope" SET DEFAULT ''::character varying;

ALTER TABLE ONLY public.platform_alert_conditions ALTER COLUMN "LastNotifiedCount" SET DEFAULT 0;

ALTER TABLE ONLY public.quota_reservations ALTER COLUMN "Measured" SET DEFAULT false;

ALTER TABLE ONLY public.restore_replica_pins ALTER COLUMN "Ordinal" SET DEFAULT 1;

ALTER TABLE ONLY public.tenant_storage_usage ALTER COLUMN "PackageEnforced" SET DEFAULT false;

ALTER TABLE ONLY public.tenants ALTER COLUMN "BackupDeletionPaused" SET DEFAULT false;

ALTER TABLE ONLY public.user_sessions ALTER COLUMN "AuthenticationState" SET DEFAULT 0;

ALTER TABLE ONLY public.user_sessions ALTER COLUMN "CreatedAt" SET DEFAULT '-infinity'::timestamp with time zone;

ALTER TABLE ONLY public.user_sessions ALTER COLUMN "Device" SET DEFAULT ''::character varying;

ALTER TABLE ONLY public.user_sessions ALTER COLUMN "IpAddress" SET DEFAULT ''::character varying;

ALTER TABLE ONLY public.user_sessions ALTER COLUMN "RememberMe" SET DEFAULT false;



CREATE FUNCTION public.backup_attempt_capacity() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW."Status" IN (2, 3) THEN
            INSERT INTO public.backup_capacity_reservations ("AttemptId", "TenantId", "AgentId", "ReservedAt")
            VALUES (NEW."Id", NEW."TenantId", NEW."AgentId", now()) ON CONFLICT ("AttemptId") DO NOTHING;
        END IF;
    ELSIF NEW."Status" IS DISTINCT FROM OLD."Status" THEN
        IF NEW."Status" IN (2, 3) THEN
            IF OLD."Status" NOT IN (2, 3) THEN
                INSERT INTO public.backup_capacity_reservations ("AttemptId", "TenantId", "AgentId", "ReservedAt")
                VALUES (NEW."Id", NEW."TenantId", NEW."AgentId", now()) ON CONFLICT ("AttemptId") DO NOTHING;
            END IF;
        ELSE
            DELETE FROM public.backup_capacity_reservations WHERE "AttemptId" = NEW."Id";
        END IF;
    END IF;
    RETURN NULL;
END
$$;


ALTER FUNCTION public.backup_attempt_capacity() OWNER TO backup_platform_owner;


CREATE FUNCTION public.backup_attempt_terminal_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF OLD."Status" IN (4,5,6,7) AND (NEW."Status" IS DISTINCT FROM OLD."Status"
        OR NEW."TerminalReason" IS DISTINCT FROM OLD."TerminalReason"
        OR NEW."CompletedAt" IS DISTINCT FROM OLD."CompletedAt") THEN
        RAISE EXCEPTION 'A terminal backup attempt is immutable.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.backup_attempt_terminal_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.backup_capacity_reservation_account() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE
    delta integer := CASE WHEN TG_OP = 'INSERT' THEN 1 ELSE -1 END;
    target_tenant uuid := CASE WHEN TG_OP = 'INSERT' THEN NEW."TenantId" ELSE OLD."TenantId" END;
    target_agent uuid := CASE WHEN TG_OP = 'INSERT' THEN NEW."AgentId" ELSE OLD."AgentId" END;
    no_scope uuid := '00000000-0000-0000-0000-000000000000';
BEGIN
    BEGIN
        INSERT INTO public.backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
        VALUES ('global', no_scope, no_scope, 0, now()) ON CONFLICT ("Scope", "TenantId", "AgentId") DO NOTHING;
        UPDATE public.backup_capacity_counters SET "Held" = GREATEST("Held" + delta, 0), "UpdatedAt" = now()
        WHERE "Scope" = 'global' AND "TenantId" = no_scope AND "AgentId" = no_scope;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'The global capacity counter could not be updated; capacity reservation changes must run as a platform operation.';
        END IF;
    EXCEPTION WHEN insufficient_privilege THEN
        RAISE EXCEPTION 'The global capacity counter is not writable in this session; capacity reservation changes must run as a platform operation.';
    END;
    INSERT INTO public.backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
    VALUES ('tenant', target_tenant, no_scope, 0, now()) ON CONFLICT ("Scope", "TenantId", "AgentId") DO NOTHING;
    UPDATE public.backup_capacity_counters SET "Held" = GREATEST("Held" + delta, 0), "UpdatedAt" = now()
    WHERE "Scope" = 'tenant' AND "TenantId" = target_tenant AND "AgentId" = no_scope;
    INSERT INTO public.backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
    VALUES ('agent', target_tenant, target_agent, 0, now()) ON CONFLICT ("Scope", "TenantId", "AgentId") DO NOTHING;
    UPDATE public.backup_capacity_counters SET "Held" = GREATEST("Held" + delta, 0), "UpdatedAt" = now()
    WHERE "Scope" = 'agent' AND "TenantId" = target_tenant AND "AgentId" = target_agent;
    RETURN NULL;
END
$$;


ALTER FUNCTION public.backup_capacity_reservation_account() OWNER TO backup_platform_owner;


CREATE FUNCTION public.backup_occurrence_immutable() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    RAISE EXCEPTION 'A decided schedule occurrence is immutable.' USING ERRCODE = '23514';
END $$;


ALTER FUNCTION public.backup_occurrence_immutable() OWNER TO backup_platform_owner;


CREATE FUNCTION public.backup_replica_pin_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM restore_replica_pins WHERE "ReplicaId" = NEW."Id" AND "ReleasedAt" IS NULL)
       OR EXISTS (SELECT 1 FROM download_sessions WHERE "ReplicaId" = NEW."Id" AND "TenantId" = NEW."TenantId"
           AND "ReleasedAt" IS NULL AND "ExpiresAt" > clock_timestamp()
           AND ("LeaseExpiresAt" IS NULL OR "LeaseExpiresAt" > clock_timestamp()))
       OR EXISTS (SELECT 1 FROM replica_repair_operations WHERE "SourceReplicaId" = NEW."Id" AND "TenantId" = NEW."TenantId"
           AND "Status" IN ('Pending', 'InProgress')) THEN
        RAISE EXCEPTION 'A pinned replica cannot begin its physical deletion.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;


ALTER FUNCTION public.backup_replica_pin_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.backup_run_terminal_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF NEW."Status" IS DISTINCT FROM OLD."Status" AND (OLD."Status" IN (4,6) OR (OLD."Status" IN (5,7) AND NEW."Status" <> 1)) THEN
        RAISE EXCEPTION 'A terminal backup run cannot change state.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.backup_run_terminal_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.download_lifecycle_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF OLD."ReleasedAt" IS NOT NULL OR NEW."ArtifactId" <> OLD."ArtifactId"
       OR NEW."TenantId" <> OLD."TenantId" OR NEW."UserId" <> OLD."UserId" OR NEW."ExpiresAt" < OLD."ExpiresAt"
       
       OR NEW."Checksum" IS DISTINCT FROM OLD."Checksum" OR NEW."SizeBytes" IS DISTINCT FROM OLD."SizeBytes"
       OR ((OLD."ExpiresAt" <= clock_timestamp() OR OLD."LeaseExpiresAt" <= clock_timestamp()) AND NEW."ReleasedAt" IS NULL) THEN
        RAISE EXCEPTION 'A released or expired download cannot reacquire its hold.' USING ERRCODE = '23514';
    END IF;
    IF NEW."ReplicaId" IS DISTINCT FROM OLD."ReplicaId" AND
       (OLD."State" NOT IN ('Ready', 'Streaming') OR NEW."State" IS DISTINCT FROM OLD."State"
        OR OLD."TransferredBytes" <> 0 OR NEW."TransferredBytes" <> 0 OR NEW."ReleasedAt" IS NOT NULL
        OR NEW."ExpiresAt" IS DISTINCT FROM OLD."ExpiresAt" OR NEW."Filename" IS DISTINCT FROM OLD."Filename"
        OR NEW."CreatedAt" IS DISTINCT FROM OLD."CreatedAt"
        OR NEW."LeaseOwner" IS DISTINCT FROM OLD."LeaseOwner" OR NEW."LeaseExpiresAt" IS DISTINCT FROM OLD."LeaseExpiresAt") THEN
        RAISE EXCEPTION 'A download source can change only before transfer under its live lease.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.download_lifecycle_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.download_replica_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE
    replica backup_replicas%ROWTYPE;
    artifact backup_artifacts%ROWTYPE;
BEGIN
    SELECT * INTO artifact FROM backup_artifacts WHERE "Id" = NEW."ArtifactId" AND "TenantId" = NEW."TenantId" FOR NO KEY UPDATE;
    SELECT * INTO replica FROM backup_replicas WHERE "Id" = NEW."ReplicaId" AND "TenantId" = NEW."TenantId" AND "ArtifactId" = NEW."ArtifactId" FOR UPDATE;
    IF replica."Id" IS NULL OR artifact."Id" IS NULL OR replica."Status" <> 'Available' OR replica."VerificationState" <> 'Verified'
       OR replica."Checksum" IS DISTINCT FROM artifact."ArtifactChecksum" OR replica."SizeBytes" IS DISTINCT FROM artifact."SizeBytes"
       OR artifact."ChecksumAlgorithm" <> 'sha256' OR NEW."Checksum" IS DISTINCT FROM artifact."ArtifactChecksum"
       OR NEW."SizeBytes" IS DISTINCT FROM artifact."SizeBytes"
       OR NEW."StorageProvider" IS DISTINCT FROM replica."StorageProvider" OR NEW."StorageTarget" IS DISTINCT FROM replica."StorageTarget"
       OR NEW."Key" IS DISTINCT FROM replica."Key"
       OR NEW."AgentId" IS DISTINCT FROM (CASE WHEN replica."ExecutionLocation" = 'Agent' THEN replica."OwningAgentId"
                                               WHEN TG_OP = 'INSERT' AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3') THEN NEW."AgentId"
                                               ELSE NULL END)
       OR (replica."ExecutionLocation" <> 'Agent' AND TG_OP = 'INSERT' AND replica."StorageProvider" IN ('sftp', 'google-drive', 's3') AND NEW."AgentId" IS NULL)
       OR (TG_OP = 'UPDATE' AND replica."ExecutionLocation" <> 'Backend') THEN
        RAISE EXCEPTION 'An ineligible replica cannot be downloaded.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.download_replica_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.restore_attempt_terminal_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF OLD."Status" IN ('Succeeded','Failed','Cancelled','AgentLost') AND (NEW."Status" IS DISTINCT FROM OLD."Status"
        OR NEW."FailureCode" IS DISTINCT FROM OLD."FailureCode"
        OR NEW."TargetState" IS DISTINCT FROM OLD."TargetState"
        OR NEW."CompletedAt" IS DISTINCT FROM OLD."CompletedAt") THEN
        RAISE EXCEPTION 'A terminal restore attempt is immutable.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.restore_attempt_terminal_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.restore_fallback_operation_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF OLD."Status" <> 'Pending' OR OLD."StartedAt" IS NOT NULL OR OLD."CancellationRequestedAt" IS NOT NULL
       OR NEW."Status" NOT IN ('Pending', 'Leased') OR NEW."StartedAt" IS NOT NULL OR NEW."CancellationRequestedAt" IS NOT NULL THEN
        RAISE EXCEPTION 'A restore source cannot change after handoff.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.restore_fallback_operation_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.restore_fallback_pin_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE
    operation restore_operations%ROWTYPE;
    replica backup_replicas%ROWTYPE;
    expected_artifact uuid;
BEGIN
    IF OLD."ReleasedAt" IS NOT NULL OR NEW."ReleasedAt" IS NOT NULL
       OR NEW."OperationId" IS DISTINCT FROM OLD."OperationId" OR NEW."TenantId" IS DISTINCT FROM OLD."TenantId"
       OR NEW."Ordinal" IS DISTINCT FROM OLD."Ordinal" THEN
        RAISE EXCEPTION 'A released restore pin cannot be moved.' USING ERRCODE = '23514';
    END IF;
    SELECT * INTO operation FROM restore_operations WHERE "Id" = NEW."OperationId" AND "TenantId" = NEW."TenantId";
    SELECT "ArtifactId" INTO expected_artifact FROM restore_parts
        WHERE "OperationId" = NEW."OperationId" AND "TenantId" = NEW."TenantId" AND "Ordinal" = NEW."Ordinal";
    IF expected_artifact IS NULL THEN expected_artifact := operation."ArtifactId"; END IF;
    SELECT * INTO replica FROM backup_replicas WHERE "Id" = NEW."ReplicaId" AND "TenantId" = NEW."TenantId"
        AND "ArtifactId" = expected_artifact FOR UPDATE;
    IF operation."Id" IS NULL OR operation."Status" NOT IN ('Pending', 'Leased') OR operation."StartedAt" IS NOT NULL
       OR operation."CancellationRequestedAt" IS NOT NULL OR replica."Id" IS NULL
       OR replica."Status" NOT IN ('Available', 'DeletePending') OR replica."VerificationState" <> 'Verified' THEN
        RAISE EXCEPTION 'An ineligible restore source cannot be pinned.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.restore_fallback_pin_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.restore_operation_terminal_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF OLD."Status" IN ('Succeeded','Failed','Cancelled','AgentLost') AND (NEW."Status" IS DISTINCT FROM OLD."Status"
        OR NEW."FailureCode" IS DISTINCT FROM OLD."FailureCode"
        OR NEW."TargetState" IS DISTINCT FROM OLD."TargetState"
        OR NEW."CompletedAt" IS DISTINCT FROM OLD."CompletedAt"
        OR NEW."ResultJson" IS DISTINCT FROM OLD."ResultJson") THEN
        RAISE EXCEPTION 'A terminal restore is immutable.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.restore_operation_terminal_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.restore_pin_release_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF OLD."ReleasedAt" IS NOT NULL AND NEW."ReleasedAt" IS DISTINCT FROM OLD."ReleasedAt" THEN
        RAISE EXCEPTION 'A released replica pin cannot change.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.restore_pin_release_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.restore_pin_replica_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE
    replica_status text;
BEGIN
    IF NEW."ReleasedAt" IS NULL THEN
        SELECT "Status" INTO replica_status FROM backup_replicas
            WHERE "Id" = NEW."ReplicaId" AND "TenantId" = NEW."TenantId" FOR UPDATE;
        IF replica_status IN ('Deleting','DeleteFailed','Deleted') THEN
            RAISE EXCEPTION 'A replica that is being or has been deleted cannot be pinned.' USING ERRCODE = '23514';
        END IF;
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.restore_pin_replica_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.tenant_membership_user_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM users WHERE "Id" = NEW."UserId" AND "Role" = 1) THEN
        RAISE EXCEPTION 'A PlatformAdmin cannot have tenant memberships.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.tenant_membership_user_guard() OWNER TO backup_platform_owner;


CREATE FUNCTION public.user_role_membership_guard() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    IF NEW."Role" = 1 AND EXISTS (SELECT 1 FROM tenant_memberships WHERE "UserId" = NEW."Id") THEN
        RAISE EXCEPTION 'A PlatformAdmin cannot have tenant memberships.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $$;


ALTER FUNCTION public.user_role_membership_guard() OWNER TO backup_platform_owner;






CREATE TRIGGER trg_backup_capacity_reservation AFTER INSERT OR DELETE ON public.backup_capacity_reservations FOR EACH ROW EXECUTE FUNCTION public.backup_capacity_reservation_account();

CREATE TRIGGER trg_backup_replica_pin_guard BEFORE UPDATE OF "Status" ON public.backup_replicas FOR EACH ROW WHEN ((((new."Status")::text = ANY (ARRAY[('Deleting'::character varying)::text, ('DeleteFailed'::character varying)::text, ('Deleted'::character varying)::text])) AND ((new."Status")::text IS DISTINCT FROM (old."Status")::text))) EXECUTE FUNCTION public.backup_replica_pin_guard();

CREATE TRIGGER trg_backup_attempt_capacity AFTER INSERT OR UPDATE OF "Status" ON public.backup_run_attempts FOR EACH ROW EXECUTE FUNCTION public.backup_attempt_capacity();

CREATE TRIGGER trg_backup_attempt_terminal_guard BEFORE UPDATE ON public.backup_run_attempts FOR EACH ROW EXECUTE FUNCTION public.backup_attempt_terminal_guard();

CREATE TRIGGER trg_backup_run_terminal_guard BEFORE UPDATE ON public.backup_runs FOR EACH ROW EXECUTE FUNCTION public.backup_run_terminal_guard();

CREATE TRIGGER trg_backup_occurrence_immutable BEFORE UPDATE ON public.backup_schedule_occurrences FOR EACH ROW EXECUTE FUNCTION public.backup_occurrence_immutable();

CREATE TRIGGER trg_download_fallback_replica_guard BEFORE UPDATE OF "ReplicaId" ON public.download_sessions FOR EACH ROW WHEN ((new."ReplicaId" IS DISTINCT FROM old."ReplicaId")) EXECUTE FUNCTION public.download_replica_guard();

CREATE TRIGGER trg_download_lifecycle_guard BEFORE UPDATE ON public.download_sessions FOR EACH ROW EXECUTE FUNCTION public.download_lifecycle_guard();

CREATE TRIGGER trg_download_replica_guard BEFORE INSERT ON public.download_sessions FOR EACH ROW EXECUTE FUNCTION public.download_replica_guard();

CREATE TRIGGER trg_restore_attempt_terminal_guard BEFORE UPDATE ON public.restore_attempts FOR EACH ROW EXECUTE FUNCTION public.restore_attempt_terminal_guard();

CREATE TRIGGER trg_restore_fallback_operation_guard BEFORE UPDATE OF "ReplicaId" ON public.restore_operations FOR EACH ROW WHEN ((new."ReplicaId" IS DISTINCT FROM old."ReplicaId")) EXECUTE FUNCTION public.restore_fallback_operation_guard();

CREATE TRIGGER trg_restore_operation_terminal_guard BEFORE UPDATE ON public.restore_operations FOR EACH ROW EXECUTE FUNCTION public.restore_operation_terminal_guard();

CREATE TRIGGER trg_restore_fallback_replica_guard BEFORE UPDATE OF "ReplicaId" ON public.restore_replica_pins FOR EACH ROW WHEN ((new."ReplicaId" IS DISTINCT FROM old."ReplicaId")) EXECUTE FUNCTION public.restore_fallback_pin_guard();

CREATE TRIGGER trg_restore_pin_release_guard BEFORE UPDATE ON public.restore_replica_pins FOR EACH ROW EXECUTE FUNCTION public.restore_pin_release_guard();

CREATE TRIGGER trg_restore_pin_replica_guard BEFORE INSERT ON public.restore_replica_pins FOR EACH ROW EXECUTE FUNCTION public.restore_pin_replica_guard();

CREATE TRIGGER trg_tenant_membership_user_guard BEFORE INSERT OR UPDATE ON public.tenant_memberships FOR EACH ROW EXECUTE FUNCTION public.tenant_membership_user_guard();

CREATE TRIGGER trg_user_role_membership_guard BEFORE UPDATE OF "Role" ON public.users FOR EACH ROW EXECUTE FUNCTION public.user_role_membership_guard();



INSERT INTO public.quota_policies ("Id", "Key", "Name", "NormalizedName", "Version", "AccountingMode", "IncludedStorageScopes", "EnforcementMode", "WarningThresholdPercent", "CriticalThresholdPercent", "Enabled", "IsDefault", "CreatedAt", "UpdatedAt") VALUES ('14e8fce9-11ed-47a9-aa04-b6ead7a8cd3d', 'default', 'Default (logical, all storage)', 'default (logical, all storage)', 1, 1, '[{"kind": "all"}]', 1, 80, 90, true, true, now(), now());

INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('61ff8c7d-5cf1-5b91-8be8-a9e25d5f53ea', '1 GB', '1 gb', true, 1000000000, NULL, 1, false, NULL, now(), now());

INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('a6a9a7d1-293a-5ec9-a30f-603428c86559', '5 GB', '5 gb', true, 5000000000, NULL, 1, false, NULL, now(), now());

INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('16aeeb9a-192d-518f-861c-fd3e417ca8ec', '10 GB', '10 gb', true, 10000000000, NULL, 1, false, NULL, now(), now());

INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('bd58c99e-3efa-5c02-920c-b54e1230f3e6', '20 GB', '20 gb', true, 20000000000, NULL, 1, false, NULL, now(), now());

INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('0b7f3c52-8d41-5e6a-9c13-7a2e5d4f8b60', '2 GB', '2 gb', true, 2000000000, NULL, 1, false, NULL, now(), now());

INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('d94e2a17-5c08-5b3d-8f61-3e9a7c1d2b45', '50 GB', '50 gb', true, 50000000000, NULL, 1, false, NULL, now(), now());



GRANT USAGE ON SCHEMA public TO backup_platform_runtime;

GRANT USAGE ON SCHEMA quartz TO backup_platform_runtime;

GRANT UPDATE("EmailHandledAt") ON TABLE public.user_notifications TO backup_platform_runtime;

GRANT UPDATE("ReadAt") ON TABLE public.user_notifications TO backup_platform_runtime;

GRANT UPDATE("RecognizedAt") ON TABLE public.user_notifications TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.backup_attempt_capacity() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.backup_attempt_terminal_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.backup_capacity_reservation_account() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.backup_occurrence_immutable() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.backup_replica_pin_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.backup_run_terminal_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.download_lifecycle_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.download_replica_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.restore_attempt_terminal_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.restore_fallback_operation_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.restore_fallback_pin_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.restore_operation_terminal_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.restore_pin_release_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.restore_pin_replica_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.tenant_membership_user_guard() TO backup_platform_runtime;

GRANT ALL ON FUNCTION public.user_role_membership_guard() TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.account_email_tokens TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.agent_capabilities TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.agent_connectivity TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.agent_credentials TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.agent_enrollment_tokens TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.agent_logs TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.agents TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.audit_events TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_artifacts TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_capacity_counters TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_capacity_reservations TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_chains TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_deletion_records TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_destination_outcomes TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_jobs TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_lifecycle_facts TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_plan_entries TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_replicas TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_run_attempts TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_runs TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_schedule_occurrences TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_shares TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_storage_cleanups TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.backup_transfer_leases TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.bandwidth_profile_assignments TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.bandwidth_profiles TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.central_upload_sessions TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.demo_request_email_optins TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.demo_requests TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.discovery_agent_states TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.discovery_databases TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.discovery_instances TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.download_sessions TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.google_drive_file_metadata TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.google_drive_oauth_states TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.google_drive_staging_reservations TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.job_credential_claims TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.known_sign_ins TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.login_throttle_entries TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.notification_channels TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.notification_conditions TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.notification_deliveries TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.notification_events TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.notification_history_settings TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.notification_policies TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.notification_transport_settings TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.passkey_challenges TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.passkey_credentials TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.password_credentials TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.plans TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_agent_settings TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_alert_conditions TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_alert_deliveries TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_alert_settings TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_audit_retention_settings TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_failed_run_digest_entries TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_failed_run_digest_state TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.platform_secrets TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.quota_policies TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.quota_reservations TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.recovery_codes TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.replica_repair_operations TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.replica_repair_refusals TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.restore_attempts TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.restore_operations TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.restore_parts TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.restore_plan_prechecks TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.restore_replica_pins TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.storage_areas TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.storage_capacity_snapshots TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.storage_capacity_tasks TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.storage_connections TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenant_agent_enrollment_policies TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenant_memberships TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenant_recovery_keys TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenant_storage_usage TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenant_subscriptions TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenant_wrap_keys TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.tenants TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.totp_credentials TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.transfer_checkpoints TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.transfer_schedule_windows TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.upload_bandwidth_grants TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.upload_bandwidth_limits TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE ON TABLE public.user_notifications TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.user_sessions TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.users TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.workspace_fences TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.workspace_mount_access TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.workspace_moves TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE public.workspace_storage_bindings TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_blob_triggers TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_calendars TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_cron_triggers TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_fired_triggers TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_job_details TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_locks TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_paused_job_grps TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_paused_trigger_grps TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_scheduler_state TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_simple_triggers TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_simprop_triggers TO backup_platform_runtime;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE quartz.qrtz_triggers TO backup_platform_runtime;

ALTER DEFAULT PRIVILEGES FOR ROLE backup_platform_owner IN SCHEMA public GRANT ALL ON FUNCTIONS TO backup_platform_runtime;

ALTER DEFAULT PRIVILEGES FOR ROLE backup_platform_owner IN SCHEMA public GRANT SELECT,USAGE ON SEQUENCES TO backup_platform_runtime;

ALTER DEFAULT PRIVILEGES FOR ROLE backup_platform_owner IN SCHEMA public GRANT SELECT,INSERT,DELETE,UPDATE ON TABLES TO backup_platform_runtime;

ALTER DEFAULT PRIVILEGES FOR ROLE backup_platform_owner IN SCHEMA quartz GRANT SELECT,USAGE ON SEQUENCES TO backup_platform_runtime;

ALTER DEFAULT PRIVILEGES FOR ROLE backup_platform_owner IN SCHEMA quartz GRANT SELECT,INSERT,DELETE,UPDATE ON TABLES TO backup_platform_runtime;
