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

        auth.MapGet("/profile", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
        {
            var profile = await repo.GetSignedInPilotAsync(AdminAuthService.ExtractBearerToken(ctx), ct);
            return profile == null
                ? Results.Json(new { message = "Hãy đăng nhập Google." }, statusCode: 401)
                : Results.Ok(profile);
        });

        auth.MapPut("/profile/callsign", async (HttpContext ctx, CallsignUpdate req, GameRepository repo, CancellationToken ct) =>
        {
            var result = await repo.UpdatePilotCallsignAsync(AdminAuthService.ExtractBearerToken(ctx), req.Callsign, ct);
            return Results.Json(new { message = result.Message, profile = result.Profile }, statusCode: result.Status);
        });

        auth.MapPost("/auth/join-ticket", async (
            HttpContext ctx, GameRepository repo, PlayerJoinTickets tickets, CancellationToken ct) =>
        {
            string? token = AdminAuthService.ExtractBearerToken(ctx);
            if (token == null || !await repo.IsValidPlayerTokenAsync(token, ct))
                return Results.Json(new { message = "Hãy kiểm tra đăng nhập, quyền thiết bị và tên phi công trước khi vào trận." }, statusCode: 401);
            return tickets.Issue(token) is { } ticket
                ? Results.Ok(new { ticket })
                : Results.Json(new { message = "Đang có nhiều kết nối. Hãy thử lại." }, statusCode: 503);
        }).RequireRateLimiting("player-google");

        auth.MapPost("/auth/logout", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
        {
            await repo.RevokeGoogleSessionAsync(AdminAuthService.ExtractBearerToken(ctx), ct);
            return Results.NoContent();
        });
    }
}
