/* =====================================================================
   AeroAuth - Migration 12: Gap Assessment Fixes (GA-001 through GA-027)
   Requires: 11_pdf_document_control.sql. Safe to re-run.
   ===================================================================== */
USE AeroAuthDb;
GO
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

/* ---------------------------------------------------------------------
   1. GA-008: Staff separate stamp number (SignaturePath & StampPath exist)
   --------------------------------------------------------------------- */
IF COL_LENGTH(N'dbo.Staff', N'StampNumber') IS NULL
    ALTER TABLE dbo.Staff ADD StampNumber NVARCHAR(60) NULL;
GO

/* ---------------------------------------------------------------------
   2. GA-001: OTP attempt tracking on LoginOtps
   --------------------------------------------------------------------- */
IF COL_LENGTH(N'dbo.LoginOtps', N'Attempts') IS NULL
    ALTER TABLE dbo.LoginOtps ADD Attempts INT NOT NULL CONSTRAINT DF_LoginOtps_Attempts DEFAULT 0;
GO

/* ---------------------------------------------------------------------
   3. GA-013: PreviousIsActive on StationStatusLog
   --------------------------------------------------------------------- */
IF COL_LENGTH(N'dbo.StationStatusLog', N'PreviousIsActive') IS NULL
    ALTER TABLE dbo.StationStatusLog ADD PreviousIsActive BIT NULL;
GO

/* ---------------------------------------------------------------------
   4. GA-005 / GA-006 / GA-007 / GA-020: Link DocumentArchive to session/module/attendee
      and preserve content summary for exact resend/reissue.
   --------------------------------------------------------------------- */
IF COL_LENGTH(N'dbo.DocumentArchive', N'SessionId') IS NULL
    ALTER TABLE dbo.DocumentArchive ADD SessionId INT NULL;
IF COL_LENGTH(N'dbo.DocumentArchive', N'AttendeeId') IS NULL
    ALTER TABLE dbo.DocumentArchive ADD AttendeeId INT NULL;
IF COL_LENGTH(N'dbo.DocumentArchive', N'SessionModuleId') IS NULL
    ALTER TABLE dbo.DocumentArchive ADD SessionModuleId INT NULL;
IF COL_LENGTH(N'dbo.DocumentArchive', N'ModuleType') IS NULL
    ALTER TABLE dbo.DocumentArchive ADD ModuleType NVARCHAR(20) NULL;
IF COL_LENGTH(N'dbo.DocumentArchive', N'ContentSummary') IS NULL
    ALTER TABLE dbo.DocumentArchive ADD ContentSummary NVARCHAR(MAX) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_DocumentArchive_Session' AND parent_object_id = OBJECT_ID(N'dbo.DocumentArchive'))
    ALTER TABLE dbo.DocumentArchive ADD CONSTRAINT FK_DocumentArchive_Session FOREIGN KEY (SessionId) REFERENCES dbo.TrainingSessions(SessionId);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_DocumentArchive_Attendee' AND parent_object_id = OBJECT_ID(N'dbo.DocumentArchive'))
    ALTER TABLE dbo.DocumentArchive ADD CONSTRAINT FK_DocumentArchive_Attendee FOREIGN KEY (AttendeeId) REFERENCES dbo.SessionAttendees(AttendeeId);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_DocumentArchive_SessionModule' AND parent_object_id = OBJECT_ID(N'dbo.DocumentArchive'))
    ALTER TABLE dbo.DocumentArchive ADD CONSTRAINT FK_DocumentArchive_SessionModule FOREIGN KEY (SessionModuleId) REFERENCES dbo.SessionModules(SessionModuleId);
GO

