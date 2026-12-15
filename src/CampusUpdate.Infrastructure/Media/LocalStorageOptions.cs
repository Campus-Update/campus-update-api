namespace CampusUpdate.Infrastructure.Media;

public sealed class LocalStorageOptions
{
    public const string SectionName = "Storage";
    public string Provider { get; set; } = "B2";
    public string LocalPath { get; set; } = "local-media";
}
