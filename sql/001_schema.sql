-- Helpdesk API schema. Re-runnable: every statement checks before it creates.
-- Applied automatically by the API at start-up (Data/SchemaRunner.cs), or by hand with sqlcmd.

IF OBJECT_ID(N'dbo.tickets', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tickets
    (
        id           BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT pk_tickets PRIMARY KEY CLUSTERED,
        title        NVARCHAR(200)  NOT NULL,
        description  NVARCHAR(4000) NULL,
        status       VARCHAR(20)    NOT NULL CONSTRAINT df_tickets_status DEFAULT ('open'),
        created_at   DATETIME2(3)   NOT NULL CONSTRAINT df_tickets_created_at DEFAULT (SYSUTCDATETIME()),
        updated_at   DATETIME2(3)   NOT NULL CONSTRAINT df_tickets_updated_at DEFAULT (SYSUTCDATETIME()),
        row_version  ROWVERSION     NOT NULL,
        CONSTRAINT ck_tickets_status CHECK (status IN ('open', 'in_progress', 'resolved', 'closed'))
    );
END
GO

-- Keyset pagination reads ORDER BY created_at, id. The index matches that order,
-- and INCLUDE covers the page so no key lookups are needed.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_tickets_created_at_id' AND object_id = OBJECT_ID(N'dbo.tickets'))
    CREATE NONCLUSTERED INDEX ix_tickets_created_at_id
        ON dbo.tickets (created_at, id)
        INCLUDE (title, status, updated_at, row_version);
GO

-- Status filter: same order, filtered by status first.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_tickets_status_created_at_id' AND object_id = OBJECT_ID(N'dbo.tickets'))
    CREATE NONCLUSTERED INDEX ix_tickets_status_created_at_id
        ON dbo.tickets (status, created_at, id)
        INCLUDE (title, updated_at, row_version);
GO

-- One row per Idempotency-Key. Written in the same transaction as the ticket insert,
-- so a key is never stored without its ticket, and never a ticket without its key.
IF OBJECT_ID(N'dbo.idempotency_keys', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.idempotency_keys
    (
        idempotency_key NVARCHAR(100) NOT NULL CONSTRAINT pk_idempotency_keys PRIMARY KEY CLUSTERED,
        request_hash    CHAR(64)       NOT NULL,
        status_code     INT            NOT NULL,
        response_body   NVARCHAR(MAX)  NOT NULL,
        response_etag   VARCHAR(40)    NULL,
        location        NVARCHAR(200)  NULL,
        created_at      DATETIME2(3)   NOT NULL CONSTRAINT df_idempotency_keys_created_at DEFAULT (SYSUTCDATETIME())
    );
END
GO
