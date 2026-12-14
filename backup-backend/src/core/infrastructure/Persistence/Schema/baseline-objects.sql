-- Non-model objects for the single Baseline migration: raw tables, guard functions,
-- triggers and seed rows that the EF model cannot express.
--
-- PostgreSQL database dump
--


-- Dumped from database version 18.7
-- Dumped by pg_dump version 18.7

SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET transaction_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SELECT pg_catalog.set_config('search_path', '', false);
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;
SET row_security = off;

SET search_path = public;

SET default_tablespace = '';

SET default_table_access_method = heap;

--
-- Name: agent_logs; Type: TABLE; Schema: public; Owner: -
--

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


--
-- Name: central_upload_sessions; Type: TABLE; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_tenants_name ON public.tenants USING btree (lower("Name"));
CREATE UNIQUE INDEX ux_central_upload_reservation_identity ON public.quota_reservations USING btree ("RunId", "TenantId");
CREATE UNIQUE INDEX ux_central_upload_attempt_identity ON public.backup_run_attempts USING btree ("Id", "TenantId", "RunId");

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


--
-- Name: agent_logs agent_logs_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.agent_logs
    ADD CONSTRAINT agent_logs_pkey PRIMARY KEY ("TenantId", "AgentId", "Id");


--
-- Name: central_upload_sessions central_upload_sessions_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.central_upload_sessions
    ADD CONSTRAINT central_upload_sessions_pkey PRIMARY KEY ("Id");


--
-- Name: IX_agent_logs_received; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "IX_agent_logs_received" ON public.agent_logs USING btree ("ReceivedAt");


--
-- Name: IX_agent_logs_tenant_time; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "IX_agent_logs_tenant_time" ON public.agent_logs USING btree ("TenantId", "Timestamp" DESC);


--
-- Name: ix_central_upload_recovery; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_central_upload_recovery ON public.central_upload_sessions USING btree ("LeaseUntil") WHERE ("State" = ANY (ARRAY['Open'::text, 'Publishing'::text]));


--
-- Name: ux_central_upload_active_reservation; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_central_upload_active_reservation ON public.central_upload_sessions USING btree ("ReservationId") WHERE ("State" = ANY (ARRAY['Open'::text, 'Publishing'::text]));


--
-- Name: ux_central_upload_published_attempt; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_central_upload_published_attempt ON public.central_upload_sessions USING btree ("AttemptId") WHERE ("State" = 'Published'::text);


--
-- Name: central_upload_sessions central_upload_sessions_TenantId_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.central_upload_sessions
    ADD CONSTRAINT "central_upload_sessions_TenantId_fkey" FOREIGN KEY ("TenantId") REFERENCES public.tenants("Id") ON DELETE RESTRICT;


--
-- Name: central_upload_sessions fk_central_upload_attempt; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.central_upload_sessions
    ADD CONSTRAINT fk_central_upload_attempt FOREIGN KEY ("AttemptId", "TenantId", "ReservationId") REFERENCES public.backup_run_attempts("Id", "TenantId", "RunId") ON DELETE RESTRICT;


--
-- Name: central_upload_sessions fk_central_upload_reservation; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.central_upload_sessions
    ADD CONSTRAINT fk_central_upload_reservation FOREIGN KEY ("ReservationId", "TenantId") REFERENCES public.quota_reservations("RunId", "TenantId") ON DELETE RESTRICT;


--
-- PostgreSQL database dump complete
--


CREATE OR REPLACE FUNCTION public.backup_attempt_terminal_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    IF OLD."Status" IN (4,5,6,7) AND (NEW."Status" IS DISTINCT FROM OLD."Status"
        OR NEW."TerminalReason" IS DISTINCT FROM OLD."TerminalReason"
        OR NEW."CompletedAt" IS DISTINCT FROM OLD."CompletedAt") THEN
        RAISE EXCEPTION 'A terminal backup attempt is immutable.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.backup_occurrence_immutable()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    RAISE EXCEPTION 'A decided schedule occurrence is immutable.' USING ERRCODE = '23514';
