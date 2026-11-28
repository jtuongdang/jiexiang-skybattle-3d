using System;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Network;

namespace SkyBattle3D.Rockets;

internal static class RocketSources
{
    private const string SeedPath = "res://assets/rockets/catalog.json";
    private static readonly System.Net.Http.HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(2.5),
        MaxResponseContentBufferSize = RocketCatalog.MaxModelBytes
    };
    private static readonly Regex HashPattern = new(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private static RocketCatalog? _builtIn;

    // The dedicated server does not import visuals. Only this small descriptor is needed there.
    public static RocketCatalog BuiltIn => _builtIn ??=
        FileAccess.FileExists(SeedPath) ? RocketCatalog.Parse(FileAccess.GetFileAsString(SeedPath)) ?? RocketCatalog.Empty : RocketCatalog.Empty;

    public static async Task<RocketCatalog?> FetchCatalogAsync(int? version)
    {
        string path = RocketCatalog.CatalogPath;
        if (version.HasValue) path += $"/{version.Value}";
        byte[]? bytes = await FetchAsync(path, RocketCatalog.MaxCatalogBytes).ConfigureAwait(false);
        if (bytes == null) return null;
        try
        {
            RocketCatalog? catalog = RocketCatalog.Parse(System.Text.Encoding.UTF8.GetString(bytes));
            if (catalog == null || catalog.Version <= 0 || (version.HasValue && catalog.Version != version.Value) ||
                catalog.Rockets == null || catalog.Weapons == null || catalog.Rockets.Length > RocketCatalog.MaxModels ||
                catalog.Rockets.Length > 0 && Array.Exists(catalog.Rockets, model => model?.AssetHash == null || !HashPattern.IsMatch(model.AssetHash)))
                return null;
            return catalog;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<byte[]?> FetchAssetAsync(string hash)
    {
        if (!HashPattern.IsMatch(hash)) return null;
        byte[]? bytes = await FetchAsync($"{RocketCatalog.AssetsPath}/{hash}", RocketCatalog.MaxModelBytes).ConfigureAwait(false);
        return bytes != null && string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase)
            ? bytes : null;
    }

    private static async Task<byte[]?> FetchAsync(string path, int byteLimit)
    {
        if (BackendEconomyClient.IsBackendDisabledByCli()) return null;
        string url = BackendEconomyClient.ResolveApiBaseUrl();
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? origin) ||
            (origin.Scheme != Uri.UriSchemeHttps && !(origin.Scheme == Uri.UriSchemeHttp && origin.IsLoopback))) return null;
        try
        {
            using HttpResponseMessage response = await Http.GetAsync(url + path).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            byte[] data = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            return data.Length <= byteLimit ? data : null;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            return null;
        }
    }
}
