-- What is packed in each tagged box (catalogue items and how many). Own schema so the Node app's Prisma pushes never see it.
-- The items travel with their box: sent → in transit, arrived → at the box's new place.
BEGIN;
SET LOCAL lock_timeout = '5s';
CREATE SCHEMA IF NOT EXISTS box_contents;

CREATE TABLE IF NOT EXISTS box_contents."BoxItem" (
    id text PRIMARY KEY,
    "assetId" text NOT NULL,
    "catalogueItemId" text NOT NULL,
    quantity integer NOT NULL CHECK (quantity > 0),
    "packedAt" timestamp(3) NOT NULL DEFAULT now(),
    "packedById" text
);
CREATE UNIQUE INDEX IF NOT EXISTS "BoxItem_assetId_catalogueItemId_key" ON box_contents."BoxItem" ("assetId", "catalogueItemId");
CREATE INDEX IF NOT EXISTS "BoxItem_catalogueItemId_idx" ON box_contents."BoxItem" ("catalogueItemId");
-- Links to the shared tables, re-made on each start: a demo reset (the Node seed wipes boxes and the catalogue) removes
-- the packed rows with them, and rows left from a reset that dropped the links are cleared first.
DELETE FROM box_contents."BoxItem" b
 WHERE NOT EXISTS (SELECT 1 FROM public."Asset" a WHERE a.id = b."assetId")
    OR NOT EXISTS (SELECT 1 FROM public."CatalogueItem" c WHERE c.id = b."catalogueItemId");
ALTER TABLE box_contents."BoxItem" DROP CONSTRAINT IF EXISTS "BoxItem_assetId_fkey";
ALTER TABLE box_contents."BoxItem" ADD CONSTRAINT "BoxItem_assetId_fkey" FOREIGN KEY ("assetId") REFERENCES public."Asset"(id) ON DELETE CASCADE;
ALTER TABLE box_contents."BoxItem" DROP CONSTRAINT IF EXISTS "BoxItem_catalogueItemId_fkey";
ALTER TABLE box_contents."BoxItem" ADD CONSTRAINT "BoxItem_catalogueItemId_fkey" FOREIGN KEY ("catalogueItemId") REFERENCES public."CatalogueItem"(id) ON DELETE CASCADE;

COMMIT;
