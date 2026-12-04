using System.Net.Http.Json;
using CampusUpdate.Domain.Users;
using Microsoft.Extensions.Options;
namespace CampusUpdate.Api.Auth;

public interface IEmailSender
{
    Task SendVerificationAsync(string email, string code, CancellationToken ct);
    Task SendPasswordResetAsync(string email, string code, CancellationToken ct);
    Task SendLeadAdminPasswordSetupAsync(string email, string code, CancellationToken ct);
    Task SendAdministratorInvitationAsync(string email, string firstName, UserRole role, string code, CancellationToken ct);
}

public sealed class ResendEmailSender(HttpClient client, IOptions<EmailOptions> options) : IEmailSender
{
    private readonly EmailOptions settings = options.Value;
    public async Task SendVerificationAsync(string email, string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.From)) throw new InvalidOperationException("Email delivery is not configured.");
        using var response = await client.PostAsJsonAsync("/emails", new { from = settings.From, to = new[] { email }, subject = "Campus Update verification code", html = $"<p>Your Campus Update verification code is <strong>{code}</strong>.</p><p>This code expires in 10 minutes.</p>" }, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Email delivery failed.");
    }

    public async Task SendPasswordResetAsync(string email, string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.From)) throw new InvalidOperationException("Email delivery is not configured.");
        using var response = await client.PostAsJsonAsync("/emails", new
        {
            from = settings.From,
            to = new[] { email },
            subject = "Reset your Campus Update password",
            html = $"<p>Your Campus Update password reset code is <strong>{code}</strong>.</p><p>This code expires in 15 minutes. If you did not request this, you can ignore this email.</p>"
        }, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Email delivery failed.");
    }

    public async Task SendLeadAdminPasswordSetupAsync(string email, string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.From))
            throw new InvalidOperationException("Email delivery is not configured.");
        if (!Uri.TryCreate(settings.PasswordResetUrl, UriKind.Absolute, out var resetUri) ||
            resetUri.Scheme is not ("https" or "http"))
            throw new InvalidOperationException("The password reset page URL is not configured.");

        var builder = new UriBuilder(resetUri);
        var query = System.Web.HttpUtility.ParseQueryString(builder.Query);
        query["email"] = email;
        query["code"] = code;
        builder.Query = query.ToString();
        var resetLink = System.Net.WebUtility.HtmlEncode(builder.Uri.ToString());
        using var response = await client.PostAsJsonAsync("/emails", new
        {
            from = settings.From,
            to = new[] { email },
            subject = "Set your Campus Update Lead Admin password",
            html = $"<p>Your Lead School Admin account is ready.</p><p><a href=\"{resetLink}\">Set your password</a></p><p>This link expires in 15 minutes and can only be used once.</p>"
        }, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Email delivery failed.");
    }

    public async Task SendAdministratorInvitationAsync(string email, string firstName, UserRole role, string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.From))
            throw new InvalidOperationException("Email delivery is not configured.");
        if (!Uri.TryCreate(settings.PasswordResetUrl, UriKind.Absolute, out var resetUri) ||
            resetUri.Scheme is not ("https" or "http"))
            throw new InvalidOperationException("The password setup page URL is not configured.");

        var builder = new UriBuilder(resetUri);
        var query = System.Web.HttpUtility.ParseQueryString(builder.Query);
        query["email"] = email;
        query["code"] = code;
        query["invite"] = "true";
        builder.Query = query.ToString();
        var setupLink = System.Net.WebUtility.HtmlEncode(builder.Uri.ToString());
        using var response = await client.PostAsJsonAsync("/emails", new
        {
            from = settings.From,
            to = new[] { email },
            subject = "Your Campus Update administrator account",
            html = $"<p>Hello {System.Net.WebUtility.HtmlEncode(firstName)},</p><p>Your {role} account is ready. Use the link below to choose your password, then sign in with <strong>{System.Net.WebUtility.HtmlEncode(email)}</strong>.</p><p><a href=\"{setupLink}\">Set your password and sign in</a></p><p>This link expires in 24 hours and can only be used once.</p>"
        }, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Email delivery failed.");
    }
}