END $function$
;
CREATE OR REPLACE FUNCTION public.backup_replica_pin_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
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
$function$
;
CREATE OR REPLACE FUNCTION public.backup_run_terminal_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    IF NEW."Status" IS DISTINCT FROM OLD."Status" AND (OLD."Status" IN (4,6) OR (OLD."Status" IN (5,7) AND NEW."Status" <> 1)) THEN
        RAISE EXCEPTION 'A terminal backup run cannot change state.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.download_lifecycle_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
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
END $function$
;
CREATE OR REPLACE FUNCTION public.download_replica_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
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
                                               WHEN TG_OP = 'INSERT' AND replica."StorageProvider" IN ('sftp', 'google-drive') THEN NEW."AgentId"
                                               ELSE NULL END)
       OR (replica."ExecutionLocation" <> 'Agent' AND TG_OP = 'INSERT' AND replica."StorageProvider" IN ('sftp', 'google-drive') AND NEW."AgentId" IS NULL)
       OR (TG_OP = 'UPDATE' AND replica."ExecutionLocation" <> 'Backend') THEN
        RAISE EXCEPTION 'An ineligible replica cannot be downloaded.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.restore_attempt_terminal_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    IF OLD."Status" IN ('Succeeded','Failed','Cancelled','AgentLost') AND (NEW."Status" IS DISTINCT FROM OLD."Status"
        OR NEW."FailureCode" IS DISTINCT FROM OLD."FailureCode"
        OR NEW."TargetState" IS DISTINCT FROM OLD."TargetState"
        OR NEW."CompletedAt" IS DISTINCT FROM OLD."CompletedAt") THEN
        RAISE EXCEPTION 'A terminal restore attempt is immutable.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.restore_fallback_operation_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    IF OLD."Status" <> 'Pending' OR OLD."StartedAt" IS NOT NULL OR OLD."CancellationRequestedAt" IS NOT NULL
       OR NEW."Status" NOT IN ('Pending', 'Leased') OR NEW."StartedAt" IS NOT NULL OR NEW."CancellationRequestedAt" IS NOT NULL THEN
        RAISE EXCEPTION 'A restore source cannot change after handoff.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.restore_fallback_pin_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
DECLARE
    operation restore_operations%ROWTYPE;
    replica backup_replicas%ROWTYPE;
BEGIN
    IF OLD."ReleasedAt" IS NOT NULL OR NEW."ReleasedAt" IS NOT NULL
       OR NEW."OperationId" IS DISTINCT FROM OLD."OperationId" OR NEW."TenantId" IS DISTINCT FROM OLD."TenantId" THEN
        RAISE EXCEPTION 'A released restore pin cannot be moved.' USING ERRCODE = '23514';
    END IF;
    SELECT * INTO operation FROM restore_operations WHERE "Id" = NEW."OperationId" AND "TenantId" = NEW."TenantId";
    SELECT * INTO replica FROM backup_replicas WHERE "Id" = NEW."ReplicaId" AND "TenantId" = NEW."TenantId"
        AND "ArtifactId" = operation."ArtifactId" FOR UPDATE;
    IF operation."Id" IS NULL OR operation."Status" NOT IN ('Pending', 'Leased') OR operation."StartedAt" IS NOT NULL
       OR operation."CancellationRequestedAt" IS NOT NULL OR replica."Id" IS NULL
       OR replica."Status" NOT IN ('Available', 'DeletePending') OR replica."VerificationState" <> 'Verified' THEN
        RAISE EXCEPTION 'An ineligible restore source cannot be pinned.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.restore_operation_terminal_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    IF OLD."Status" IN ('Succeeded','Failed','Cancelled','AgentLost') AND (NEW."Status" IS DISTINCT FROM OLD."Status"
        OR NEW."FailureCode" IS DISTINCT FROM OLD."FailureCode"
        OR NEW."TargetState" IS DISTINCT FROM OLD."TargetState"
        OR NEW."CompletedAt" IS DISTINCT FROM OLD."CompletedAt"
        OR NEW."ResultJson" IS DISTINCT FROM OLD."ResultJson") THEN
        RAISE EXCEPTION 'A terminal restore is immutable.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.restore_pin_release_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    IF OLD."ReleasedAt" IS NOT NULL AND NEW."ReleasedAt" IS DISTINCT FROM OLD."ReleasedAt" THEN
        RAISE EXCEPTION 'A released replica pin cannot change.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.restore_pin_replica_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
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
END $function$
;
CREATE OR REPLACE FUNCTION public.tenant_membership_user_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    IF EXISTS (SELECT 1 FROM users WHERE "Id" = NEW."UserId" AND "Role" = 1) THEN
        RAISE EXCEPTION 'A PlatformAdmin cannot have tenant memberships.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE OR REPLACE FUNCTION public.user_role_membership_guard()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    IF NEW."Role" = 1 AND EXISTS (SELECT 1 FROM tenant_memberships WHERE "UserId" = NEW."Id") THEN
        RAISE EXCEPTION 'A PlatformAdmin cannot have tenant memberships.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $function$
