/* =====================================================================
   AeroAuth - Migration 05: review workflow, scope review, certificates
   Requires: 04_audit_notifications_settings.sql.  Safe to re-run.

   What changes in existing tables
   - Staff.ReviewStatus and TrainingSessions.Status accept a fourth value,
     'Returned' (sent back to the submitter for more information).
     The two CHECK constraints on each table are dropped and re-created
     as supersets, so every existing row stays valid.
     A returned row keeps its reviewer, review time and comment.
     When the submitter resubmits, the API sets it back to Pending and
     clears those columns; the earlier decision is kept in ReviewHistory.
   - StaffScope gets its own review gate. A scope added later to an
     already approved staff member must not take effect until Admin QA
     approves it. Existing rows default to 'Approved', so nothing that
     works today changes. A scope created together with a new staff member
     is released by the staff approval (the API stores it as Approved).
   - SessionAttendees.AttendanceStatus (Present / Absent). Existing rows
     default to Present. An absent attendee cannot hold a certificate.

   New tables (append-only)
   - ReviewHistory:      one row per submit / approve / reject / return / resubmit
   - CertificateHistory: one row per certificate issued, voided or reissued.
     SessionAttendees.CertificateNumber always holds the CURRENT valid
     number. Voiding clears it; the old number stays in CertificateHistory.
   ===================================================================== */

USE AeroAuthDb;
GO
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'04_audit_notifications_settings')
    THROW 50001, N'Run 04_audit_notifications_settings.sql first.', 1;
GO

/* ---------------------------------------------------------------------
   1. Allow 'Returned' on Staff and TrainingSessions
   --------------------------------------------------------------------- */

IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE name = N'CK_Staff_ReviewStatus' AND parent_object_id = OBJECT_ID(N'dbo.Staff')
             AND definition NOT LIKE N'%Returned%')
BEGIN
    ALTER TABLE dbo.Staff DROP CONSTRAINT CK_Staff_ReviewStatus;
    ALTER TABLE dbo.Staff DROP CONSTRAINT CK_Staff_Review;

    ALTER TABLE dbo.Staff WITH CHECK ADD CONSTRAINT CK_Staff_ReviewStatus
        CHECK (ReviewStatus IN ('Pending', 'Approved', 'Rejected', 'Returned'));
    ALTER TABLE dbo.Staff WITH CHECK ADD CONSTRAINT CK_Staff_Review CHECK (
           (ReviewStatus = 'Pending' AND ReviewedAt IS NULL AND ReviewedByUserId IS NULL)
        OR (ReviewStatus IN ('Approved', 'Rejected', 'Returned') AND ReviewedAt IS NOT NULL AND ReviewedByUserId IS NOT NULL));
END
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE name = N'CK_TrainingSessions_Status' AND parent_object_id = OBJECT_ID(N'dbo.TrainingSessions')
             AND definition NOT LIKE N'%Returned%')
BEGIN
    ALTER TABLE dbo.TrainingSessions DROP CONSTRAINT CK_TrainingSessions_Status;
    ALTER TABLE dbo.TrainingSessions DROP CONSTRAINT CK_TrainingSessions_Review;

    ALTER TABLE dbo.TrainingSessions WITH CHECK ADD CONSTRAINT CK_TrainingSessions_Status
        CHECK (Status IN ('Pending', 'Approved', 'Rejected', 'Returned'));
    ALTER TABLE dbo.TrainingSessions WITH CHECK ADD CONSTRAINT CK_TrainingSessions_Review CHECK (
           (Status = 'Pending' AND ReviewedAt IS NULL AND ReviewedByUserId IS NULL)
        OR (Status IN ('Approved', 'Rejected', 'Returned') AND ReviewedAt IS NOT NULL AND ReviewedByUserId IS NOT NULL));
END
GO

/* ---------------------------------------------------------------------
   2. StaffScope review gate
   --------------------------------------------------------------------- */

