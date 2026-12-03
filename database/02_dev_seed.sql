/* AeroAuth development seed data. Run after 01_schema.sql. Sample names only, replace for real use. */
USE AeroAuthDb;
GO

INSERT INTO dbo.Organizations (Name, Abbreviation, QualityContactName, QualityContactEmail, ContractStart) VALUES
    (N'Gulf Aviation Technical', N'GAT', N'GAT Quality', N'quality@gat.example', '2024-01-01'),
    (N'Al Safa Maintenance',     N'ASM', N'ASM Quality', N'qa@alsafa.example',  '2024-06-01');

INSERT INTO dbo.Stations (OrganizationId, StationCode, City)
SELECT OrganizationId, v.Code, v.City
FROM dbo.Organizations o
JOIN (VALUES (N'GAT', N'RUH', N'Riyadh'), (N'GAT', N'JED', N'Jeddah'), (N'ASM', N'DXB', N'Dubai')) v(Org, Code, City)
  ON v.Org = o.Abbreviation;

-- Users: the identity name is what /api/auth/dev-login looks up
INSERT INTO dbo.Users (IdentityName, DisplayName, Role, OrganizationId) VALUES
    (N'admin@aeroauth.local',  N'QA Admin',  N'AdminQA',    NULL),
    (N'viewer@aeroauth.local', N'QA Viewer', N'InternalQA', NULL);
INSERT INTO dbo.Users (IdentityName, DisplayName, Role, OrganizationId)
SELECT N'gat.user@aeroauth.local', N'GAT Quality', N'ExternalAMO', OrganizationId FROM dbo.Organizations WHERE Abbreviation = N'GAT';
INSERT INTO dbo.Users (IdentityName, DisplayName, Role, OrganizationId)
SELECT N'asm.user@aeroauth.local', N'ASM Quality', N'ExternalAMO', OrganizationId FROM dbo.Organizations WHERE Abbreviation = N'ASM';

INSERT INTO dbo.AircraftTypes (Name) VALUES (N'A320'), (N'A330');
INSERT INTO dbo.FreezeReasons (Reason) VALUES
    (N'Authorization under review'), (N'Training lapsed'), (N'Left the organization'), (N'Audit finding');

-- One approved trainer at GAT/RUH, with an AML and AML-endorsed scope
INSERT INTO dbo.Staff (OrganizationId, StationId, StaffNumber, FullName, Email, IsTrainer, ReviewStatus, ReviewedByUserId, ReviewedAt)
SELECT o.OrganizationId, st.StationId, N'G-1021', N'Omar Haddad', N'omar@gat.example', 1, N'Approved', u.UserId, SYSUTCDATETIME()
FROM dbo.Organizations o
JOIN dbo.Stations st ON st.OrganizationId = o.OrganizationId AND st.StationCode = N'RUH'
CROSS JOIN dbo.Users u
WHERE o.Abbreviation = N'GAT' AND u.IdentityName = N'admin@aeroauth.local';

INSERT INTO dbo.StaffAml (StaffId, NaaId, AmlNumber, IssueDate, ExpiryDate)
SELECT s.StaffId, n.NaaId, N'4471', '2024-08-01', '2027-08-01'
FROM dbo.Staff s CROSS JOIN dbo.IssuingNaas n
WHERE s.StaffNumber = N'G-1021' AND n.Code = N'CAASL';

INSERT INTO dbo.StaffScope (StaffId, AircraftTypeId, ScopeBasis, StaffAmlId, BackingNaaId, Category, Level, Location, EffectiveFrom, EffectiveTo)
SELECT s.StaffId, a.AircraftTypeId, N'AMLEndorsed', l.StaffAmlId, l.NaaId, N'B1', N'Line', N'RUH', '2025-01-01', '2027-08-01'
FROM dbo.Staff s
JOIN dbo.StaffAml l ON l.StaffId = s.StaffId
CROSS JOIN dbo.AircraftTypes a
WHERE s.StaffNumber = N'G-1021' AND a.Name = N'A320';

INSERT INTO dbo.TrainingMaterials (Title, ModuleType, Edition, FilePath) VALUES
    (N'Procedures Manual',  N'Procedures', N'Rev 5', N'/materials/procedures-rev5.pdf'),
    (N'Procedures Refresher', N'Refresher', N'2026',  N'/materials/refresher-2026.pdf');

INSERT INTO dbo.CaaslApprovals (OrganizationId, ReferenceNumber, ValidTo)
SELECT OrganizationId, v.Ref, v.ValidTo
FROM dbo.Organizations o
JOIN (VALUES (N'GAT', N'CAASL/AMO/118', CAST('2026-11-14' AS date)), (N'ASM', N'CAASL/AMO/203', CAST('2027-04-30' AS date))) v(Org, Ref, ValidTo)
  ON v.Org = o.Abbreviation;
GO
PRINT 'Seed data inserted.';
GO
