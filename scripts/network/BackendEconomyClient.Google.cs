using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using RandomNumberGenerator = System.Security.Cryptography.RandomNumberGenerator;

namespace SkyBattle3D.Network;

internal sealed record GooglePilotProfile(string Email, bool EmailVerified, string GoogleName,
    string LastSignInAtUtc, string? LastCallsignAtUtc, string? NextCallsignChangeAtUtc, string AuthProvider="Google");
internal sealed record ProfilePlayer(string PlayerId, string Callsign, int CoinBalance, string SelectedAircraftCode, int DiamondBalance = 0);
internal sealed record PilotDeviceStatus(string DeviceCode, string Platform, string Status, string? AccessId);
internal sealed record SignedInPilot(ProfilePlayer Player, GooglePilotProfile Google, string SessionExpiresAtUtc,
    bool NeedsCallsign, PilotDeviceStatus? Device = null)
{
    public bool DeviceApproved => Device?.Status == "Approved";
}
internal sealed record ProfileReply(SignedInPilot? Profile, string Message, bool Unauthorized = false);

public static partial class BackendEconomyClient
{
    private static readonly System.Net.Http.HttpClient AccountHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    private sealed record GoogleStartReply(string AuthorizationUrl);
    private sealed record GoogleExchangeReply(string PlayerToken, SignedInPilot Profile);
    private sealed record CallsignReply(string Message, SignedInPilot? Profile);
    private sealed record ErrorReply(string Message);
    internal sealed record AssignedRoom(string RoomId, string Host, int Port);
    private sealed record JoinTicketReply(string Ticket, AssignedRoom? Endpoint = null);
    private sealed record GoogleStartPayload(int Port,string State,string CodeChallenge);
    private sealed record GoogleExchangePayload(int Port,string Code,string CodeVerifier,PilotDeviceIdentity Device);
    private sealed record CallsignPayload(string Callsign);
    private sealed record SessionPayload(string Callsign);

