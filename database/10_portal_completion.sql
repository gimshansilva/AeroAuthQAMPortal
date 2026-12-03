/* AeroAuth - Migration 10: portal completion
   Adds verification, trainer evidence, document archive and station status history.
   Safe to re-run.
*/
USE AeroAuthDb;
GO
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF COL_LENGTH(N'dbo.Staff', N'LastVerifiedDate') IS NULL
    ALTER TABLE dbo.Staff ADD
        LastVerifiedDate DATE NULL,
        VerificationThresholdDays INT NOT NULL
            CONSTRAINT DF_Staff_VerificationThreshold DEFAULT 30;
GO

IF OBJECT_ID(N'dbo.VerificationLog', N'U') IS NULL
    CREATE TABLE dbo.VerificationLog (
        VerificationLogId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_VerificationLog PRIMARY KEY,
        StaffId INT NOT NULL,
        OrganizationId INT NOT NULL,
        VerifiedByUserId INT NOT NULL,
        VerifiedAt DATETIME2(3) NOT NULL CONSTRAINT DF_VerificationLog_VerifiedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_VerificationLog_Staff FOREIGN KEY (StaffId) REFERENCES dbo.Staff (StaffId),
        CONSTRAINT FK_VerificationLog_Organization FOREIGN KEY (OrganizationId) REFERENCES dbo.Organizations (OrganizationId),
        CONSTRAINT FK_VerificationLog_User FOREIGN KEY (VerifiedByUserId) REFERENCES dbo.Users (UserId)
    );
GO

IF OBJECT_ID(N'dbo.TrainerNominationEvidence', N'U') IS NULL
    CREATE TABLE dbo.TrainerNominationEvidence (
        EvidenceId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TrainerNominationEvidence PRIMARY KEY,
        TrainerNominationId INT NOT NULL,
        Basis NVARCHAR(100) NOT NULL,
        DocumentPath NVARCHAR(500) NOT NULL,
        DocumentName NVARCHAR(200) NULL,
        SubmittedAt DATETIME2(3) NOT NULL CONSTRAINT DF_TrainerEvidence_SubmittedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_TrainerEvidence_Nomination FOREIGN KEY (TrainerNominationId)
            REFERENCES dbo.TrainerNominations (TrainerNominationId)
            ON DELETE CASCADE,
        CONSTRAINT CK_TrainerEvidence_Basis CHECK (Basis IN (
            N'Train-the-trainer qualification',
            N'Equivalent letter from another operator',
            N'CAMO QM letter of acceptance',
            N'Other'))
    );
GO

IF OBJECT_ID(N'dbo.StationStatusLog', N'U') IS NULL
    CREATE TABLE dbo.StationStatusLog (
        StationStatusLogId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_StationStatusLog PRIMARY KEY,
        StationId INT NOT NULL,
        IsActive BIT NOT NULL,
        Reason NVARCHAR(500) NOT NULL,
        PerformedByUserId INT NOT NULL,
        PerformedAt DATETIME2(3) NOT NULL CONSTRAINT DF_StationStatusLog_PerformedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_StationStatusLog_Station FOREIGN KEY (StationId) REFERENCES dbo.Stations (StationId),
        CONSTRAINT FK_StationStatusLog_User FOREIGN KEY (PerformedByUserId) REFERENCES dbo.Users (UserId)
    );
GO

IF OBJECT_ID(N'dbo.DocumentArchive', N'U') IS NULL
    CREATE TABLE dbo.DocumentArchive (
        DocumentArchiveId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DocumentArchive PRIMARY KEY,
        DocumentType NVARCHAR(30) NOT NULL,
        ReferenceNumber NVARCHAR(60) NOT NULL,
        OrganizationId INT NOT NULL,
        StaffId INT NULL,
        FilePath NVARCHAR(500) NOT NULL,
        Status NVARCHAR(20) NOT NULL CONSTRAINT DF_DocumentArchive_Status DEFAULT 'Issued',
        IssuedAt DATETIME2(3) NOT NULL CONSTRAINT DF_DocumentArchive_IssuedAt DEFAULT SYSUTCDATETIME(),
        IssuedByUserId INT NOT NULL,
        ReplacedByReference NVARCHAR(60) NULL,
        Reason NVARCHAR(500) NULL,
        CONSTRAINT FK_DocumentArchive_Organization FOREIGN KEY (OrganizationId) REFERENCES dbo.Organizations (OrganizationId),
        CONSTRAINT FK_DocumentArchive_Staff FOREIGN KEY (StaffId) REFERENCES dbo.Staff (StaffId),
        CONSTRAINT FK_DocumentArchive_User FOREIGN KEY (IssuedByUserId) REFERENCES dbo.Users (UserId),
        CONSTRAINT CK_DocumentArchive_Status CHECK (Status IN ('Issued', 'Superseded', 'VOID'))
    );
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_DocumentArchive_Reference' AND object_id = OBJECT_ID(N'dbo.DocumentArchive'))
    CREATE UNIQUE INDEX UX_DocumentArchive_Reference ON dbo.DocumentArchive (ReferenceNumber);
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'10_portal_completion')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'10_portal_completion');
GO
PRINT 'Migration 10 (portal completion) applied.';
GO
