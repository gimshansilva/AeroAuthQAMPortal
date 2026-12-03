/* =====================================================================
   AeroAuth - 08: DEVELOPMENT ONLY. Sets a known password on the four
   users created by 02_dev_seed.sql so you can sign in locally.

       Password for all four:  AeroAuth#Dev2026

   NEVER run this against a shared, test or production database.
   For real users, an Admin QA creates the account in the portal and the
   user sets their own password.

   Each hash uses its own random salt, in the format
       PBKDF2-SHA256$<iterations>$<salt base64>$<hash base64>
   Only users that have no password yet are changed, so re-running does
   not overwrite a password someone has since changed.
   Requires: 03_auth_and_users.sql and 02_dev_seed.sql.
   ===================================================================== */

USE AeroAuthDb;
GO
SET NOCOUNT ON;
GO

UPDATE dbo.Users SET PasswordHash = N'PBKDF2-SHA256$600000$71hSAu5bs4Zf7egwpLPfOg==$SrX3p/kEqm+8qrIhEy9dWdyi0fHVN2zvkznzjin2yuo=',
                     PasswordChangedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
WHERE IdentityName = N'admin@aeroauth.local' AND PasswordHash IS NULL;

UPDATE dbo.Users SET PasswordHash = N'PBKDF2-SHA256$600000$fok7e5FSEIsxHLk9GUpzpg==$lthxE7630zx1CEtb1SGN49SyNVA+5lvaKywql/i1jZo=',
                     PasswordChangedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
WHERE IdentityName = N'viewer@aeroauth.local' AND PasswordHash IS NULL;

UPDATE dbo.Users SET PasswordHash = N'PBKDF2-SHA256$600000$lEDCYnwW6Fs7NipbCoYF5Q==$DTM1eCrkYdPqnLAdtrB+lRXy7VDDMSadEZ0sqtRJDO8=',
                     PasswordChangedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
WHERE IdentityName = N'gat.user@aeroauth.local' AND PasswordHash IS NULL;

UPDATE dbo.Users SET PasswordHash = N'PBKDF2-SHA256$600000$KVEOKKYD/lt7PfW6EoSd7g==$Kr8Yz4X7+5Kj8tr1et+aG8lycRIYR49zAKs32b7TgCI=',
                     PasswordChangedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
WHERE IdentityName = N'asm.user@aeroauth.local' AND PasswordHash IS NULL;
GO

PRINT 'Development passwords set (AeroAuth#Dev2026).';
GO
