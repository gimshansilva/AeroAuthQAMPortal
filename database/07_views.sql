/* =====================================================================
   AeroAuth - Migration 07: views
   Requires: 06_domain_extensions.sql.  Safe to re-run (CREATE OR ALTER).

   These views hold the derived "status" rules in ONE place, so the
   dashboard, lists, reports and notifications all agree.
   Dates are compared in UTC, the same as the rest of the application.

   vw_ScopeAuthorizations       one row per scope, with its state
       ScopeState: Pending | Rejected | Returned   (scope not yet released by QA)
                   Scheduled                       (approved, starts in the future)
                   Active                          (approved and in effect today)
                   Expired                         (approved, effective end has passed)
       EffectiveEnd is the earlier of the scope's EffectiveTo and, for an
       AML-endorsed scope, the expiry of the licence behind it. A scope
       cannot outlast the licence that backs it. (Assumption: confirm.)

   vw_StaffAuthorizationStatus   one row per staff member
       AuthorizationStatus, first match wins:
       Rejected | Pending | Returned   (review gate)
       Inactive                        (IsActive = 0)
       Frozen                          (IsFrozen = 1)
       NoScope                         (approved but no released scope)
       Active | Scheduled | Expired    (from the released scopes)

   vw_OrganizationCaaslStatus    one row per organization
       CaaslState: None (no active approval) | Expired (all active ones
       past ValidTo) | Valid. DaysToExpiry is for the nearest valid one.

   vw_AuditTrail                 AdminActionsLog + AuditLog as one list
   vw_ReviewQueue                now also lists scopes waiting for review
   ===================================================================== */

USE AeroAuthDb;
GO
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL
   OR NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'06_domain_extensions')
    THROW 50001, N'Run 06_domain_extensions.sql first.', 1;
GO

CREATE OR ALTER VIEW dbo.vw_ScopeAuthorizations
AS
SELECT  sc.ScopeId,
        sc.StaffId,
        s.OrganizationId,
        s.StationId,
        sc.AircraftTypeId,
        t.Name                AS AircraftType,
        sc.ScopeBasis,
        sc.Category,
        sc.Level,
        sc.Location,
        sc.StaffAmlId,
        sc.EffectiveFrom,
        sc.EffectiveTo,
        a.ExpiryDate          AS AmlExpiryDate,
        x.EffectiveEnd,
        sc.ReviewStatus       AS ScopeReviewStatus,
        CAST(CASE WHEN sc.ReviewStatus <> 'Approved'                                THEN sc.ReviewStatus
                  WHEN sc.EffectiveFrom > x.Today                                   THEN 'Scheduled'
                  WHEN x.EffectiveEnd IS NOT NULL AND x.EffectiveEnd < x.Today      THEN 'Expired'
                  ELSE 'Active' END AS NVARCHAR(10)) AS ScopeState,
        CASE WHEN x.EffectiveEnd IS NULL THEN NULL
             ELSE DATEDIFF(day, x.Today, x.EffectiveEnd) END AS DaysToExpiry
FROM    dbo.StaffScope     AS sc
JOIN    dbo.Staff          AS s ON s.StaffId = sc.StaffId
JOIN    dbo.AircraftTypes  AS t ON t.AircraftTypeId = sc.AircraftTypeId
LEFT JOIN dbo.StaffAml     AS a ON a.StaffAmlId = sc.StaffAmlId
CROSS APPLY (SELECT CAST(SYSUTCDATETIME() AS date) AS Today,
                    CASE WHEN a.ExpiryDate IS NULL        THEN sc.EffectiveTo
                         WHEN sc.EffectiveTo IS NULL      THEN a.ExpiryDate
                         WHEN a.ExpiryDate < sc.EffectiveTo THEN a.ExpiryDate
                         ELSE sc.EffectiveTo END AS EffectiveEnd) AS x;
GO

CREATE OR ALTER VIEW dbo.vw_StaffAuthorizationStatus
AS
SELECT  s.StaffId,
        s.OrganizationId,
        s.StationId,
        s.IsActive,
        s.IsFrozen,
        s.ReviewStatus,
        ISNULL(x.ApprovedScopes, 0) AS ApprovedScopes,
        ISNULL(x.ActiveScopes, 0)   AS ActiveScopes,
        x.EarliestScopeEnd,          -- earliest end date among the active scopes that have one
        CAST(CASE WHEN s.ReviewStatus = 'Rejected'            THEN 'Rejected'
                  WHEN s.ReviewStatus = 'Pending'             THEN 'Pending'
                  WHEN s.ReviewStatus = 'Returned'            THEN 'Returned'
                  WHEN s.IsActive = 0                         THEN 'Inactive'
                  WHEN s.IsFrozen = 1                         THEN 'Frozen'
                  WHEN ISNULL(x.ApprovedScopes, 0) = 0        THEN 'NoScope'
                  WHEN ISNULL(x.ActiveScopes, 0) > 0          THEN 'Active'
                  WHEN ISNULL(x.ScheduledScopes, 0) > 0       THEN 'Scheduled'
                  ELSE 'Expired' END AS NVARCHAR(10)) AS AuthorizationStatus
