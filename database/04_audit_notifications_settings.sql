/* =====================================================================
   AeroAuth - Migration 04: audit trail, notifications, settings, remarks
   Requires: 03_auth_and_users.sql.  Safe to re-run.

   Design decisions
   - dbo.AdminActionsLog is NOT changed. Its action list is fixed by a
     CHECK constraint and the existing endpoints write to it. The new
     dbo.AuditLog records everything else (sign-ins, approvals, user and
     organization changes, certificates ...). dbo.vw_AuditTrail (script 07)
     presents both as one list.
   - AuditLog, EntityRemarks and the history tables are append-only:
     an INSTEAD OF trigger refuses UPDATE and DELETE, and the application
     role is denied both.
   - EntityRemarks.EntityId points at different tables depending on
     EntityType, so it has no foreign key. The API must check that the
     record exists and belongs to the caller's organization before inserting.
   ===================================================================== */

USE AeroAuthDb;
GO
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'03_auth_and_users')
    THROW 50001, N'Run 03_auth_and_users.sql first.', 1;
GO

/* ---------------------------------------------------------------------
   1. General audit log
   --------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.AuditLog', N'U') IS NULL
    CREATE TABLE dbo.AuditLog (
        AuditId        BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AuditLog PRIMARY KEY,
        UserId         INT           NULL,            -- NULL for a failed sign-in with an unknown identity
        Username       NVARCHAR(256) NULL,            -- copied at the time, so it stays readable if the user is renamed
        OrganizationId INT           NULL,            -- tenant of the record or of the acting user, when there is one
        ActionType     NVARCHAR(40)  NOT NULL,        -- e.g. LoginSucceeded, StaffCreated, ReviewApproved
        EntityType     NVARCHAR(60)  NOT NULL,        -- e.g. User, Staff, TrainingSession
        EntityId       NVARCHAR(50)  NULL,
        Description    NVARCHAR(1000) NOT NULL,
        OldValue       NVARCHAR(MAX) NULL,
        NewValue       NVARCHAR(MAX) NULL,
        IpAddress      NVARCHAR(45)  NULL,
        CreatedAt      DATETIME2(3)  NOT NULL CONSTRAINT DF_AuditLog_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_AuditLog_Users         FOREIGN KEY (UserId)         REFERENCES dbo.Users (UserId),
        CONSTRAINT FK_AuditLog_Organizations FOREIGN KEY (OrganizationId) REFERENCES dbo.Organizations (OrganizationId)
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AuditLog_CreatedAt' AND object_id = OBJECT_ID(N'dbo.AuditLog'))
    CREATE INDEX IX_AuditLog_CreatedAt ON dbo.AuditLog (CreatedAt DESC, AuditId DESC);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AuditLog_User' AND object_id = OBJECT_ID(N'dbo.AuditLog'))
    CREATE INDEX IX_AuditLog_User ON dbo.AuditLog (UserId, CreatedAt DESC) WHERE UserId IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AuditLog_Entity' AND object_id = OBJECT_ID(N'dbo.AuditLog'))
    CREATE INDEX IX_AuditLog_Entity ON dbo.AuditLog (EntityType, EntityId, CreatedAt DESC);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AuditLog_Org' AND object_id = OBJECT_ID(N'dbo.AuditLog'))
    CREATE INDEX IX_AuditLog_Org ON dbo.AuditLog (OrganizationId, CreatedAt DESC) WHERE OrganizationId IS NOT NULL;
GO

CREATE OR ALTER TRIGGER dbo.trg_AuditLog_AppendOnly ON dbo.AuditLog
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51002, 'AuditLog is append-only. Updates and deletes are not allowed.', 1;
END;
GO

/* ---------------------------------------------------------------------
   2. Remarks on staff, scope and training sessions
      (CAASL approval remarks stay in the existing dbo.RemarksLog)
   --------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.EntityRemarks', N'U') IS NULL
    CREATE TABLE dbo.EntityRemarks (
        RemarkId       BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_EntityRemarks PRIMARY KEY,
        OrganizationId INT           NOT NULL,        -- tenant filter; the API sets it from the target record
        EntityType     NVARCHAR(20)  NOT NULL,
        EntityId       INT           NOT NULL,
        UserId         INT           NOT NULL,
        -- Internal remarks are visible to Admin QA and Internal QA only. The API must enforce this for External AMO users.
        Visibility     NVARCHAR(10)  NOT NULL CONSTRAINT DF_EntityRemarks_Visibility DEFAULT 'Shared',
        Remark         NVARCHAR(1000) NOT NULL,
        CreatedAt      DATETIME2(3)  NOT NULL CONSTRAINT DF_EntityRemarks_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_EntityRemarks_Organizations FOREIGN KEY (OrganizationId) REFERENCES dbo.Organizations (OrganizationId),
        CONSTRAINT FK_EntityRemarks_Users         FOREIGN KEY (UserId)         REFERENCES dbo.Users (UserId),
        CONSTRAINT CK_EntityRemarks_EntityType CHECK (EntityType IN ('Staff', 'StaffScope', 'TrainingSession')),
        CONSTRAINT CK_EntityRemarks_Visibility CHECK (Visibility IN ('Shared', 'Internal')),
        CONSTRAINT CK_EntityRemarks_Remark     CHECK (LEN(LTRIM(RTRIM(Remark))) > 0)
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_EntityRemarks_Entity' AND object_id = OBJECT_ID(N'dbo.EntityRemarks'))
    CREATE INDEX IX_EntityRemarks_Entity ON dbo.EntityRemarks (EntityType, EntityId, CreatedAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_EntityRemarks_Org' AND object_id = OBJECT_ID(N'dbo.EntityRemarks'))
    CREATE INDEX IX_EntityRemarks_Org ON dbo.EntityRemarks (OrganizationId, CreatedAt DESC);
GO

CREATE OR ALTER TRIGGER dbo.trg_EntityRemarks_AppendOnly ON dbo.EntityRemarks
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51004, 'EntityRemarks is append-only. Updates and deletes are not allowed.', 1;
END;
GO

/* ---------------------------------------------------------------------
   3. Notifications (one row per recipient)
   --------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.Notifications', N'U') IS NULL
    CREATE TABLE dbo.Notifications (
        NotificationId  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Notifications PRIMARY KEY,
        RecipientUserId INT            NOT NULL,
        NotificationType NVARCHAR(40)  NOT NULL,      -- e.g. ReviewSubmitted, ReviewDecision, CaaslExpiring, ScopeExpiring
        Title           NVARCHAR(200)  NOT NULL,
        Message         NVARCHAR(1000) NOT NULL,
        EntityType      NVARCHAR(60)   NULL,
        EntityId        NVARCHAR(50)   NULL,
        -- lets a scheduled job say "I already told this user about this item" so it does not repeat every day
        DedupeKey       NVARCHAR(100)  NULL,
        IsRead          BIT            NOT NULL CONSTRAINT DF_Notifications_IsRead DEFAULT 0,
        ReadAt          DATETIME2(3)   NULL,
        CreatedAt       DATETIME2(3)   NOT NULL CONSTRAINT DF_Notifications_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Notifications_Users FOREIGN KEY (RecipientUserId) REFERENCES dbo.Users (UserId),
        CONSTRAINT CK_Notifications_Read CHECK ((IsRead = 0 AND ReadAt IS NULL) OR (IsRead = 1 AND ReadAt IS NOT NULL))
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Notifications_Recipient' AND object_id = OBJECT_ID(N'dbo.Notifications'))
    CREATE INDEX IX_Notifications_Recipient ON dbo.Notifications (RecipientUserId, IsRead, CreatedAt DESC);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Notifications_Dedupe' AND object_id = OBJECT_ID(N'dbo.Notifications'))
    CREATE UNIQUE INDEX UX_Notifications_Dedupe ON dbo.Notifications (RecipientUserId, DedupeKey) WHERE DedupeKey IS NOT NULL;
GO

/* ---------------------------------------------------------------------
   4. Application settings (non-secret values only; never store passwords or keys here)
   --------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.AppSettings', N'U') IS NULL
    CREATE TABLE dbo.AppSettings (
        SettingKey      NVARCHAR(100)  NOT NULL CONSTRAINT PK_AppSettings PRIMARY KEY,
        SettingValue    NVARCHAR(500)  NOT NULL,
        Description     NVARCHAR(300)  NULL,
        UpdatedAt       DATETIME2(3)   NULL,
        UpdatedByUserId INT            NULL,
        CONSTRAINT FK_AppSettings_Users FOREIGN KEY (UpdatedByUserId) REFERENCES dbo.Users (UserId)
    );
GO

INSERT dbo.AppSettings (SettingKey, SettingValue, Description)
SELECT v.K, v.V, v.D
FROM (VALUES
    (N'Expiry.CaaslReminderWindowDays', N'90', N'Start reminding about a CAASL approval this many days before it expires.'),
    (N'Expiry.ReminderRepeatDays',      N'7',  N'Repeat a CAASL expiry reminder after this many days.'),
    (N'Expiry.ScopeWarningDays',        N'60', N'Warn about a staff authorization scope this many days before it ends.'),
    (N'Training.UpcomingWindowDays',    N'14', N'A training session this many days ahead counts as upcoming.')
) AS v(K, V, D)
WHERE NOT EXISTS (SELECT 1 FROM dbo.AppSettings s WHERE s.SettingKey = v.K);
GO

/* ---------------------------------------------------------------------
   5. Append-only protection for the application role
   --------------------------------------------------------------------- */

IF DATABASE_PRINCIPAL_ID(N'AeroAuthApp') IS NOT NULL
BEGIN
    DENY UPDATE, DELETE ON dbo.AuditLog      TO AeroAuthApp;
    DENY UPDATE, DELETE ON dbo.EntityRemarks TO AeroAuthApp;
END
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'04_audit_notifications_settings')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'04_audit_notifications_settings');
GO
PRINT 'Migration 04 (audit, notifications, settings, remarks) applied.';
GO