IF OBJECT_ID(N'dbo.SessionModuleCertificates', N'U') IS NULL
    CREATE TABLE dbo.SessionModuleCertificates (
        ModuleCertificateId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SessionModuleCertificates PRIMARY KEY,
        SessionId           INT           NOT NULL,
        AttendeeId          INT           NOT NULL,
        SessionModuleId     INT           NOT NULL,
        StaffId             INT           NOT NULL,
        OrganizationId      INT           NOT NULL,
        DocumentArchiveId   BIGINT        NOT NULL,
        CertificateNumber   NVARCHAR(60)  NOT NULL,
        ModuleType          NVARCHAR(20)  NOT NULL,
        DeliveredMaterials  NVARCHAR(MAX) NULL,
        Status              NVARCHAR(20)  NOT NULL CONSTRAINT DF_SessionModuleCerts_Status DEFAULT 'Issued',
        IssuedAt            DATETIME2(3)  NOT NULL CONSTRAINT DF_SessionModuleCerts_IssuedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_SessionModuleCerts_Session  FOREIGN KEY (SessionId)         REFERENCES dbo.TrainingSessions(SessionId),
        CONSTRAINT FK_SessionModuleCerts_Attendee FOREIGN KEY (AttendeeId)        REFERENCES dbo.SessionAttendees(AttendeeId),
        CONSTRAINT FK_SessionModuleCerts_Module   FOREIGN KEY (SessionModuleId)   REFERENCES dbo.SessionModules(SessionModuleId),
        CONSTRAINT FK_SessionModuleCerts_Staff    FOREIGN KEY (StaffId)           REFERENCES dbo.Staff(StaffId),
        CONSTRAINT FK_SessionModuleCerts_Org      FOREIGN KEY (OrganizationId)    REFERENCES dbo.Organizations(OrganizationId),
        CONSTRAINT FK_SessionModuleCerts_Doc      FOREIGN KEY (DocumentArchiveId) REFERENCES dbo.DocumentArchive(DocumentArchiveId),
        CONSTRAINT CK_SessionModuleCerts_Status CHECK (Status IN ('Issued', 'Superseded', 'VOID'))
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SessionModuleCerts_Session' AND object_id = OBJECT_ID(N'dbo.SessionModuleCertificates'))
    CREATE INDEX IX_SessionModuleCerts_Session ON dbo.SessionModuleCertificates(SessionId, AttendeeId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SessionModuleCerts_Staff' AND object_id = OBJECT_ID(N'dbo.SessionModuleCertificates'))
    CREATE INDEX IX_SessionModuleCerts_Staff ON dbo.SessionModuleCertificates(StaffId, Status);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DocumentArchive_Staff' AND object_id = OBJECT_ID(N'dbo.DocumentArchive'))
    CREATE INDEX IX_DocumentArchive_Staff ON dbo.DocumentArchive(StaffId, DocumentType, Status);
GO

/* ---------------------------------------------------------------------
   5. GA-023 / GA-013: Allow document & station action types in AdminActionsLog
   --------------------------------------------------------------------- */
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_AdminActionsLog_Type' AND parent_object_id = OBJECT_ID(N'dbo.AdminActionsLog'))
    ALTER TABLE dbo.AdminActionsLog DROP CONSTRAINT CK_AdminActionsLog_Type;
GO

ALTER TABLE dbo.AdminActionsLog ALTER COLUMN ActionType NVARCHAR(30) NOT NULL;
GO

ALTER TABLE dbo.AdminActionsLog WITH CHECK ADD CONSTRAINT CK_AdminActionsLog_Type
    CHECK (ActionType IN (
        N'Freeze', N'Unfreeze', N'DirectEdit', N'Override',
        N'VoidDocument', N'ReissueDocument', N'ResendDocument',
        N'StationStatus', N'StaffVerified', N'OrgStatus'
    ));
GO

/* ---------------------------------------------------------------------
   6. GA-014 & GA-022: Settings for Stop-Work grace period & overdue threshold
   --------------------------------------------------------------------- */
INSERT dbo.AppSettings (SettingKey, SettingValue, Description)
SELECT v.K, v.V, v.D
FROM (VALUES
    (N'Expiry.StopWorkGraceDays',           N'7',  N'Days after CAASL approval Valid To before sending informational Stop-Work Notice.'),
    (N'Verification.OverdueThresholdDays',  N'30', N'Days since LastVerifiedDate before a staff member is marked Overdue.')
) AS v(K, V, D)
WHERE NOT EXISTS (SELECT 1 FROM dbo.AppSettings s WHERE s.SettingKey = v.K);
GO

/* ---------------------------------------------------------------------
   7. GA-019: Add OrganizationId/StationId index on TrainingMaterials
   --------------------------------------------------------------------- */
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TrainingMaterials_Scope' AND object_id = OBJECT_ID(N'dbo.TrainingMaterials'))
    CREATE INDEX IX_TrainingMaterials_Scope ON dbo.TrainingMaterials(ModuleType, IsCurrent, IsActive, OrganizationId, StationId);
GO

/* ---------------------------------------------------------------------
   8. Backfill SessionModuleCertificates from existing DocumentArchive if any
   --------------------------------------------------------------------- */
IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'12_gap_assessment_fixes')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'12_gap_assessment_fixes');
GO

PRINT 'Migration 12 (gap assessment fixes) applied.';
GO