IF COL_LENGTH(N'dbo.StaffScope', N'ReviewStatus') IS NULL
BEGIN
    ALTER TABLE dbo.StaffScope ADD
        ReviewStatus     NVARCHAR(10)  NOT NULL CONSTRAINT DF_StaffScope_ReviewStatus DEFAULT 'Approved',
        ReviewedByUserId INT           NULL,
        ReviewedAt       DATETIME2(3)  NULL,
        ReviewComment    NVARCHAR(500) NULL,
        CreatedByUserId  INT           NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_StaffScope_ReviewedBy' AND parent_object_id = OBJECT_ID(N'dbo.StaffScope'))
    ALTER TABLE dbo.StaffScope ADD CONSTRAINT FK_StaffScope_ReviewedBy FOREIGN KEY (ReviewedByUserId) REFERENCES dbo.Users (UserId);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_StaffScope_CreatedBy' AND parent_object_id = OBJECT_ID(N'dbo.StaffScope'))
    ALTER TABLE dbo.StaffScope ADD CONSTRAINT FK_StaffScope_CreatedBy FOREIGN KEY (CreatedByUserId) REFERENCES dbo.Users (UserId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_StaffScope_ReviewStatus' AND parent_object_id = OBJECT_ID(N'dbo.StaffScope'))
    ALTER TABLE dbo.StaffScope WITH CHECK ADD CONSTRAINT CK_StaffScope_ReviewStatus
        CHECK (ReviewStatus IN ('Pending', 'Approved', 'Rejected', 'Returned'));
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_StaffScope_Review' AND parent_object_id = OBJECT_ID(N'dbo.StaffScope'))
    ALTER TABLE dbo.StaffScope WITH CHECK ADD CONSTRAINT CK_StaffScope_Review CHECK (
           (ReviewStatus = 'Pending' AND ReviewedAt IS NULL AND ReviewedByUserId IS NULL)
        OR  ReviewStatus = 'Approved'      -- approved on its own, or released together with its staff member
        OR (ReviewStatus IN ('Rejected', 'Returned') AND ReviewedAt IS NOT NULL AND ReviewedByUserId IS NOT NULL));
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_StaffScope_Pending' AND object_id = OBJECT_ID(N'dbo.StaffScope'))
    CREATE INDEX IX_StaffScope_Pending ON dbo.StaffScope (StaffId) WHERE ReviewStatus = 'Pending';
GO

/* ---------------------------------------------------------------------
   3. Review history
   --------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.ReviewHistory', N'U') IS NULL
    CREATE TABLE dbo.ReviewHistory (
        ReviewHistoryId   BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ReviewHistory PRIMARY KEY,
        OrganizationId    INT           NOT NULL,
        ItemType          NVARCHAR(20)  NOT NULL,
        ItemId            INT           NOT NULL,     -- StaffId, SessionId or ScopeId, depending on ItemType
        StaffId           INT           NULL,         -- the staff member concerned (the trainer for a session)
        Action            NVARCHAR(12)  NOT NULL,
        FromStatus        NVARCHAR(10)  NULL,
        ToStatus          NVARCHAR(10)  NOT NULL,
        Comment           NVARCHAR(500) NULL,
        PerformedByUserId INT           NOT NULL,
        PerformedAt       DATETIME2(3)  NOT NULL CONSTRAINT DF_ReviewHistory_PerformedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_ReviewHistory_Organizations FOREIGN KEY (OrganizationId)    REFERENCES dbo.Organizations (OrganizationId),
        CONSTRAINT FK_ReviewHistory_Staff         FOREIGN KEY (StaffId)           REFERENCES dbo.Staff (StaffId),
        CONSTRAINT FK_ReviewHistory_Users         FOREIGN KEY (PerformedByUserId) REFERENCES dbo.Users (UserId),
        CONSTRAINT CK_ReviewHistory_ItemType CHECK (ItemType IN ('Staff', 'TrainingSession', 'StaffScope')),
        CONSTRAINT CK_ReviewHistory_Action   CHECK (Action IN ('Submitted', 'Approved', 'Rejected', 'Returned', 'Resubmitted')),
        CONSTRAINT CK_ReviewHistory_Comment  CHECK (Action NOT IN ('Rejected', 'Returned')
                                                    OR (Comment IS NOT NULL AND LEN(LTRIM(RTRIM(Comment))) > 0))
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ReviewHistory_Item' AND object_id = OBJECT_ID(N'dbo.ReviewHistory'))
    CREATE INDEX IX_ReviewHistory_Item ON dbo.ReviewHistory (ItemType, ItemId, PerformedAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ReviewHistory_Org' AND object_id = OBJECT_ID(N'dbo.ReviewHistory'))
    CREATE INDEX IX_ReviewHistory_Org ON dbo.ReviewHistory (OrganizationId, PerformedAt DESC);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ReviewHistory_Staff' AND object_id = OBJECT_ID(N'dbo.ReviewHistory'))
    CREATE INDEX IX_ReviewHistory_Staff ON dbo.ReviewHistory (StaffId, PerformedAt) WHERE StaffId IS NOT NULL;
GO

CREATE OR ALTER TRIGGER dbo.trg_ReviewHistory_AppendOnly ON dbo.ReviewHistory
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51005, 'ReviewHistory is append-only. Updates and deletes are not allowed.', 1;
END;
GO

-- Carry over decisions that were made before this table existed (once per item).
INSERT dbo.ReviewHistory (OrganizationId, ItemType, ItemId, StaffId, Action, FromStatus, ToStatus, Comment, PerformedByUserId, PerformedAt)
SELECT s.OrganizationId, N'Staff', s.StaffId, s.StaffId,
       CASE WHEN s.ReviewStatus = 'Approved' THEN N'Approved' ELSE N'Rejected' END,
       N'Pending', s.ReviewStatus,
       CASE WHEN s.ReviewStatus = 'Rejected'
            THEN COALESCE(NULLIF(LTRIM(RTRIM(s.ReviewComment)), N''), N'Migrated: no comment was recorded.')
            ELSE s.ReviewComment END,
       s.ReviewedByUserId, s.ReviewedAt
FROM dbo.Staff s
WHERE s.ReviewStatus IN ('Approved', 'Rejected')
  AND NOT EXISTS (SELECT 1 FROM dbo.ReviewHistory h WHERE h.ItemType = N'Staff' AND h.ItemId = s.StaffId);

INSERT dbo.ReviewHistory (OrganizationId, ItemType, ItemId, StaffId, Action, FromStatus, ToStatus, Comment, PerformedByUserId, PerformedAt)
SELECT t.OrganizationId, N'TrainingSession', t.SessionId, t.TrainerStaffId,
       CASE WHEN t.Status = 'Approved' THEN N'Approved' ELSE N'Rejected' END,
       N'Pending', t.Status,
       CASE WHEN t.Status = 'Rejected'
            THEN COALESCE(NULLIF(LTRIM(RTRIM(t.ReviewComment)), N''), N'Migrated: no comment was recorded.')
            ELSE t.ReviewComment END,
       t.ReviewedByUserId, t.ReviewedAt
FROM dbo.TrainingSessions t
WHERE t.Status IN ('Approved', 'Rejected')
  AND NOT EXISTS (SELECT 1 FROM dbo.ReviewHistory h WHERE h.ItemType = N'TrainingSession' AND h.ItemId = t.SessionId);
GO

/* ---------------------------------------------------------------------
   4. Attendance
   --------------------------------------------------------------------- */

IF COL_LENGTH(N'dbo.SessionAttendees', N'AttendanceStatus') IS NULL
    ALTER TABLE dbo.SessionAttendees ADD
        AttendanceStatus NVARCHAR(8) NOT NULL CONSTRAINT DF_SessionAttendees_AttendanceStatus DEFAULT 'Present';
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_SessionAttendees_Attendance' AND parent_object_id = OBJECT_ID(N'dbo.SessionAttendees'))
    ALTER TABLE dbo.SessionAttendees WITH CHECK ADD CONSTRAINT CK_SessionAttendees_Attendance
        CHECK (AttendanceStatus IN ('Present', 'Absent'));
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_SessionAttendees_AbsentNoCertificate' AND parent_object_id = OBJECT_ID(N'dbo.SessionAttendees'))
    ALTER TABLE dbo.SessionAttendees WITH CHECK ADD CONSTRAINT CK_SessionAttendees_AbsentNoCertificate
        CHECK (AttendanceStatus = 'Present' OR CertificateNumber IS NULL);
GO

/* ---------------------------------------------------------------------
   5. Certificate history
   --------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.CertificateHistory', N'U') IS NULL
    CREATE TABLE dbo.CertificateHistory (
        CertificateHistoryId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CertificateHistory PRIMARY KEY,
        AttendeeId           INT           NOT NULL,
        OrganizationId       INT           NOT NULL,     -- tenant filter; the API sets it from the attendee row
        CertificateNumber    NVARCHAR(60)  NOT NULL,
        EventType            NVARCHAR(10)  NOT NULL,
        ReplacesNumber       NVARCHAR(60)  NULL,         -- set on 'Reissued': the number that was voided
        Reason               NVARCHAR(500) NULL,
        PerformedByUserId    INT           NOT NULL,
        PerformedAt          DATETIME2(3)  NOT NULL CONSTRAINT DF_CertificateHistory_PerformedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CertificateHistory_Attendee      FOREIGN KEY (AttendeeId)        REFERENCES dbo.SessionAttendees (AttendeeId),
        CONSTRAINT FK_CertificateHistory_Organizations FOREIGN KEY (OrganizationId)    REFERENCES dbo.Organizations (OrganizationId),
        CONSTRAINT FK_CertificateHistory_Users         FOREIGN KEY (PerformedByUserId) REFERENCES dbo.Users (UserId),
        CONSTRAINT CK_CertificateHistory_Event  CHECK (EventType IN ('Issued', 'Voided', 'Reissued')),
        CONSTRAINT CK_CertificateHistory_Reason CHECK (EventType = 'Issued'
                                                       OR (Reason IS NOT NULL AND LEN(LTRIM(RTRIM(Reason))) > 0))
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CertificateHistory_Attendee' AND object_id = OBJECT_ID(N'dbo.CertificateHistory'))
    CREATE INDEX IX_CertificateHistory_Attendee ON dbo.CertificateHistory (AttendeeId, PerformedAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CertificateHistory_Number' AND object_id = OBJECT_ID(N'dbo.CertificateHistory'))
    CREATE INDEX IX_CertificateHistory_Number ON dbo.CertificateHistory (CertificateNumber);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CertificateHistory_Org' AND object_id = OBJECT_ID(N'dbo.CertificateHistory'))
    CREATE INDEX IX_CertificateHistory_Org ON dbo.CertificateHistory (OrganizationId, PerformedAt DESC);
GO

CREATE OR ALTER TRIGGER dbo.trg_CertificateHistory_AppendOnly ON dbo.CertificateHistory
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51003, 'CertificateHistory is append-only. Updates and deletes are not allowed.', 1;
END;
GO

-- Certificates issued before this table existed get an 'Issued' event (once per attendee).
INSERT dbo.CertificateHistory (AttendeeId, OrganizationId, CertificateNumber, EventType, PerformedByUserId, PerformedAt)
SELECT a.AttendeeId, a.OrganizationId, a.CertificateNumber, N'Issued', t.ReviewedByUserId, t.ReviewedAt
FROM dbo.SessionAttendees a
JOIN dbo.TrainingSessions t ON t.SessionId = a.SessionId
WHERE a.CertificateNumber IS NOT NULL
  AND t.ReviewedByUserId IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.CertificateHistory h WHERE h.AttendeeId = a.AttendeeId);
GO

/* ---------------------------------------------------------------------
   6. Append-only protection for the application role
   --------------------------------------------------------------------- */

IF DATABASE_PRINCIPAL_ID(N'AeroAuthApp') IS NOT NULL
BEGIN
    DENY UPDATE, DELETE ON dbo.ReviewHistory      TO AeroAuthApp;
    DENY UPDATE, DELETE ON dbo.CertificateHistory TO AeroAuthApp;
END
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'05_review_workflow_certificates')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'05_review_workflow_certificates');
GO
PRINT 'Migration 05 (review workflow, certificates) applied.';
GO
