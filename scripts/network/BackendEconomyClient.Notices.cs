using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Updates;
using System.Net.Http.Headers;
using System.Text;

namespace SkyBattle3D.Network;

public static partial class BackendEconomyClient
{
    [JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase,PropertyNameCaseInsensitive=true)]
    [JsonSerializable(typeof(GamePublicStatus))]
    [JsonSerializable(typeof(ClientRuntimeReport))]
    private partial class NoticeJson : JsonSerializerContext { }
    private static readonly System.Net.Http.HttpClient NoticeHttp = new(new HttpClientHandler {AllowAutoRedirect=false}) {
        Timeout=TimeSpan.FromSeconds(6),MaxResponseContentBufferSize=192*1024
    };

    internal static string InstalledReleaseVersion => ProjectSettings.GetSetting("skybattle/release/version","").AsString();

    internal static async Task ReportRuntimeVersionAsync(ClientRuntimeReport report,CancellationToken ct)
    {
        string api=ResolveApiBaseUrl();
        if(!Uri.TryCreate(api,UriKind.Absolute,out var uri) || (uri.Scheme!="https" && !(uri.Scheme=="http" && uri.IsLoopback)))return;
        using var request=new HttpRequestMessage(HttpMethod.Post,api+"/api/player/client-version");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",PlayerToken);request.Headers.Add("X-SkyBattle-Client","1");
        request.Content=new StringContent(JsonSerializer.Serialize(report,NoticeJson.Default.ClientRuntimeReport),Encoding.UTF8,"application/json");
        using var response=await AccountHttp.SendAsync(request,ct);response.EnsureSuccessStatusCode();
    }

    internal static async Task<GamePublicStatus> GetGameStatusAsync(CancellationToken ct)
    {
        string api=ResolveApiBaseUrl();
        if(!Uri.TryCreate(api,UriKind.Absolute,out var uri) ||
            (uri.Scheme!="https" && !(uri.Scheme=="http" && uri.IsLoopback)))
            throw new HttpRequestException("Game status requires HTTPS.");
        using var response=await NoticeHttp.GetAsync(api+"/api/game/status?clientVersion="+
            Uri.EscapeDataString(InstalledReleaseVersion),ct);
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct),NoticeJson.Default.GamePublicStatus)
            ?? throw new JsonException("Game status is missing.");
    }
}
