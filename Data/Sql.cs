namespace AeroAuth.Api.Data;

/// <summary>SQL fragments shared by more than one controller.</summary>
public static class Sql
{
    public const string StaffSelect = @"
        SELECT s.StaffId, s.OrganizationId, o.Abbreviation AS OrganizationAbbreviation,
               s.StationId, st.StationCode, s.StaffNumber, s.FullName, s.Email,
               s.Phone, s.JobTitle, s.StampNumber, s.SignaturePath, s.StampPath,
               s.IsActive, s.IsFrozen, s.IsTrainer, s.ProceduresTrainingComplete,
               s.ReviewStatus, auth.AuthorizationStatus,
               s.LastVerifiedDate,
               CASE WHEN s.ReviewStatus <> 'Approved' THEN 'Pending'
                    WHEN s.LastVerifiedDate IS NULL
                      OR DATEDIFF(day, s.LastVerifiedDate, CAST(SYSUTCDATETIME() AS date)) > COALESCE(cfg.ThresholdDays, s.VerificationThresholdDays, 30)
                    THEN 'Overdue' ELSE 'Verified' END AS VerificationStatus,
               ISNULL(cert.CertCount, 0) AS CertificateCount,
               ISNULL(doc.DocCount, 0) AS DocumentCount
        FROM dbo.Staff s
        JOIN dbo.Organizations o ON o.OrganizationId = s.OrganizationId
        JOIN dbo.Stations st     ON st.StationId = s.StationId
        LEFT JOIN dbo.vw_StaffAuthorizationStatus auth ON auth.StaffId = s.StaffId
        OUTER APPLY (
            SELECT TRY_CAST(SettingValue AS INT) AS ThresholdDays
            FROM dbo.AppSettings
            WHERE SettingKey = N'Verification.OverdueThresholdDays'
        ) cfg
        OUTER APPLY (
            SELECT COUNT(*) AS CertCount
            FROM dbo.DocumentArchive d
            WHERE d.StaffId = s.StaffId AND d.DocumentType = 'Certificate' AND d.Status = 'Issued'
        ) cert
        OUTER APPLY (
            SELECT COUNT(*) AS DocCount
            FROM dbo.DocumentArchive d
            WHERE d.StaffId = s.StaffId AND d.Status <> 'Superseded'
        ) doc";
}