;
CREATE TRIGGER trg_backup_attempt_terminal_guard BEFORE UPDATE ON public.backup_run_attempts FOR EACH ROW EXECUTE FUNCTION backup_attempt_terminal_guard();
CREATE TRIGGER trg_backup_occurrence_immutable BEFORE UPDATE ON public.backup_schedule_occurrences FOR EACH ROW EXECUTE FUNCTION backup_occurrence_immutable();
CREATE TRIGGER trg_backup_replica_pin_guard BEFORE UPDATE OF "Status" ON public.backup_replicas FOR EACH ROW WHEN ((((new."Status")::text = ANY (ARRAY[('Deleting'::character varying)::text, ('DeleteFailed'::character varying)::text, ('Deleted'::character varying)::text])) AND ((new."Status")::text IS DISTINCT FROM (old."Status")::text))) EXECUTE FUNCTION backup_replica_pin_guard();
CREATE TRIGGER trg_backup_run_terminal_guard BEFORE UPDATE ON public.backup_runs FOR EACH ROW EXECUTE FUNCTION backup_run_terminal_guard();
CREATE TRIGGER trg_download_fallback_replica_guard BEFORE UPDATE OF "ReplicaId" ON public.download_sessions FOR EACH ROW WHEN ((new."ReplicaId" IS DISTINCT FROM old."ReplicaId")) EXECUTE FUNCTION download_replica_guard();
CREATE TRIGGER trg_download_lifecycle_guard BEFORE UPDATE ON public.download_sessions FOR EACH ROW EXECUTE FUNCTION download_lifecycle_guard();
CREATE TRIGGER trg_download_replica_guard BEFORE INSERT ON public.download_sessions FOR EACH ROW EXECUTE FUNCTION download_replica_guard();
CREATE TRIGGER trg_restore_attempt_terminal_guard BEFORE UPDATE ON public.restore_attempts FOR EACH ROW EXECUTE FUNCTION restore_attempt_terminal_guard();
CREATE TRIGGER trg_restore_fallback_operation_guard BEFORE UPDATE OF "ReplicaId" ON public.restore_operations FOR EACH ROW WHEN ((new."ReplicaId" IS DISTINCT FROM old."ReplicaId")) EXECUTE FUNCTION restore_fallback_operation_guard();
CREATE TRIGGER trg_restore_fallback_replica_guard BEFORE UPDATE OF "ReplicaId" ON public.restore_replica_pins FOR EACH ROW WHEN ((new."ReplicaId" IS DISTINCT FROM old."ReplicaId")) EXECUTE FUNCTION restore_fallback_pin_guard();
CREATE TRIGGER trg_restore_operation_terminal_guard BEFORE UPDATE ON public.restore_operations FOR EACH ROW EXECUTE FUNCTION restore_operation_terminal_guard();
CREATE TRIGGER trg_restore_pin_release_guard BEFORE UPDATE ON public.restore_replica_pins FOR EACH ROW EXECUTE FUNCTION restore_pin_release_guard();
CREATE TRIGGER trg_restore_pin_replica_guard BEFORE INSERT ON public.restore_replica_pins FOR EACH ROW EXECUTE FUNCTION restore_pin_replica_guard();
CREATE TRIGGER trg_tenant_membership_user_guard BEFORE INSERT OR UPDATE ON public.tenant_memberships FOR EACH ROW EXECUTE FUNCTION tenant_membership_user_guard();
CREATE TRIGGER trg_user_role_membership_guard BEFORE UPDATE OF "Role" ON public.users FOR EACH ROW EXECUTE FUNCTION user_role_membership_guard();

