BEGIN;
SET LOCAL lock_timeout = '5s';
CREATE SCHEMA IF NOT EXISTS attendee_hub;


CREATE TABLE IF NOT EXISTS attendee_hub."AttendeeHubAccess" (
    "attendeeId" text PRIMARY KEY REFERENCES public."Attendee"(id) ON DELETE CASCADE,
    "codeHash" text NOT NULL UNIQUE,
    "expiresAt" timestamp(3) NOT NULL
);

CREATE TABLE IF NOT EXISTS attendee_hub."AttendeeHubSession" (
    "attendeeId" text NOT NULL REFERENCES public."Attendee"(id) ON DELETE CASCADE,
    "sessionId" text NOT NULL REFERENCES public."Session"(id) ON DELETE CASCADE,
    saved boolean NOT NULL DEFAULT false,
    rating integer CHECK (rating BETWEEN 1 AND 5),
    PRIMARY KEY ("attendeeId", "sessionId")
);

CREATE INDEX IF NOT EXISTS "AttendeeHubSession_sessionId_idx" ON attendee_hub."AttendeeHubSession" ("sessionId");

COMMIT;
