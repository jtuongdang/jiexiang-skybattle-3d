using System.Net;
using System.Text.Json;
using SkyBattle3D.Api.Data;

namespace SkyBattle3D.Api.Services;

internal static class PlayerAuthEndpoints
{
    public static void MapPlayerAuth(this WebApplication app)
    {
        var auth = app.MapGroup("/api/player")
            .AddEndpointFilter(async (invocation, next) =>
            {
                var ctx = invocation.HttpContext;
                ctx.Response.Headers.CacheControl = "no-store";
                if (!ctx.Request.IsHttps &&
                    !(app.Environment.IsDevelopment() && ctx.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip)))
                    return Results.Json(new { message = "Đăng nhập cần kết nối HTTPS." }, statusCode: 403);
                return await next(invocation);
            });

        auth.MapPost("/auth/google/start", (PlayerAuthSettings settings, GooglePlayerAuth google, GoogleStartRequest req) =>
        {
            if (!settings.GoogleConfigured)
                return Results.Json(new { message = "Máy chủ chưa cấu hình Đăng nhập Google." }, statusCode: 503);
            return google.BuildAuthorizationUrl(req) is { } url
                ? Results.Ok(new { authorizationUrl = url })
                : Results.BadRequest(new { message = "Yêu cầu đăng nhập không hợp lệ." });
        }).RequireRateLimiting("player-google");

