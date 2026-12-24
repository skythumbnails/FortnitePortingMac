using FortnitePorting.Models.API.Base;
using FortnitePorting.Models.API.Responses;
using RestSharp;

namespace FortnitePorting.Models.API;

public class GitHubAPI(RestClient client) : APIBase(client)
{
    // The Mac builds are published here, not in the feed upstream's own (Windows) updater reads.
    public const string MAC_REPOSITORY = "skythumbnails/FortnitePortingMac";

    protected override string BaseURL => "https://api.github.com";

    /// <summary>The newest published Mac build; drafts and pre-releases do not count.</summary>
    public async Task<RepositoryVersion?> LatestMacVersion()
    {
        var release = await ExecuteAsync<GitHubReleaseResponse>($"repos/{MAC_REPOSITORY}/releases/latest");
        var image = release?.Assets.FirstOrDefault(asset => asset.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase));
        if (image is null || !FPVersion.TryParse(release!.TagName, null, out var version))
            return null;

        return new RepositoryVersion
        {
            Version = version,
            ExecutableURL = image.DownloadUrl,
            UploadTime = release.PublishedAt,
            Digest = image.Digest
        };
    }
}