    [JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase,PropertyNameCaseInsensitive=true)]
    [JsonSerializable(typeof(GoogleStartReply))]
    [JsonSerializable(typeof(GoogleExchangeReply))]
    [JsonSerializable(typeof(CallsignReply))]
    [JsonSerializable(typeof(ErrorReply))]
    [JsonSerializable(typeof(JoinTicketReply))]
    [JsonSerializable(typeof(SignedInPilot))]
    [JsonSerializable(typeof(GoogleStartPayload))]
    [JsonSerializable(typeof(GoogleExchangePayload))]
    [JsonSerializable(typeof(CallsignPayload))]
    [JsonSerializable(typeof(SessionPayload))]
    [JsonSerializable(typeof(SessionWireDto))]
    [JsonSerializable(typeof(HangarStateWireDto))]
    [JsonSerializable(typeof(EmailLoginReply))]
    [JsonSerializable(typeof(EmailStartPayload))]
    [JsonSerializable(typeof(EmailVerifyPayload))]
    [JsonSerializable(typeof(PublicMonetizationSnapshot))]
    [JsonSerializable(typeof(UnlockDiamondsWireDto))]
    [JsonSerializable(typeof(UnlockDiamondsPayload))]
    [JsonSerializable(typeof(LeaderboardReplyWireDto))]
    [JsonSerializable(typeof(LevelProgressionSnapshot))]
    [JsonSerializable(typeof(CreatePrivateRoomWireReq))]
    [JsonSerializable(typeof(PrivateRoomCreateResult))]
    private partial class AccountJson : JsonSerializerContext { }


    internal static bool RequiresGoogleSignIn =>
        !OS.HasFeature("offline_preview") &&
        !(OS.HasFeature("editor") && (DisplayServer.GetName() == "headless" ||
            OS.GetCmdlineUserArgs().Contains("--dev-player-session")));

    internal static async Task<(string? Ticket, string Message)> GetJoinTicketAsync(CancellationToken ct)
    {
        var result = await GetRoomJoinTicketAsync(null, false, "", ct);
        return (result.Ticket, result.Message);
    }

    internal static async Task<(string? Ticket, AssignedRoom? Endpoint, string Message)> GetRoomJoinTicketAsync(
        string? mode, bool captain, string matchId, CancellationToken ct)
    {
        EnsureAccountLoaded();
        if (string.IsNullOrWhiteSpace(PlayerToken)) return (null, null, SkyBattle3D.Mobile.MobilePlatform.OnlineEnabled
            ? "Hãy đăng nhập bằng email trước khi vào trận." : "Hãy đăng nhập Google trước khi vào trận.");
        try
        {
            string path = "/api/player/auth/join-ticket";
            if (mode != null)
            {
                path += $"?mode={Uri.EscapeDataString(mode)}&captain={(captain ? "true" : "false")}";
                if (matchId.Length != 0) path += $"&matchId={Uri.EscapeDataString(matchId)}";
            }
            using var response = await SendAccountRequestAsync(HttpMethod.Post, path, null, PlayerToken, ct);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadAccountErrorAsync(response, ct);
                return (null, null, error.Message);
            }
            var reply = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct), AccountJson.Default.JoinTicketReply);
            return reply?.Ticket?.StartsWith("join_", StringComparison.Ordinal) == true
                ? (reply.Ticket, reply.Endpoint, "") : (null, null, "Chưa nhận được quyền vào trận. Hãy thử lại.");
        }
        catch (Exception ex) when (IsAccountRequestError(ex, ct))
        {
            return (null, null, "Dịch vụ tài khoản chưa phản hồi. Hãy thử lại.");
        }
    }

    internal static async Task<ProfileReply> ReadSignedInProfileAsync(CancellationToken ct)
    {
        EnsureAccountLoaded();
        if (string.IsNullOrEmpty(PlayerToken)) return new(null, "", Unauthorized: true);
        try
        {
            using HttpResponseMessage response = await SendAccountRequestAsync(
                HttpMethod.Get, "/api/player/profile", null, PlayerToken, ct);
            if (!response.IsSuccessStatusCode) return await ReadAccountErrorAsync(response, ct);
            var profile = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct), AccountJson.Default.SignedInPilot);
            return new(profile, profile == null ? "Không đọc được hồ sơ phi công." : "");
        }
        catch (Exception ex) when (IsAccountRequestError(ex, ct))
        {
            return new(null, "Chưa kết nối được dịch vụ tài khoản. Hãy thử lại.");
        }
    }

    internal static async Task<ProfileReply> SignInWithGoogleAsync(CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(3));
        CancellationToken wait = lifetime.Token;
        using TcpListener listener = new(IPAddress.Loopback, 0);
        try
        {
            PilotDeviceIdentity device;
            try { device = PilotDeviceIdentity.GetCurrent(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(null, "Không lưu được mã thiết bị. Kiểm tra quyền ghi dữ liệu của game rồi thử lại.");
            }
            listener.Start(backlog: 4);
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            string state = Base64Url(RandomNumberGenerator.GetBytes(32));
            string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            using var start = await SendAccountRequestAsync(HttpMethod.Post, "/api/player/auth/google/start",
                new GoogleStartPayload(port,state,challenge), null, wait);
            if (!start.IsSuccessStatusCode) return await ReadAccountErrorAsync(start, wait);
            var browser = JsonSerializer.Deserialize(await start.Content.ReadAsStringAsync(wait), AccountJson.Default.GoogleStartReply);
            if (!Uri.TryCreate(browser?.AuthorizationUrl, UriKind.Absolute, out var url) ||
                url.Scheme != Uri.UriSchemeHttps || url.Host != "accounts.google.com" ||
                !url.IsDefaultPort || url.UserInfo.Length != 0 || url.AbsolutePath != "/o/oauth2/v2/auth")
                return new(null, "Địa chỉ đăng nhập Google không hợp lệ.");
            if (OS.ShellOpen(url.AbsoluteUri) != Error.Ok)
                return new(null, "Không mở được trình duyệt để đăng nhập.");

            string? code = await ReceiveGoogleCallbackAsync(listener, port, state, wait);
            listener.Stop();
            if (code == null) return new(null, "Bạn đã hủy đăng nhập Google.");
            using var exchange = await SendAccountRequestAsync(HttpMethod.Post, "/api/player/auth/google/exchange",
                new GoogleExchangePayload(port,code,verifier,device), null, wait);
            if (!exchange.IsSuccessStatusCode) return await ReadAccountErrorAsync(exchange, wait);
            var result = JsonSerializer.Deserialize(await exchange.Content.ReadAsStringAsync(wait), AccountJson.Default.GoogleExchangeReply);
            if (result?.Profile?.Player == null || string.IsNullOrWhiteSpace(result.PlayerToken))
                return new(null, "Máy chủ chưa cấp được phiên đăng nhập.");
            ProfileLoginSucceeded(result);
            return new(result.Profile, "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(null, "Đăng nhập đã hết thời gian chờ. Hãy thử lại.");
        }
        catch (Exception ex) when (IsAccountRequestError(ex, ct) || ex is SocketException or IOException)
        {
            return new(null, "Không hoàn tất được đăng nhập Google. Hãy thử lại.");
        }
    }

    internal static async Task<ProfileReply> SavePilotCallsignAsync(string callsign, CancellationToken ct)
    {
        try
        {
            using var response = await SendAccountRequestAsync(HttpMethod.Put, "/api/player/profile/callsign",
                new CallsignPayload(callsign), PlayerToken, ct);
            var reply = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct), AccountJson.Default.CallsignReply);
            return new(reply?.Profile, reply?.Message ?? "Không lưu được tên phi công.",
                response.StatusCode == HttpStatusCode.Unauthorized);
        }
        catch (Exception ex) when (IsAccountRequestError(ex, ct))
        {
            return new(null, "Không lưu được tên phi công. Hãy thử lại.");
        }
    }

    internal static async Task<bool> SignOutGoogleAsync(CancellationToken ct)
    {
        try
        {
            using var response = await SendAccountRequestAsync(HttpMethod.Post, "/api/player/auth/logout", null, PlayerToken, ct);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Unauthorized) return false;
            ForgetGoogleSession();
            return true;
        }
        catch (Exception ex) when (IsAccountRequestError(ex, ct)) { return false; }
    }

    internal static void ForgetGoogleSession()
    {
        EnsureAccountLoaded();
        PlayerId = "";
        _storedPlayerToken = "";
        try { File.Delete(_accountFilePath); }
        catch (IOException) { GD.PushWarning("Không xóa được phiên đăng nhập cũ trên máy."); }
        catch (UnauthorizedAccessException) { GD.PushWarning("Không xóa được phiên đăng nhập cũ trên máy."); }
    }

    private static void ProfileLoginSucceeded(GoogleExchangeReply result)
    {
        EnsureAccountLoaded();
        SaveAccountCredentials(result.Profile.Player.PlayerId, result.PlayerToken);
    }

    private static async Task<HttpResponseMessage> SendAccountRequestAsync(
        HttpMethod method, string path, object? data, string? token, CancellationToken ct)
    {
        string api = ResolveApiBaseUrl();
        if (!Uri.TryCreate(api, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new HttpRequestException("Account API requires HTTPS or local loopback.");
        using var request = new HttpRequestMessage(method, api + path);
        request.Headers.TryAddWithoutValidation("X-SkyBattle-Version",ProjectSettings.GetSetting("skybattle/release/version","").AsString());
        if (!string.IsNullOrWhiteSpace(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (data != null) request.Content = new StringContent(data switch
        {
            GoogleStartPayload start=>JsonSerializer.Serialize(start,AccountJson.Default.GoogleStartPayload),
            GoogleExchangePayload exchange=>JsonSerializer.Serialize(exchange,AccountJson.Default.GoogleExchangePayload),
            EmailStartPayload email=>JsonSerializer.Serialize(email,AccountJson.Default.EmailStartPayload),
            EmailVerifyPayload verify=>JsonSerializer.Serialize(verify,AccountJson.Default.EmailVerifyPayload),
            CallsignPayload callsign=>JsonSerializer.Serialize(callsign,AccountJson.Default.CallsignPayload),
            _=>throw new InvalidOperationException("Unknown account request payload.")
        }, Encoding.UTF8, "application/json");
        return await AccountHttp.SendAsync(request, ct);
    }

    private static async Task<ProfileReply> ReadAccountErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string message = "Dịch vụ tài khoản chưa phản hồi. Hãy thử lại.";
        try
        {
            var error = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct), AccountJson.Default.ErrorReply);
            if (!string.IsNullOrWhiteSpace(error?.Message)) message = error.Message;
        }
        catch (JsonException) { }
        return new(null, message, response.StatusCode == HttpStatusCode.Unauthorized);
    }

    private static bool IsAccountRequestError(Exception ex, CancellationToken ct)
        => !ct.IsCancellationRequested && ex is HttpRequestException or JsonException or OperationCanceledException;

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<string?> ReceiveGoogleCallbackAsync(
        TcpListener listener, int port, string state, CancellationToken ct)
    {
        while (true)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using NetworkStream stream = client.GetStream();
                string? target = await ReadCallbackTargetAsync(stream, timeout.Token);
                var callback = ParseCallback(target, port, state);
                string title = callback.Valid
                    ? "Đã nhận phản hồi. Hãy quay lại SkyBattle 3D."
                    : "Yêu cầu không hợp lệ. Hãy bắt đầu đăng nhập từ SkyBattle 3D.";
                byte[] body = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>SkyBattle 3D</title><h1>{title}</h1>");
                string status = callback.Valid ? "200 OK" : "400 Bad Request";
                byte[] headers = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'\r\nConnection: close\r\nContent-Length: {body.Length}\r\n\r\n");
                try
                {
                    await stream.WriteAsync(headers, timeout.Token);
                    await stream.WriteAsync(body, timeout.Token);
                }
                catch (IOException) when (callback.Valid) { }
                catch (OperationCanceledException) when (callback.Valid && !ct.IsCancellationRequested) { }
                if (callback.Valid) return callback.Code;
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
    }

    private static async Task<string?> ReadCallbackTargetAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        int used = 0;
        while (used < buffer.Length)
        {
            int added = await stream.ReadAsync(buffer.AsMemory(used), ct);
            if (added == 0) return null;
            used += added;
            string request = Encoding.ASCII.GetString(buffer, 0, used);
            if (!request.Contains("\r\n\r\n", StringComparison.Ordinal)) continue;
            string[] line = request[..request.IndexOf("\r\n", StringComparison.Ordinal)].Split(' ');
            return line.Length == 3 && line[0] == "GET" ? line[1] : null;
        }
        return null;
    }

    private static (bool Valid, string? Code) ParseCallback(string? target, int port, string expected)
    {
        if (target == null || !target.StartsWith("/?", StringComparison.Ordinal) ||
            !Uri.TryCreate($"http://127.0.0.1:{port}" + target, UriKind.Absolute, out var uri))
            return (false, null);
        string? state = null;
        string? code = null;
        bool declined = false;
        foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2) continue;
            switch (parts[0])
            {
                case "state" when state == null: state = WebUtility.UrlDecode(parts[1]); break;
                case "code" when code == null: code = WebUtility.UrlDecode(parts[1]); break;
                case "error": declined = true; break;
                case "state" or "code": return (false, null);
            }
        }
        if (state == null || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(expected))) return (false, null);
        return declined ? (true, null) : (code?.Length is > 0 and <= 4096, code);
    }
}
