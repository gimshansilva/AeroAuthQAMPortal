using System.ComponentModel.DataAnnotations;

namespace AeroAuth.Api.Models;

// ---- auth
public class LoginRequest
{
    [Required, EmailAddress, StringLength(256)] public string Username { get; set; } = "";
    [Required, StringLength(256)] public string Password { get; set; } = "";
}

public class DevLoginRequest { [Required] public string Identity { get; set; } = ""; }

public class OtpChallengeRequest
{
    [Required, EmailAddress, StringLength(256)] public string Username { get; set; } = "";
}

public class OtpVerifyRequest
{
    [Required, EmailAddress, StringLength(256)] public string Username { get; set; } = "";
    [Required, RegularExpression(@"^\d{6}$")] public string Code { get; set; } = "";
}

public class LoginUserRow : UserRow
{
    public string? PasswordHash { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutUntil { get; set; }
}

public class UserRow
{
    public int UserId { get; set; }
    public string IdentityName { get; set; } = "";
    public string? DisplayName { get; set; }
    public string Role { get; set; } = "";
    public int? OrganizationId { get; set; }
}

// ---- staff
public class StaffListItem
{
    public int StaffId { get; set; }
    public int OrganizationId { get; set; }
    public string OrganizationAbbreviation { get; set; } = "";
    public int StationId { get; set; }
    public string StationCode { get; set; } = "";
    public string StaffNumber { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? JobTitle { get; set; }
    public string? StampNumber { get; set; }
    public string? SignaturePath { get; set; }
    public string? StampPath { get; set; }
    public bool IsActive { get; set; }
    public bool IsFrozen { get; set; }
    public bool IsTrainer { get; set; }
    public bool ProceduresTrainingComplete { get; set; }
    public string ReviewStatus { get; set; } = "";
    public string AuthorizationStatus { get; set; } = "";
    public DateTime? LastVerifiedDate { get; set; }
    public string VerificationStatus { get; set; } = "";
    public int CertificateCount { get; set; }
    public int DocumentCount { get; set; }
}

public class AmlInput
{
    [Required] public int NaaId { get; set; }
    [Required, StringLength(50)] public string AmlNumber { get; set; } = "";
    public DateTime? IssueDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
}

public class ScopeInput
{
    [Required] public int AircraftTypeId { get; set; }
    /// <summary>AMLEndorsed or MOETaskBased.</summary>
    [Required] public string ScopeBasis { get; set; } = "";
    /// <summary>Index into the Aml list of the same request. Required for AMLEndorsed, not allowed for MOETaskBased.</summary>
    public int? AmlIndex { get; set; }
    [Required, StringLength(50)] public string Category { get; set; } = "";
    [Required, StringLength(30)] public string Level { get; set; } = "";
    [StringLength(100)] public string? Location { get; set; }
    [Required] public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
}

public class CreateStaffRequest
{
    /// <summary>Ignored for External AMO users (their own organization is always used).</summary>
    public int? OrganizationId { get; set; }
    [Required] public int StationId { get; set; }
    [Required, StringLength(30)] public string StaffNumber { get; set; } = "";
    [Required, StringLength(150)] public string FullName { get; set; } = "";
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    [StringLength(40)] public string? Phone { get; set; }
    [StringLength(100)] public string? JobTitle { get; set; }
    [StringLength(60)] public string? StampNumber { get; set; }
    [StringLength(500)] public string? SignaturePath { get; set; }
    [StringLength(500)] public string? StampPath { get; set; }
    public List<AmlInput> Aml { get; set; } = new();
    public List<ScopeInput> Scope { get; set; } = new();
}

public class EditStaffRequest
{
    public int? StationId { get; set; }
    [StringLength(150)] public string? FullName { get; set; }
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    [StringLength(40)] public string? Phone { get; set; }
    [StringLength(100)] public string? JobTitle { get; set; }
    [StringLength(60)] public string? StampNumber { get; set; }
    [StringLength(500)] public string? SignaturePath { get; set; }
    [StringLength(500)] public string? StampPath { get; set; }
    public bool? IsActive { get; set; }
    public bool? IsTrainer { get; set; }
    [StringLength(500)] public string? Notes { get; set; }
}

public class ManageScopeRequest
{
    [Required] public int AircraftTypeId { get; set; }
    [Required] public string ScopeBasis { get; set; } = "";
    public int? StaffAmlId { get; set; }
    [Required, StringLength(50)] public string Category { get; set; } = "";
    [Required, StringLength(30)] public string Level { get; set; } = "";
    [StringLength(100)] public string? Location { get; set; }
    [Required] public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    [StringLength(500)] public string? Notes { get; set; }
}

public class EndScopeRequest
{
    [Required] public DateTime EffectiveTo { get; set; }
    [StringLength(500)] public string? Notes { get; set; }
}

public class FreezeRequest
{
    [Required] public int FreezeReasonId { get; set; }
    [StringLength(500)] public string? Notes { get; set; }
}

public class NotesRequest { [StringLength(500)] public string? Notes { get; set; } }

public class VerifyAllRequest
{
    public int? OrganizationId { get; set; }
    public List<int>? StaffIds { get; set; }
}

public class DocumentActionRequest
{
    [Required, StringLength(500)] public string Reason { get; set; } = "";
}

// ---- review
public class DecisionRequest
{
    /// <summary>Approved or Rejected.</summary>
    [Required] public string Decision { get; set; } = "";
    [StringLength(500)] public string? Comment { get; set; }
}

public class ReviewQueueItem
{
    public string ItemType { get; set; } = "";
    public int ItemId { get; set; }
    public int OrganizationId { get; set; }
    public string Description { get; set; } = "";
    public DateTime SubmittedAt { get; set; }
}

public class CreateTrainerNominationRequest
{
    public int? OrganizationId { get; set; }
    [Required] public int StaffId { get; set; }
    public List<TrainerEvidenceInput> Evidence { get; set; } = new();
}

public class TrainerEvidenceInput
{
    [Required, StringLength(100)] public string Basis { get; set; } = "";
    [Required, StringLength(500)] public string DocumentPath { get; set; } = "";
    [StringLength(200)] public string? DocumentName { get; set; }
}

public class TrainerNominationReviewTarget
{
    public int OrganizationId { get; set; }
    public int StaffId { get; set; }
    public string OrganizationAbbreviation { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public DateTime? PriorTrainingDate { get; set; }
    public string? PriorInstructor { get; set; }
    public int Year { get; set; }
}

// ---- training
public class CreateSessionRequest
{
    public int? OrganizationId { get; set; }
    [Required] public int StationId { get; set; }
    [Required] public int TrainerStaffId { get; set; }
    [Required] public DateTime SessionDate { get; set; }
    [StringLength(200)] public string? Venue { get; set; }
    [StringLength(500)] public string? AttendanceSheetPath { get; set; }
    [Required, MinLength(1)] public List<int> MaterialIds { get; set; } = new();
    [Required, MinLength(1)] public List<int> AttendeeStaffIds { get; set; } = new();
}

public class AcknowledgmentRequest
{
    [Required] public int AttendeeId { get; set; }
    [Required] public int SessionModuleId { get; set; }
}

public class TrainingMaterialCreateRequest
{
    [Required, StringLength(200)] public string Title { get; set; } = "";
    [Required, StringLength(10)] public string ModuleType { get; set; } = "";
    [Required, StringLength(30)] public string Edition { get; set; } = "";
    [Required, StringLength(500)] public string FilePath { get; set; } = "";
    public DateTime? EffectiveDate { get; set; }
    public bool IsSupplementary { get; set; }
    [StringLength(10)] public string? SupplementsModuleType { get; set; }
    public int? OrganizationId { get; set; }
    public int? StationId { get; set; }
}

public class SessionInfo
{
    public string Abbreviation { get; set; } = "";
    public int OrganizationId { get; set; }
    public int Year { get; set; }
    public string SessionDateText { get; set; } = "";
    public string? Venue { get; set; }
}

public class CertificateRow
{
    public int AttendeeId { get; set; }
    public string? CertificateNumber { get; set; }
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? ModuleType { get; set; }
    public long? DocumentArchiveId { get; set; }
}

// ---- organizations, stations, approvals, reference, reports
public class InlineStationInput
{
    [Required, StringLength(10)] public string StationCode { get; set; } = "";
    [Required, StringLength(100)] public string City { get; set; } = "";
    [StringLength(150)] public string? StationName { get; set; }
}

public class CreateOrganizationRequest
{
    [Required, StringLength(200)] public string Name { get; set; } = "";
    [Required, StringLength(20)] public string Abbreviation { get; set; } = "";
    [StringLength(150)] public string? QualityContactName { get; set; }
    [EmailAddress, StringLength(256)] public string? QualityContactEmail { get; set; }
    [StringLength(40)] public string? QualityContactPhone { get; set; }
    [Required] public DateTime ContractStart { get; set; }
    public DateTime? ContractEnd { get; set; }
    [StringLength(500)] public string? Address { get; set; }
    [StringLength(500)] public string? ContractDocumentPath { get; set; }
    [EmailAddress, StringLength(256)] public string? PrimaryQMAdLogin { get; set; }
    public List<InlineStationInput> Stations { get; set; } = new();
}

public class UpdateOrganizationRequest : CreateOrganizationRequest
{
    public bool? IsActive { get; set; }
}

public class UpdateStationRequest
{
    [StringLength(10)] public string? StationCode { get; set; }
    [StringLength(100)] public string? City { get; set; }
    [StringLength(150)] public string? StationName { get; set; }
    public bool? IsActive { get; set; }
    [StringLength(500)] public string? Reason { get; set; }
}

public class CreateStationRequest
{
    [Required] public int OrganizationId { get; set; }
    [Required, StringLength(10)] public string StationCode { get; set; } = "";
    [Required, StringLength(100)] public string City { get; set; } = "";
    [StringLength(150)] public string? StationName { get; set; }
}

public class CreateApprovalRequest
{
    [Required] public int OrganizationId { get; set; }
    [Required, StringLength(60)] public string ReferenceNumber { get; set; } = "";
    [Required] public DateTime ValidTo { get; set; }
}

public class RemarkRequest { [Required, StringLength(1000)] public string Remark { get; set; } = ""; }

public class ReferenceCreateRequest
{
    /// <summary>Aircraft type name, NAA code, or freeze reason text.</summary>
    [Required, StringLength(200)] public string Value { get; set; } = "";
    /// <summary>Full NAA name. Only used for issuing-naas.</summary>
    [StringLength(200)] public string? Description { get; set; }
}

public class ActiveRequest { public bool IsActive { get; set; } }

public class RegisterFilterRequest
{
    public int? OrganizationId { get; set; }
    public List<int>? StationIds { get; set; }
    public string? Search { get; set; }
    public string? Status { get; set; }
    public string? VerificationStatus { get; set; }
    public int? AircraftTypeId { get; set; }
    public string? ScopeBasis { get; set; }
    public string? Category { get; set; }
    public bool IncludeFrozen { get; set; }
    public bool IncludeInactive { get; set; }
}

public class ScopeRow
{
    public int StaffId { get; set; }
    public string AircraftType { get; set; } = "";
    public string ScopeBasis { get; set; } = "";
    public string Category { get; set; } = "";
    public string Level { get; set; } = "";
    public string? Location { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
}
