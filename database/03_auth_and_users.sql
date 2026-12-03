/* =====================================================================
   AeroAuth - Migration 03: authentication and user management
   Requires: 01_schema.sql (SQL Server 2016 SP1 or later).

   Adds
   - password hash, lockout, last login and a security stamp on dbo.Users
   - dbo.RevokedTokens        (logout: a signed-out token id is refused until it expires)
   - dbo.PasswordResetTokens  (only a hash of the reset token is stored)
   - dbo.SchemaMigrations     (which scripts have been applied)

   Safe to re-run: every change checks whether it already exists, and no
   existing data is changed or removed.
   If you run it with sqlcmd, add -b so it stops on the first error.

   Password format stored in Users.PasswordHash:
       PBKDF2-SHA256$<iterations>$<salt base64>$<hash base64>
   Existing users keep PasswordHash = NULL until a password is set
   (08_dev_seed_passwords.sql for development, the API for real users).
   A user with no password hash cannot sign in with a password.
   ===================================================================== */

USE AeroAuthDb;
GO
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF OBJECT_ID(N'dbo.Users', N'U') IS NULL
    THROW 50001, N'dbo.Users was not found. Run 01_schema.sql first.', 1;
GO

IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL
    CREATE TABLE dbo.SchemaMigrations (
        MigrationId NVARCHAR(100) NOT NULL CONSTRAINT PK_SchemaMigrations PRIMARY KEY,
        AppliedAt   DATETIME2(3)  NOT NULL CONSTRAINT DF_SchemaMigrations_AppliedAt DEFAULT SYSUTCDATETIME()
    );
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'01_schema')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'01_schema');
GO

/* ---------------------------------------------------------------------
   1. Users: credentials and lockout
   --------------------------------------------------------------------- */

IF COL_LENGTH(N'dbo.Users', N'PasswordHash') IS NULL
BEGIN
    ALTER TABLE dbo.Users ADD
        PasswordHash       NVARCHAR(300)    NULL,
        PasswordChangedAt  DATETIME2(3)     NULL,
        MustChangePassword BIT              NOT NULL CONSTRAINT DF_Users_MustChangePassword DEFAULT 0,
        FailedLoginCount   INT              NOT NULL CONSTRAINT DF_Users_FailedLoginCount   DEFAULT 0,
        LockoutUntil       DATETIME2(3)     NULL,
        LastLoginAt        DATETIME2(3)     NULL,
        -- changes when the password changes or the account is deactivated; tokens carry it and are refused when it differs
        SecurityStamp      UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_Users_SecurityStamp DEFAULT NEWID(),
        UpdatedAt          DATETIME2(3)     NULL;
END
GO

/* ---------------------------------------------------------------------
   2. Signed-out tokens
   --------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.RevokedTokens', N'U') IS NULL
    CREATE TABLE dbo.RevokedTokens (
        Jti       NVARCHAR(64) NOT NULL CONSTRAINT PK_RevokedTokens PRIMARY KEY,   -- the token's "jti" claim
        UserId    INT          NOT NULL,
        RevokedAt DATETIME2(3) NOT NULL CONSTRAINT DF_RevokedTokens_RevokedAt DEFAULT SYSUTCDATETIME(),
        ExpiresAt DATETIME2(3) NOT NULL,                                            -- rows can be purged after this
        CONSTRAINT FK_RevokedTokens_Users FOREIGN KEY (UserId) REFERENCES dbo.Users (UserId)
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RevokedTokens_ExpiresAt' AND object_id = OBJECT_ID(N'dbo.RevokedTokens'))
    CREATE INDEX IX_RevokedTokens_ExpiresAt ON dbo.RevokedTokens (ExpiresAt);
GO

/* ---------------------------------------------------------------------
   3. Password reset
   --------------------------------------------------------------------- */

IF OBJECT_ID(N'dbo.PasswordResetTokens', N'U') IS NULL
    CREATE TABLE dbo.PasswordResetTokens (
        TokenId         BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PasswordResetTokens PRIMARY KEY,
        UserId          INT          NOT NULL,
        TokenHash       BINARY(32)   NOT NULL,          -- SHA-256 of the token that was sent; the token itself is never stored
        ExpiresAt       DATETIME2(3) NOT NULL,
        UsedAt          DATETIME2(3) NULL,
        RequestedFromIp NVARCHAR(45) NULL,
        CreatedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_PasswordResetTokens_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_PasswordResetTokens_Users FOREIGN KEY (UserId) REFERENCES dbo.Users (UserId),
        CONSTRAINT UQ_PasswordResetTokens_Hash UNIQUE (TokenHash)
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PasswordResetTokens_User' AND object_id = OBJECT_ID(N'dbo.PasswordResetTokens'))
    CREATE INDEX IX_PasswordResetTokens_User ON dbo.PasswordResetTokens (UserId, CreatedAt DESC);
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'03_auth_and_users')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'03_auth_and_users');
GO
PRINT 'Migration 03 (auth and users) applied.';
GO