        auth.MapPost("/auth/google/exchange", async (
            PlayerAuthSettings settings, GooglePlayerAuth google, GameRepository repo, GoogleExchangeRequest req, CancellationToken ct) =>
        {
            if (!settings.GoogleConfigured)
                return Results.Json(new { message = "Máy chủ chưa cấu hình Đăng nhập Google." }, statusCode: 503);
            if (req.Device is not { IsValid: true } device)
                return Results.BadRequest(new { message = "Không nhận được mã thiết bị. Hãy cập nhật game và thử lại." });
            GoogleIdentity? identity;
            try
            {
                identity = await google.ExchangeAsync(req, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Json(new { message = "Chưa kết nối được với Google. Hãy thử lại." }, statusCode: 502);
            }
            if (identity == null)
                return Results.BadRequest(new { message = "Google không xác nhận được lần đăng nhập này. Hãy mở lại trình duyệt từ game." });
            if (!identity.EmailVerified || string.IsNullOrWhiteSpace(identity.Email))
                return Results.BadRequest(new { message = "Hãy dùng tài khoản Google có email đã xác minh." });
            return Results.Ok(await repo.SignInGooglePlayerAsync(identity, device, ct));
        }).RequireRateLimiting("player-google");

        auth.MapPost("/auth/email/request",async(EmailCodeStartRequest request,EmailOtpService otp,CancellationToken ct)=>
        {
            var result=await otp.RequestAsync(request,ct);
            return Results.Json(new { message=result.Message,challenge=result.Challenge },statusCode:result.Status);
        }).RequireRateLimiting("player-email");
        auth.MapPost("/auth/email/verify",async(EmailCodeVerifyRequest request,EmailOtpService otp,GameRepository repo,CancellationToken ct)=>
        {
            var result=otp.Verify(request);
            if(result.VerifiedEmail==null) return Results.Json(new {message=result.Message},statusCode:result.Status);
            try { return Results.Ok(await repo.SignInEmailPlayerAsync(result.VerifiedEmail,request.Device!,ct)); }
            catch(InvalidOperationException) { return Results.Json(new {message="Tài khoản cần được kiểm tra. Hãy liên hệ quản trị viên."},statusCode:409); }
        }).RequireRateLimiting("player-google");

        auth.MapGet("/profile", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
        {
            var profile = await repo.GetSignedInPilotAsync(AdminAuthService.ExtractBearerToken(ctx), ct);
            return profile == null
                ? Results.Json(new { message = "Hãy đăng nhập Google." }, statusCode: 401)
                : Results.Ok(profile);
        });

        auth.MapPost("/client-version",async(HttpContext ctx,ClientVersionReport report,GameRepository repo,CancellationToken ct)=>
        {
            if(ctx.Request.Headers["X-SkyBattle-Client"]!="1") return Results.StatusCode(403);
            string origin=ctx.Request.Headers.Origin.ToString();
            if(origin.Length>0 && (!Uri.TryCreate(origin,UriKind.Absolute,out var uri) || uri.Scheme!=ctx.Request.Scheme ||
                !string.Equals(uri.Authority,ctx.Request.Host.Value,StringComparison.OrdinalIgnoreCase))) return Results.StatusCode(403);
            try {return await repo.ReportClientVersionAsync(AdminAuthService.ExtractBearerToken(ctx),report,ct)
                ? Results.Ok(new {ok=true}) : Results.Json(new {message="Phiên đăng nhập đã hết hạn."},statusCode:401);}
            catch(NoticeFailure error){return Results.Json(new {message=error.Message},statusCode:error.Status);}
        }).RequireRateLimiting("client-version");

        auth.MapPut("/profile/callsign", async (HttpContext ctx, CallsignUpdate req, GameRepository repo, CancellationToken ct) =>
        {
            var result = await repo.UpdatePilotCallsignAsync(AdminAuthService.ExtractBearerToken(ctx), req.Callsign, ct);
            return Results.Json(new { message = result.Message, profile = result.Profile }, statusCode: result.Status);
        });

        auth.MapPost("/auth/join-ticket", async (
            HttpContext ctx, GameRepository repo, PlayerJoinTickets tickets, PublicRoomDirectory rooms,GameNoticeService notices,
            string? mode, bool? captain, string? matchId, CancellationToken ct) =>
        {
            string? token = AdminAuthService.ExtractBearerToken(ctx);
            if (token == null || await repo.GetPlayerByTokenAsync(token, ct) is not { } player)
                return Results.Json(new { message = "Hãy kiểm tra đăng nhập, quyền thiết bị và tên phi công trước khi vào trận." }, statusCode: 401);
            string version=ctx.Request.Headers["X-SkyBattle-Version"].ToString();
            if(version.Length>100) return Results.BadRequest(new {message="Phiên bản không hợp lệ."});
            var status=await notices.GetStatusAsync(version,ct);
            if(!status.OnlineAvailable)
                return Results.Json(new {message=status.BlockReason,code=status.MaintenanceActive?"maintenance":"update_required",
                    downloadUrl=status.Release.DownloadUrl},statusCode:status.MaintenanceActive?503:426);
            if (mode != null && (!PublicRoomDirectory.Supports(mode) || matchId?.Length > 64 || captain == true && mode != "CarrierBattle"))
                return Results.BadRequest(new { message = "Chế độ, trận hoặc vai trò không hợp lệ." });
            var (managed, endpoint) = mode == null ? (false, null) : rooms.Assign(player.PlayerId, mode, captain == true, matchId);
            if (managed && endpoint == null)
                return Results.Json(new { message = string.IsNullOrEmpty(matchId)
                    ? "Chưa có phòng còn chỗ. Hãy thử lại."
                    : "Phiên vào lại đã hết hạn hoặc trận đã kết thúc." }, statusCode: string.IsNullOrEmpty(matchId) ? 503 : 409);
            var destination = endpoint == null ? null : new PlayerJoinTickets.Destination(
                endpoint.RoomId, player.PlayerId, captain == true, !string.IsNullOrEmpty(matchId));
            return tickets.Issue(token, destination,version) is { } ticket
                ? Results.Ok(new { ticket, endpoint })
                : Results.Json(new { message = "Đang có nhiều kết nối. Hãy thử lại." }, statusCode: 503);
        }).RequireRateLimiting("player-join");

        auth.MapPost("/auth/logout", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
        {
            await repo.RevokeGoogleSessionAsync(AdminAuthService.ExtractBearerToken(ctx), ct);
            return Results.NoContent();
        });
        auth.MapDelete("/profile", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
            await repo.DeletePlayerAccountAsync(AdminAuthService.ExtractBearerToken(ctx), ct)
                ? Results.NoContent()
                : Results.Unauthorized()).RequireRateLimiting("player-google");
    }
}
