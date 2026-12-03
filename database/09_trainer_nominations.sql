/* =====================================================================
   AeroAuth - Migration 09: trainer nominations and authorization letters
   Requires: 07_views.sql. Safe to re-run.
   ===================================================================== */

USE AeroAuthDb;
GO
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'07_views')
    THROW 50001, N'Run 07_views.sql first.', 1;
GO

IF OBJECT_ID(N'dbo.TrainerNominations', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TrainerNominations (
        TrainerNominationId       INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TrainerNominations PRIMARY KEY,
        OrganizationId            INT               NOT NULL,
        StaffId                   INT               NOT NULL,
        SubmittedByUserId         INT               NOT NULL,
        Status                    NVARCHAR(10)      NOT NULL CONSTRAINT DF_TrainerNominations_Status DEFAULT 'Pending',
        SubmittedAt               DATETIME2(3)      NOT NULL CONSTRAINT DF_TrainerNominations_SubmittedAt DEFAULT SYSUTCDATETIME(),
        ReviewedByUserId          INT               NULL,
        ReviewedAt                DATETIME2(3)      NULL,
        ReviewComment             NVARCHAR(500)     NULL,
        AuthorizationLetterNumber NVARCHAR(60)      NULL,
        CONSTRAINT FK_TrainerNominations_OrganizationStaff FOREIGN KEY (OrganizationId, StaffId)
            REFERENCES dbo.Staff (OrganizationId, StaffId),
        CONSTRAINT FK_TrainerNominations_SubmittedBy FOREIGN KEY (SubmittedByUserId) REFERENCES dbo.Users (UserId),
        CONSTRAINT FK_TrainerNominations_ReviewedBy FOREIGN KEY (ReviewedByUserId) REFERENCES dbo.Users (UserId),
        CONSTRAINT CK_TrainerNominations_Status CHECK (Status IN ('Pending', 'Approved', 'Rejected')),
        CONSTRAINT CK_TrainerNominations_Review CHECK (
               (Status = 'Pending' AND ReviewedAt IS NULL AND ReviewedByUserId IS NULL AND AuthorizationLetterNumber IS NULL)
            OR (Status = 'Approved' AND ReviewedAt IS NOT NULL AND ReviewedByUserId IS NOT NULL AND AuthorizationLetterNumber IS NOT NULL)
            OR (Status = 'Rejected' AND ReviewedAt IS NOT NULL AND ReviewedByUserId IS NOT NULL AND AuthorizationLetterNumber IS NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TrainerNominations_PendingStaff' AND object_id = OBJECT_ID(N'dbo.TrainerNominations'))
    CREATE UNIQUE INDEX UX_TrainerNominations_PendingStaff ON dbo.TrainerNominations (StaffId) WHERE Status = 'Pending';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TrainerNominations_Letter' AND object_id = OBJECT_ID(N'dbo.TrainerNominations'))
    CREATE UNIQUE INDEX UX_TrainerNominations_Letter ON dbo.TrainerNominations (AuthorizationLetterNumber) WHERE AuthorizationLetterNumber IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TrainerNominations_OrganizationStatus' AND object_id = OBJECT_ID(N'dbo.TrainerNominations'))
    CREATE INDEX IX_TrainerNominations_OrganizationStatus ON dbo.TrainerNominations (OrganizationId, Status, SubmittedAt DESC);
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ReviewHistory_ItemType' AND parent_object_id = OBJECT_ID(N'dbo.ReviewHistory'))
    ALTER TABLE dbo.ReviewHistory DROP CONSTRAINT CK_ReviewHistory_ItemType;
ALTER TABLE dbo.ReviewHistory WITH CHECK ADD CONSTRAINT CK_ReviewHistory_ItemType
    CHECK (ItemType IN ('Staff', 'TrainingSession', 'StaffScope', 'TrainerNomination'));
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'09_trainer_nominations')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'09_trainer_nominations');
GO
PRINT 'Migration 09 (trainer nominations) applied.';
GO