FROM    dbo.Staff AS s
OUTER APPLY (
    SELECT  COUNT(*) AS ApprovedScopes,
            SUM(CASE WHEN v.ScopeState = 'Active'    THEN 1 ELSE 0 END) AS ActiveScopes,
            SUM(CASE WHEN v.ScopeState = 'Scheduled' THEN 1 ELSE 0 END) AS ScheduledScopes,
            MIN(CASE WHEN v.ScopeState = 'Active'    THEN v.EffectiveEnd END) AS EarliestScopeEnd
    FROM    dbo.vw_ScopeAuthorizations AS v
    WHERE   v.StaffId = s.StaffId AND v.ScopeReviewStatus = 'Approved'
) AS x;
GO

CREATE OR ALTER VIEW dbo.vw_OrganizationCaaslStatus
AS
SELECT  o.OrganizationId,
        o.Name,
        o.Abbreviation,
        o.IsActive,
        ISNULL(x.ActiveApprovals, 0) AS ActiveApprovals,
        ISNULL(x.ValidApprovals, 0)  AS ValidApprovals,
        x.NearestValidTo,
        CASE WHEN x.NearestValidTo IS NULL THEN NULL
             ELSE DATEDIFF(day, CAST(SYSUTCDATETIME() AS date), x.NearestValidTo) END AS DaysToExpiry,
        CAST(CASE WHEN ISNULL(x.ActiveApprovals, 0) = 0 THEN 'None'
                  WHEN ISNULL(x.ValidApprovals, 0)  = 0 THEN 'Expired'
                  ELSE 'Valid' END AS NVARCHAR(10)) AS CaaslState
FROM    dbo.Organizations AS o
OUTER APPLY (
    SELECT  COUNT(*) AS ActiveApprovals,
            SUM(CASE WHEN a.ValidTo >= CAST(SYSUTCDATETIME() AS date) THEN 1 ELSE 0 END) AS ValidApprovals,
            MIN(CASE WHEN a.ValidTo >= CAST(SYSUTCDATETIME() AS date) THEN a.ValidTo END) AS NearestValidTo
    FROM    dbo.CaaslApprovals AS a
    WHERE   a.OrganizationId = o.OrganizationId AND a.Status = 'Active'
) AS x;
GO

CREATE OR ALTER VIEW dbo.vw_AuditTrail
AS
SELECT  CAST(CONCAT(N'L', l.AuditId) AS NVARCHAR(30)) AS AuditKey,
        CAST(N'AuditLog' AS NVARCHAR(20))             AS Source,
        l.UserId,
        l.Username,
        l.OrganizationId,
        CAST(l.ActionType AS NVARCHAR(40))            AS ActionType,
        CAST(l.EntityType AS NVARCHAR(60))            AS EntityType,
        l.EntityId,
        l.Description,
        l.OldValue,
        l.NewValue,
        l.IpAddress,
        l.CreatedAt
FROM    dbo.AuditLog AS l
UNION ALL
SELECT  CAST(CONCAT(N'A', a.ActionId) AS NVARCHAR(30)),
        N'AdminActions',
        a.UserId,
        u.IdentityName,
        s.OrganizationId,
        a.ActionType,
        COALESCE(a.TargetTable, N'Staff'),
        COALESCE(a.TargetKey, CAST(a.StaffId AS NVARCHAR(50))),
        CAST(CONCAT(a.ActionType, COALESCE(N' - ' + fr.Reason, N''), COALESCE(N': ' + a.Notes, N'')) AS NVARCHAR(1000)),
        a.OldValue,
        a.NewValue,
        CAST(NULL AS NVARCHAR(45)),
        a.ActionAt
FROM    dbo.AdminActionsLog AS a
JOIN    dbo.Users           AS u  ON u.UserId = a.UserId
LEFT JOIN dbo.Staff         AS s  ON s.StaffId = a.StaffId
LEFT JOIN dbo.FreezeReasons AS fr ON fr.FreezeReasonId = a.FreezeReasonId;
GO

-- Same two branches as in 01_schema.sql, plus scopes that wait for review on an already approved staff member.
CREATE OR ALTER VIEW dbo.vw_ReviewQueue
AS
SELECT  CAST('Staff' AS NVARCHAR(20))      AS ItemType,
        s.StaffId                           AS ItemId,
        s.OrganizationId,
        s.FullName                          AS Description,
        s.CreatedAt                         AS SubmittedAt
FROM    dbo.Staff AS s
WHERE   s.ReviewStatus = 'Pending'
UNION ALL
SELECT  CAST('TrainingSession' AS NVARCHAR(20)),
        t.SessionId,
        t.OrganizationId,
        CONCAT(N'Session on ', CONVERT(NVARCHAR(10), t.SessionDate, 120)),
        t.CreatedAt
FROM    dbo.TrainingSessions AS t
WHERE   t.Status = 'Pending'
UNION ALL
SELECT  CAST('StaffScope' AS NVARCHAR(20)),
        sc.ScopeId,
        s.OrganizationId,
        CONCAT(s.FullName, N' - ', ty.Name, N' ', sc.Category, N'/', sc.Level),
        sc.CreatedAt
FROM    dbo.StaffScope AS sc
JOIN    dbo.Staff         AS s  ON s.StaffId = sc.StaffId
JOIN    dbo.AircraftTypes AS ty ON ty.AircraftTypeId = sc.AircraftTypeId
WHERE   sc.ReviewStatus = 'Pending'
  AND   s.ReviewStatus = 'Approved';   -- a scope on a pending staff member is released by the staff review
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE MigrationId = N'07_views')
    INSERT dbo.SchemaMigrations (MigrationId) VALUES (N'07_views');
GO
PRINT 'Migration 07 (views) applied.';
GO
