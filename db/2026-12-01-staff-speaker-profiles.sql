BEGIN;
SET LOCAL lock_timeout = '5s';

DO $profile_schema$
BEGIN
    IF (SELECT count(*) FROM information_schema.columns
        WHERE table_schema = 'public' AND table_name = 'User'
          AND column_name IN ('photoUrl', 'notes')) < 2 THEN
        ALTER TABLE public."User"
            ADD COLUMN IF NOT EXISTS "photoUrl" text,
            ADD COLUMN IF NOT EXISTS "notes" text;
    END IF;

    IF (SELECT count(*) FROM information_schema.columns
        WHERE table_schema = 'public' AND table_name = 'Speaker'
          AND column_name IN ('country', 'defaultFee', 'feeCurrency')) < 3 THEN
        ALTER TABLE public."Speaker"
            ADD COLUMN IF NOT EXISTS "country" text,
            ADD COLUMN IF NOT EXISTS "defaultFee" numeric(10, 2),
            ADD COLUMN IF NOT EXISTS "feeCurrency" text;
    END IF;
END
$profile_schema$;

COMMIT;
