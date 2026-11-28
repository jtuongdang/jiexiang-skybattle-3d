using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SkyBattle3D.UI;

internal static class ReleaseUpdateChecker
{
    private const string Repository = "jtuongdang/jiexiang-skybattle-3d";
    private const string Releases = $"https://github.com/{Repository}/releases";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(5),
        MaxResponseContentBufferSize = 2 * 1024 * 1024
    };
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };
    private static readonly Regex TagPattern = new(
        @"\Av?(?<core>(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:-(?<prerelease>[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*))?\z",
        RegexOptions.CultureInvariant);

    internal sealed record Update(string Version, string DownloadUrl, string NotesUrl);
    private sealed record Asset(string? Name, string? State);
    private sealed record Release(string? TagName, bool Draft, bool Prerelease, Asset?[]? Assets);

    internal static async Task<Update?> CheckAsync(string installedVersion, string platform)
    {
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=30");
            request.Headers.UserAgent.ParseAdd("SkyBattle3D-UpdateCheck");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using HttpResponseMessage response = await Http.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return FindUpdate(json, installedVersion, platform);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException)
        {
            return null;
        }
    }

    internal static Update? FindUpdate(string json, string installedVersion, string platform)
    {
        if (platform is not ("macOS" or "windows-x64") || ParseTag(installedVersion) is not { } installed) return null;
        Release?[] releases = JsonSerializer.Deserialize<Release?[]>(json, JsonOptions) ?? [];
        ReleaseTag newest = installed;
        Update? update = null;
        foreach (Release? release in releases)
        {
            if (release is not { Draft: false, TagName: { } tag, Assets: { } assets } ||
                ParseTag(tag) is not { } candidate || candidate.CompareTo(newest) <= 0) continue;
            if (installed.Prerelease.Length == 0 && (release.Prerelease || candidate.Prerelease.Length > 0)) continue;

            string version = tag.StartsWith('v') ? tag[1..] : tag;
            string assetName = $"SkyBattle3D-{version}-{platform}.zip";
            if (!assets.Any(asset => asset is { State: "uploaded" } && asset.Name == assetName)) continue;
            newest = candidate;
            update = new Update(version, $"{Releases}/download/{tag}/{assetName}", $"{Releases}/tag/{tag}");
        }
        return update;
    }

    private static ReleaseTag? ParseTag(string version)
    {
        Match match = TagPattern.Match(version);
        if (!match.Success || !Version.TryParse(match.Groups["core"].Value, out Version? core)) return null;
        Group suffix = match.Groups["prerelease"];
        string[] identifiers = suffix.Success ? suffix.Value.Split('.') : [];
        if (identifiers.Any(id => id.Length > 1 && id[0] == '0' && id.All(char.IsAsciiDigit))) return null;
        return new ReleaseTag(core, identifiers);
    }

    private sealed record ReleaseTag(Version Core, string[] Prerelease) : IComparable<ReleaseTag>
    {
        public int CompareTo(ReleaseTag? other)
        {
            if (other == null) return 1;
            int order = Core.CompareTo(other.Core);
            if (order != 0) return order;
            if (Prerelease.Length == 0 || other.Prerelease.Length == 0)
                return (Prerelease.Length == 0).CompareTo(other.Prerelease.Length == 0);

            for (int index = 0; index < Math.Min(Prerelease.Length, other.Prerelease.Length); index++)
            {
                string left = Prerelease[index];
                string right = other.Prerelease[index];
                bool leftNumeric = left.All(char.IsAsciiDigit);
                bool rightNumeric = right.All(char.IsAsciiDigit);
                if (leftNumeric != rightNumeric) return leftNumeric ? -1 : 1;
                if (leftNumeric && left.Length != right.Length) return left.Length.CompareTo(right.Length);
                order = string.CompareOrdinal(left, right);
                if (order != 0) return order;
            }
            return Prerelease.Length.CompareTo(other.Prerelease.Length);
        }
    }
}
