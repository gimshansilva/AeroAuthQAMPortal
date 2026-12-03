namespace AeroAuth.Api.Services;

/// <summary>Sends emails. Replace LogNotifier with an SMTP or Microsoft Graph implementation.</summary>
public interface INotifier
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default);
}

public class LogNotifier(ILogger<LogNotifier> log) : INotifier
{
    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        log.LogInformation("EMAIL to {To}: {Subject} | {Body}", to, subject, body);
        return Task.CompletedTask;
    }
}
