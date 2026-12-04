namespace AeroAuth.Api.Data;

/// <summary>SQL fragments shared by more than one controller.</summary>
public static class Sql
{
    public const string StaffSelect = @"
        SELECT s.StaffId, s.OrganizationId, o.Abbreviation AS OrganizationAbbreviation,
               s.StationId, st.StationCode, s.StaffNumber, s.FullName, s.Email,
             s.IsActive, s.IsFrozen, s.IsTrainer, s.ProceduresTrainingComplete, s.ReviewStatus, auth.AuthorizationStatus,
             s.LastVerifiedDate,
             CASE WHEN s.ReviewStatus <> 'Approved' THEN 'Pending'
                  WHEN s.LastVerifiedDate IS NULL
                    OR DATEDIFF(day, s.LastVerifiedDate, CAST(SYSUTCDATETIME() AS date)) > s.VerificationThresholdDays
                  THEN 'Overdue' ELSE 'Verified' END AS VerificationStatus
        FROM dbo.Staff s
        JOIN dbo.Organizations o ON o.OrganizationId = s.OrganizationId
         JOIN dbo.Stations st     ON st.StationId = s.StationId
         LEFT JOIN dbo.vw_StaffAuthorizationStatus auth ON auth.StaffId = s.StaffId";
}
