namespace AeroAuth.Api.Auth;

public interface ICurrentUser
{
    int UserId { get; }
    string Role { get; }
    int? OrganizationId { get; }
    bool IsAdmin { get; }
    bool IsAmo { get; }

    /// <summary>
    /// Tenant isolation. For an External AMO user this ALWAYS returns the user's own organization and
    /// ignores whatever the client asked for. Internal QA users get the organization they requested
    /// (or null for all). It fails closed if an AMO token has no organization.
    /// </summary>
    int? ScopeOrganization(int? requested);
}

public class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private System.Security.Claims.ClaimsPrincipal P => accessor.HttpContext?.User ?? new();

    public int UserId => int.TryParse(P.FindFirst("sub")?.Value, out var id) ? id : 0;
    public string Role => P.FindFirst("role")?.Value ?? "";
    public int? OrganizationId => int.TryParse(P.FindFirst("org")?.Value, out var o) ? o : null;
    public bool IsAdmin => Role == "AdminQA";
    public bool IsAmo => Role == "ExternalAMO";

    public int? ScopeOrganization(int? requested)
    {
        if (!IsAmo) return requested;
        return OrganizationId ?? throw new UnauthorizedAccessException("This account is not linked to an organization.");
    }
}
