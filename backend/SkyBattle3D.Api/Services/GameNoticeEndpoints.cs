using SkyBattle3D.Api.Models;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Services;

public static class GameNoticeEndpoints
{
    public static void MapGameNoticeEndpoints(this WebApplication app,RouteGroupBuilder admin)
    {
        admin.MapGet("/client-versions",async(HttpContext ctx,SkyBattle3D.Api.Data.GameRepository repo,GameNoticeService notices,
            string? q,string? version,string? state,bool? online,int? page,CancellationToken ct)=>
        {
            ctx.Response.Headers.CacheControl="no-store";
            var rows=await repo.ListClientVersionsAsync(q,version,state,online==true,page??1,ct);
            var settings=await notices.GetSettingsAsync(ct);var now=DateTimeOffset.UtcNow;
            return Results.Ok(new {items=rows.Take(50).Select(client=>new {client,
                updateRequired=GameNoticeService.Evaluate(settings,now,client.Version).UpdateRequired,
                updateAvailable=GameNoticeService.Evaluate(settings,now,client.Version).UpdateAvailable,
                seenRecently=client.Version!="unknown" && DateTimeOffset.Parse(client.LastSeenAtUtc)>now.AddMinutes(-2)}),
                hasMore=rows.Count>50,serverTimeUtc=now.ToString("O"),release=settings.Release});
        });
        app.MapGet("/api/game/status",async (HttpContext ctx,GameNoticeService notices,string? clientVersion,CancellationToken ct)=>
        {
            if(clientVersion?.Length>100) return Results.BadRequest();
            ctx.Response.Headers.CacheControl="no-store";
            return Results.Ok(await notices.GetStatusAsync(clientVersion,ct));
        }).RequireRateLimiting("game-notices");
        admin.MapGet("/notices",async(HttpContext ctx,GameNoticeService notices,CancellationToken ct)=>
        {
            ctx.Response.Headers.CacheControl="no-store";
            return Results.Ok(await notices.GetSettingsAsync(ct));
        });
        admin.MapPut("/notices",async(HttpContext ctx,GameNoticeSettings request,GameNoticeService notices,CancellationToken ct)=>
        {
            if(ctx.Request.Headers["X-SkyBattle-Notice"]!="1") return Results.Json(new {message="Thiếu xác nhận yêu cầu."},statusCode:403);
            string origin=ctx.Request.Headers.Origin.ToString();
            if(origin.Length>0 && (!Uri.TryCreate(origin,UriKind.Absolute,out var uri) || uri.Scheme!=ctx.Request.Scheme ||
                !string.Equals(uri.Authority,ctx.Request.Host.Value,StringComparison.OrdinalIgnoreCase)))
                return Results.Json(new {message="Nguồn yêu cầu không hợp lệ."},statusCode:403);
            try { return Results.Ok(await notices.SaveAsync(request,((AdminUserDto)ctx.Items["AdminUser"]!).Username,
                ctx.Connection.RemoteIpAddress?.ToString()??"",ct)); }
            catch(NoticeFailure error) { return Results.Json(new {message=error.Message},statusCode:error.Status); }
        }).RequireRateLimiting("notice-admin");
    }
}
