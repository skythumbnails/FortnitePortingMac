using Newtonsoft.Json;

namespace FortnitePorting.Models.API.Responses;

public class GitHubReleaseResponse
{
    [JsonProperty("tag_name")] public string TagName = string.Empty;
    [JsonProperty("published_at")] public DateTime PublishedAt;
    [JsonProperty("assets")] public List<GitHubReleaseAsset> Assets = [];
}

public class GitHubReleaseAsset
{
    [JsonProperty("name")] public string Name = string.Empty;
    [JsonProperty("browser_download_url")] public string DownloadUrl = string.Empty;
    [JsonProperty("digest")] public string? Digest;
}