-- Seed rows.
INSERT INTO public.quota_policies ("Id", "Key", "Name", "NormalizedName", "Version", "AccountingMode", "IncludedStorageScopes", "EnforcementMode", "WarningThresholdPercent", "CriticalThresholdPercent", "Enabled", "IsDefault", "CreatedAt", "UpdatedAt") VALUES ('14e8fce9-11ed-47a9-aa04-b6ead7a8cd3d', 'default', 'Default (logical, all storage)', 'default (logical, all storage)', 1, 1, '[{"kind": "all"}]', 1, 80, 90, true, true, now(), now());
INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('61ff8c7d-5cf1-5b91-8be8-a9e25d5f53ea', '1 GB', '1 gb', true, 1000000000, NULL, 1, false, NULL, now(), now());
INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('a6a9a7d1-293a-5ec9-a30f-603428c86559', '5 GB', '5 gb', true, 5000000000, NULL, 1, false, NULL, now(), now());
INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('16aeeb9a-192d-518f-861c-fd3e417ca8ec', '10 GB', '10 gb', true, 10000000000, NULL, 1, false, NULL, now(), now());
INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('bd58c99e-3efa-5c02-920c-b54e1230f3e6', '20 GB', '20 gb', true, 20000000000, NULL, 1, false, NULL, now(), now());
INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('0b7f3c52-8d41-5e6a-9c13-7a2e5d4f8b60', '2 GB', '2 gb', true, 2000000000, NULL, 1, false, NULL, now(), now());
INSERT INTO public.plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt") VALUES ('d94e2a17-5c08-5b3d-8f61-3e9a7c1d2b45', '50 GB', '50 gb', true, 50000000000, NULL, 1, false, NULL, now(), now());

ALTER TABLE ONLY public.notification_events ADD CONSTRAINT ck_notification_events_id CHECK (("Id" <> '00000000-0000-0000-0000-000000000000'::uuid));
ALTER TABLE ONLY public.notification_events ADD CONSTRAINT ck_notification_events_tenant CHECK ((("TenantId" IS NULL) OR ("TenantId" <> '00000000-0000-0000-0000-000000000000'::uuid)));
ALTER TABLE ONLY public.notification_deliveries ADD CONSTRAINT fk_notification_delivery_event_tenant FOREIGN KEY ("EventId", "TenantId") REFERENCES public.notification_events("Id", "TenantId") ON DELETE CASCADE;

ALTER TABLE ONLY public.login_throttle_entries ALTER COLUMN "Kind" SET DEFAULT ''::character varying;
ALTER TABLE ONLY public.login_throttle_entries ALTER COLUMN "LastFailureAt" SET DEFAULT '-infinity'::timestamp with time zone;
ALTER TABLE ONLY public.login_throttle_entries ALTER COLUMN "Scope" SET DEFAULT ''::character varying;
ALTER TABLE ONLY public.quota_reservations ALTER COLUMN "Measured" SET DEFAULT false;
ALTER TABLE ONLY public.tenant_storage_usage ALTER COLUMN "PackageEnforced" SET DEFAULT false;
ALTER TABLE ONLY public.tenants ALTER COLUMN "BackupDeletionPaused" SET DEFAULT false;
ALTER TABLE ONLY public.user_sessions ALTER COLUMN "AuthenticationState" SET DEFAULT 0;
ALTER TABLE ONLY public.user_sessions ALTER COLUMN "CreatedAt" SET DEFAULT '-infinity'::timestamp with time zone;
ALTER TABLE ONLY public.user_sessions ALTER COLUMN "Device" SET DEFAULT ''::character varying;
ALTER TABLE ONLY public.user_sessions ALTER COLUMN "IpAddress" SET DEFAULT ''::character varying;
ALTER TABLE ONLY public.user_sessions ALTER COLUMN "RememberMe" SET DEFAULT false;
