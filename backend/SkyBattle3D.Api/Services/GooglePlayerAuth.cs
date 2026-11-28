using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace SkyBattle3D.Api.Services;

public sealed class PlayerAuthSettings(IConfiguration config, IHostEnvironment environment)
{
    public bool AllowLegacySessions { get; } = environment.IsDevelopment() && config.GetValue<bool>("PlayerAuth:AllowLegacySessions");
    public string ClientId { get; } = config["PlayerAuth:GoogleClientId"]?.Trim() ?? string.Empty;
    public string ClientSecret { get; } = config["PlayerAuth:GoogleClientSecret"]?.Trim() ?? string.Empty;
    public bool GoogleConfigured => ClientId.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal) && ClientSecret.Length > 0;
}

public sealed record GoogleIdentity(string Subject, string Email, bool EmailVerified, string Name);
public sealed record GoogleStartRequest(int Port, string State, string CodeChallenge);
public sealed record GoogleExchangeRequest(int Port, string Code, string CodeVerifier, Data.PlayerDeviceRegistration? Device = null);

public sealed class GooglePlayerAuth(HttpClient http, PlayerAuthSettings settings)
{
    private const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string UserInfoUrl = "https://openidconnect.googleapis.com/v1/userinfo";

    public string? BuildAuthorizationUrl(GoogleStartRequest request)
    {
        if (!ValidPort(request.Port) || !IsUnreserved(request.State, 32, 128) ||
            !IsUnreserved(request.CodeChallenge, 43, 43)) return null;
        return QueryHelpers.AddQueryString(AuthorizeUrl, new Dictionary<string, string?>
        {
            ["client_id"] = settings.ClientId,
            ["redirect_uri"] = RedirectUri(request.Port),
            ["response_type"] = "code",
            ["scope"] = "openid email profile",
            ["state"] = request.State,
            ["code_challenge"] = request.CodeChallenge,
            ["code_challenge_method"] = "S256",
            ["access_type"] = "online",
            ["prompt"] = "select_account"
        });
    }

    public async Task<GoogleIdentity?> ExchangeAsync(GoogleExchangeRequest request, CancellationToken ct)
    {
        if (!ValidPort(request.Port) || string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 4096 ||
            !IsUnreserved(request.CodeVerifier, 43, 128)) return null;

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret,
            ["code"] = request.Code,
            ["code_verifier"] = request.CodeVerifier,
            ["redirect_uri"] = RedirectUri(request.Port),
            ["grant_type"] = "authorization_code"
        });
        using var tokenResponse = await http.PostAsync(TokenUrl, form, ct);
        if (!tokenResponse.IsSuccessStatusCode) return null;
        using var tokenJson = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(ct));
        string token = ReadText(tokenJson.RootElement, "access_token");
        if (token.Length == 0) return null;

        using var userInfoRequest = new HttpRequestMessage(HttpMethod.Get, UserInfoUrl);
        userInfoRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var userInfoResponse = await http.SendAsync(userInfoRequest, ct);
        if (!userInfoResponse.IsSuccessStatusCode) return null;
        using var info = JsonDocument.Parse(await userInfoResponse.Content.ReadAsStringAsync(ct));
        JsonElement user = info.RootElement;
        string subject = ReadText(user, "sub");
        if (subject.Length is < 1 or > 255) return null;
        string email = ReadText(user, "email");
        string name = ReadText(user, "name");
        bool emailVerified = email.Length > 0 && user.TryGetProperty("email_verified", out JsonElement verified) &&
            verified.ValueKind == JsonValueKind.True;
        return new GoogleIdentity(subject, email[..Math.Min(email.Length, 320)], emailVerified,
            name[..Math.Min(name.Length, 256)]);
    }

    private static string RedirectUri(int port) => $"http://127.0.0.1:{port}/";
    private static bool ValidPort(int port) => port is >= 1024 and <= 65535;
    private static bool IsUnreserved(string? value, int min, int max)
        => value != null && value.Length >= min && value.Length <= max &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~');
    private static string ReadText(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
}
