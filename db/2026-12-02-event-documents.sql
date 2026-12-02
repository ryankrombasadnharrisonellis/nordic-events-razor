CREATE TABLE IF NOT EXISTS "DocumentFile" (
    "documentId" text PRIMARY KEY REFERENCES "Document"("id") ON DELETE CASCADE,
    "fileName" text NOT NULL,
    "data" bytea NOT NULL
);
