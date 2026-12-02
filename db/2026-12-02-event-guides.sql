-- Delegate guide and staff handbook per event. Own schema so the Node app's Prisma pushes never see or drop it.
-- No foreign key to "Event": a demo reset recreates events; rows for events that no longer exist are simply never shown.
BEGIN;
SET LOCAL lock_timeout = '5s';
CREATE SCHEMA IF NOT EXISTS event_guides;

CREATE TABLE IF NOT EXISTS event_guides."EventGuide" (
    id text PRIMARY KEY,
    "eventId" text NOT NULL,
    kind text NOT NULL CHECK (kind IN ('DELEGATE', 'STAFF')),
    token text NOT NULL UNIQUE,
    enabled boolean NOT NULL DEFAULT false,
    content jsonb NOT NULL DEFAULT jsonb_build_object(),
    "updatedAt" timestamp(3) NOT NULL DEFAULT now(),
    "updatedById" text,
    UNIQUE ("eventId", kind)
);

COMMIT;
