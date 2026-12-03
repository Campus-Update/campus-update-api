namespace CampusUpdate.Api.Auth;

public sealed class EmailOptions
{
    public const string SectionName = "Email";
    public string ApiKey { get; set; } = "";
    public string From { get; set; } = "";
    public string PasswordResetUrl { get; set; } = "";
}
