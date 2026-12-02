using System;

namespace SkyBattle3D.Network;

public sealed record GameNotice(string Id, int Revision, string Kind, string Title, string Body,
    bool Enabled, bool Popup, bool BlockNewJoins, int Priority, string? StartsAtUtc, string? EndsAtUtc);
public sealed record GameReleasePolicy(bool Enabled, string LatestVersion, string MinimumOnlineVersion,
    string DownloadUrl, string Notes, bool AutoUpdateEnabled=false, string ManifestUrl="");
public sealed record GameNoticeSettings(int Revision, GameNotice[] Notices, GameReleasePolicy Release,
    string UpdatedBy, string UpdatedAtUtc);
public sealed record GamePublicStatus(string ServerTimeUtc, int PollAfterSeconds, GameNotice[] Notices,
    GameReleasePolicy Release, bool UpdateAvailable, bool UpdateRequired, bool MaintenanceActive,
    bool OnlineAvailable, string? BlockReason);

public static class GameNoticeLinks
{
    public const string ReleasesUrl = "https://github.com/jtuongdang/jiexiang-skybattle-3d/releases";
    public static bool IsTrustedReleaseUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        (uri.AbsolutePath == "/jtuongdang/jiexiang-skybattle-3d/releases" ||
         uri.AbsolutePath.StartsWith("/jtuongdang/jiexiang-skybattle-3d/releases/", StringComparison.Ordinal));
}
