/* AeroAuth - Migration 11: document actions and OTP authentication support */
USE AeroAuthDb;
GO
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.Organizations', N'Address') IS NULL
    ALTER TABLE dbo.Organizations ADD Address NVARCHAR(500) NULL,
        ContractDocumentPath NVARCHAR(500) NULL,
        PrimaryQMAdLogin NVARCHAR(256) NULL;
GO

IF COL_LENGTH(N'dbo.Staff', N'ProceduresTrainingComplete') IS NULL
    ALTER TABLE dbo.Staff ADD ProceduresTrainingComplete BIT NOT NULL
        CONSTRAINT DF_Staff_ProceduresTrainingComplete DEFAULT 0;
GO

IF OBJECT_ID(N'dbo.LoginOtps', N'U') IS NULL
    CREATE TABLE dbo.LoginOtps (
        OtpId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LoginOtps PRIMARY KEY,
        UserId INT NOT NULL,
        CodeHash NVARCHAR(64) NOT NULL,
        Destination NVARCHAR(256) NOT NULL,
        Channel NVARCHAR(20) NOT NULL CONSTRAINT CK_LoginOtps_Channel CHECK (Channel IN ('Email','Mobile')),
        IssuedAt DATETIME2(3) NOT NULL CONSTRAINT DF_LoginOtps_IssuedAt DEFAULT SYSUTCDATETIME(),
        ExpiresAt DATETIME2(3) NOT NULL,
        ConsumedAt DATETIME2(3) NULL,
        CONSTRAINT FK_LoginOtps_User FOREIGN KEY (UserId) REFERENCES dbo.Users(UserId)
    );
GO

IF OBJECT_ID(N'dbo.DocumentActions', N'U') IS NULL
    CREATE TABLE dbo.DocumentActions (
        DocumentActionId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DocumentActions PRIMARY KEY,
        DocumentArchiveId BIGINT NOT NULL,
        ActionType NVARCHAR(20) NOT NULL CONSTRAINT CK_DocumentActions_Type CHECK (ActionType IN ('Resend','Reissue','Void')),
        Reason NVARCHAR(500) NULL,
        PerformedByUserId INT NOT NULL,
        PerformedAt DATETIME2(3) NOT NULL CONSTRAINT DF_DocumentActions_PerformedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_DocumentActions_Document FOREIGN KEY (DocumentArchiveId) REFERENCES dbo.DocumentArchive(DocumentArchiveId),
        CONSTRAINT FK_DocumentActions_User FOREIGN KEY (PerformedByUserId) REFERENCES dbo.Users(UserId)
    );
GO

IF COL_LENGTH(N'dbo.TrainingMaterials', N'EffectiveDate') IS NULL
    ALTER TABLE dbo.TrainingMaterials ADD
        EffectiveDate DATE NULL,
        IsSupplementary BIT NOT NULL CONSTRAINT DF_TrainingMaterials_IsSupplementary DEFAULT 0,
        SupplementsModuleType NVARCHAR(10) NULL,
        OrganizationId INT NULL,
        StationId INT NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_TrainingMaterials_IsActive DEFAULT 1,
        CONSTRAINT FK_TrainingMaterials_Organization FOREIGN KEY (OrganizationId) REFERENCES dbo.Organizations(OrganizationId),
        CONSTRAINT FK_TrainingMaterials_Station FOREIGN KEY (OrganizationId, StationId)
            REFERENCES dbo.Stations(OrganizationId, StationId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DocumentArchive_Reference' AND object_id = OBJECT_ID(N'dbo.DocumentArchive'))
    CREATE INDEX IX_DocumentArchive_Reference ON dbo.DocumentArchive(ReferenceNumber, IssuedAt DESC);
GO

IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_DocumentArchive_Reference' AND object_id = OBJECT_ID(N'dbo.DocumentArchive'))
    DROP INDEX UX_DocumentArchive_Reference ON dbo.DocumentArchive;
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'11_pdf_document_control')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'11_pdf_document_control');
GO
PRINT 'Migration 11 (PDF document control) applied.';
