-- Event offer sheets (test package offers, genetic test offers). Own schema so the Node app's Prisma pushes never see it.
BEGIN;
SET LOCAL lock_timeout = '5s';
CREATE SCHEMA IF NOT EXISTS offer_sheets;

CREATE TABLE IF NOT EXISTS offer_sheets."OfferSheet" (
    id text PRIMARY KEY,
    "eventId" text NOT NULL,
    kind text NOT NULL CHECK (kind IN ('PACKAGES', 'GENETIC')),
    title text NOT NULL,
    content jsonb NOT NULL DEFAULT jsonb_build_object(),
    "createdAt" timestamp(3) NOT NULL DEFAULT now(),
    "updatedAt" timestamp(3) NOT NULL DEFAULT now(),
    "updatedById" text
);
CREATE INDEX IF NOT EXISTS "OfferSheet_eventId_idx" ON offer_sheets."OfferSheet" ("eventId");

COMMIT;
