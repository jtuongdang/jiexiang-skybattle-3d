using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using SkyBattle3D.Api.Data;
using SkyBattle3D.Api.Models;
using SkyBattle3D.Api.Services;
using SkyBattle3D.Rockets;
using SkyBattle3D.Network;

const string checkDatabaseOption = "--check-db";
const string migrateOnlyOption = "--migrate-only";
bool checkDatabase = args.Contains(checkDatabaseOption, StringComparer.Ordinal);
bool migrateOnly = args.Contains(migrateOnlyOption, StringComparer.Ordinal);

string[] cleanArgs = args
    .Where(arg => arg != checkDatabaseOption && arg != migrateOnlyOption)
    .ToArray();

var builder = WebApplication.CreateBuilder(cleanArgs);

if (builder.Environment.IsDevelopment())
{
    var localFile = builder.Environment.ContentRootFileProvider.GetFileInfo("game-db.local.txt");
    if (localFile.Exists)
    {
        using var reader = new StreamReader(localFile.CreateReadStream());
        string localConnectionString = (await reader.ReadToEndAsync()).Trim();
        if (localConnectionString.Length > 0)
        {
            builder.Configuration["ConnectionStrings:GameDb"] = localConnectionString;
        }
    }
}

var dbOptions = DatabaseOptions.FromConfiguration(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddSingleton(dbOptions);
builder.Services.AddSingleton<DbConnectionFactory>();
builder.Services.AddSingleton<GameRepository>();
builder.Services.AddSingleton<RocketRepository>();
builder.Services.AddSingleton<AdminAuthService>();
builder.Services.AddSingleton<ServerOperationsService>();
builder.Services.AddSingleton<SurvivalSettingsService>();
builder.Services.AddSingleton<SurvivalMapService>();
builder.Services.AddSingleton<SurvivalBotSettingsService>();
builder.Services.AddSingleton<SurvivalEnergySettingsService>();
builder.Services.AddSingleton<PlayerAuthSettings>();
builder.Services.AddSingleton<PlayerJoinTickets>();
builder.Services.AddSingleton<PublicRoomDirectory>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<GameNoticeService>();
builder.Services.AddSingleton<ILoginEmailSender,SmtpLoginEmailSender>();
builder.Services.AddSingleton<EmailOtpService>();
builder.Services.AddSingleton<PaymentSecurity>();
builder.Services.AddSingleton<IPaymentEmailSender, PaymentEmailSender>();
builder.Services.AddHostedService<PaymentMailService>();
builder.Services.AddHttpClient<GooglePlayerAuth>(client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.Configure<ForwardedHeadersOptions>(options =>
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("client-version",context=>RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString()??"unknown",
        _=>new FixedWindowRateLimiterOptions {PermitLimit=600,Window=TimeSpan.FromMinutes(1),QueueLimit=0,AutoReplenishment=true}));
    options.AddPolicy("game-notices", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit=600,Window=TimeSpan.FromMinutes(1),QueueLimit=0,AutoReplenishment=true }));
    options.AddPolicy("notice-admin", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit=20,Window=TimeSpan.FromMinutes(1),QueueLimit=0,AutoReplenishment=true }));
    options.AddPolicy("player-email", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit=12,Window=TimeSpan.FromMinutes(10),QueueLimit=0,AutoReplenishment=true }));
    options.AddPolicy("player-google", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 24, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
        }));
    options.AddPolicy("player-join", context => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 60, Window = TimeSpan.FromSeconds(10), SegmentsPerWindow = 5, QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.AddPolicy("payments-read", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 240, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("payments-write", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("payment-admin", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 240, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("payment-sensitive", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 8, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("admin-login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5, Window = TimeSpan.FromMinutes(5), QueueLimit = 0, AutoReplenishment = true
        }));
});

var app = builder.Build();

if (checkDatabase)
{
    return await CheckDatabaseAsync(app.Configuration.GetConnectionString("GameDb"));
}

if (!migrateOnly && !app.Environment.IsDevelopment())
{
    // Fail startup before accepting requests if production credentials are missing.
    _ = app.Services.GetRequiredService<AdminAuthService>();
}

await DatabaseMigrator.InitializeAndSeedAsync(
    app.Services.GetRequiredService<DbConnectionFactory>(),
    app.Logger);

if (migrateOnly)
{
    Console.WriteLine("Database migrations and 10-aircraft seed data applied.");
    return 0;
}

// Serve static assets (including built React SPA under wwwroot/admin)
app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    bool isLoopback = context.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address);
    if ((path.StartsWithSegments("/admin") || path.StartsWithSegments("/api/admin")) &&
        !context.Request.IsHttps && !isLoopback)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});
app.UseRateLimiter();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet(RocketCatalog.CatalogPath, async (RocketRepository rockets, CancellationToken ct) =>
    await rockets.GetCatalogAsync(null, ct) is { } catalog ? Results.Ok(catalog) : Results.NotFound());
app.MapGet(RocketCatalog.CatalogPath + "/{version:int:min(1)}", async (int version, HttpContext ctx, RocketRepository rockets, CancellationToken ct) =>
{
    RocketCatalog? catalog = await rockets.GetCatalogAsync(version, ct);
    if (catalog == null) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "public, max-age=86400, immutable";
    return Results.Ok(catalog);
});
app.MapGet(RocketCatalog.AssetsPath + "/{hash}", async (string hash, HttpContext ctx, RocketRepository rockets, CancellationToken ct) =>
{
    byte[]? asset = await rockets.GetAssetAsync(hash, ct);
    if (asset == null) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.File(asset, "model/gltf-binary");
});

// Health check
app.MapGet("/health", async (GameRepository repo, CancellationToken ct) =>
{
    var summary = await repo.GetDatabaseSummaryCountsAsync(ct);
    return Results.Ok(new
    {
        status = "ok",
        databaseProvider = dbOptions.Provider.ToString(),
        activeConfigVersion = summary.ActiveConfigVersion
    });
});

// =========================================================================
// PUBLIC CONFIG, MATCH HISTORY & LEADERBOARD ENDPOINTS
// =========================================================================

app.MapGet("/api/config/published", async (GameRepository repo, CancellationToken ct) =>
{
    var active = await repo.GetActivePublishedConfigAsync(ct);
    return Results.Ok(new { active.Header, active.Items });
});

app.MapGet("/api/config/warships", async (GameRepository repo, CancellationToken ct) =>
    Results.Ok(await repo.GetPublishedWarshipsAsync(ct)));

app.MapGet("/api/config/versions/{version:int}", async (int version, GameRepository repo, CancellationToken ct) =>
{
    var ver = await repo.GetStatsVersionAsync(version, ct);
    return ver != null
        ? Results.Ok(new { ver.Header, ver.Items })
        : Results.NotFound(new { message = $"Không tìm thấy phiên bản thông số v{version}." });
});

app.MapGet("/api/matches", async (int? limit, GameRepository repo, CancellationToken ct) =>
{
    var matches = await repo.GetRecentMatchesAsync(limit ?? 25, ct);
    return Results.Ok(new { items = matches });
});

app.MapGet("/api/leaderboard", async (int? limit, GameRepository repo, CancellationToken ct) =>
{
    var entries = await repo.GetLeaderboardAsync(limit ?? 50, ct);
    return Results.Ok(new
    {
        rankingFormula = "RatingPoints = Wins * 25 + Draws * 10 + Kills * 3; Tie-breakers: Wins DESC, TotalKills DESC, KdRatio DESC, LastPlayedAtUtc ASC",
        items = entries
    });
});

app.MapGet("/api/progression/levels", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "public, max-age=30";
    var cfg = await repo.GetLevelProgressionConfigAsync(ct);
    return Results.Ok(cfg);
});

// =========================================================================
// PLAYER SESSION & HANGAR UNLOCK ENDPOINTS
// =========================================================================

app.MapPlayerAuth();

app.MapPost("/api/player/session", async (
    HttpContext ctx,
    PlayerSessionRequest? body,
    GameRepository repo,
    CancellationToken ct) =>
{
    string? existingToken = AdminAuthService.ExtractBearerToken(ctx);
    var session = await repo.CreateOrSyncPlayerSessionAsync(existingToken, body?.Callsign, ct);
    ctx.Response.Headers.CacheControl = "no-store";
    return session == null
        ? Results.Json(new { message = "Hãy đăng nhập Google và đặt tên phi công." }, statusCode: 401)
        : Results.Ok(session);
});

app.MapGet("/api/hangar/state", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    string? token = AdminAuthService.ExtractBearerToken(ctx);
    if (string.IsNullOrWhiteSpace(token))
    {
        return Results.Json(new { message = "Thiếu token phiên người chơi." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var state = await repo.GetHangarStateAsync(token, ct);
    return state != null
        ? Results.Ok(state)
        : Results.Json(new { message = "Phiên người chơi không tồn tại hoặc đã hết hạn." }, statusCode: StatusCodes.Status401Unauthorized);
});

app.MapPut("/api/hangar/select", async (
    HttpContext ctx,
    SelectAircraftRequest body,
    GameRepository repo,
    CancellationToken ct) =>
{
    string? token = AdminAuthService.ExtractBearerToken(ctx);
    if (string.IsNullOrWhiteSpace(token))
    {
        return Results.Json(new { message = "Thiếu token phiên người chơi." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var (ok, message) = await repo.SelectAircraftAsync(token, body.AircraftCode, ct);
    return ok ? Results.Ok(new { ok = true, message }) : Results.BadRequest(new { ok = false, message });
});

app.MapPost("/api/hangar/unlock", async (
    HttpContext ctx,
    UnlockAircraftRequest body,
    GameRepository repo,
    CancellationToken ct) =>
{
    string? token = AdminAuthService.ExtractBearerToken(ctx);
    if (string.IsNullOrWhiteSpace(token))
    {
        return Results.Json(new { message = "Thiếu token phiên người chơi." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var res = await repo.UnlockAircraftAsync(token, body.AircraftCode, body.IdempotencyKey, ct, body.ExpectedCoinPrice);
    return res.Ok ? Results.Ok(res) : Results.BadRequest(res);
});

app.MapPost("/api/hangar/unlock-diamonds", async (
    HttpContext ctx,
    UnlockAircraftWithDiamondsRequest body,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string? token = AdminAuthService.ExtractBearerToken(ctx);
    if (string.IsNullOrWhiteSpace(token))
    {
        return Results.Json(new { message = "Thiếu token phiên người chơi." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var res = await repo.UnlockAircraftWithDiamondsAsync(
        token, body.AircraftCode, body.IdempotencyKey, ct, body.ExpectedDiamondPrice);
    return res.Ok ? Results.Ok(res) : Results.BadRequest(res);
});

app.MapGet("/api/monetization/active", async (
    HttpContext ctx,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var res = await repo.GetPublicMonetizationAsync(ct);
    return Results.Ok(res);
});

// =========================================================================
// DEDICATED SERVER AUTHORITATIVE ENDPOINTS (/api/server/*)
// =========================================================================

var serverGroup = app.MapGroup("/api/server")
    .AddEndpointFilter(async (efiContext, next) =>
    {
        var auth = efiContext.HttpContext.RequestServices.GetRequiredService<AdminAuthService>();
        if (!auth.ValidateServerKey(efiContext.HttpContext))
        {
            return Results.Json(new { message = "Invalid or missing X-Server-Key header." }, statusCode: StatusCodes.Status401Unauthorized);
        }
        return await next(efiContext);
    });

serverGroup.MapPost("/verify-join", async (
    ServerVerifyJoinRequest req,
    GameRepository repo,
    PlayerJoinTickets tickets,
    PublicRoomDirectory rooms,
    GameNoticeService notices,
    CancellationToken ct) =>
{
    var grant = req.PlayerToken is { } ticket ? tickets.Redeem(ticket, req.RoomId, req.RequestedAircraftCode) : null;
    var status = await notices.GetStatusAsync(grant?.ClientVersion,ct);
    if (status.MaintenanceActive || status.UpdateRequired)
        return Results.Ok(new ServerVerifyJoinResponse(null,"falcon_x",0,true,status.BlockReason!,1,JoinAllowed:false));
    if ((req.PlayerToken?.StartsWith("join_", StringComparison.Ordinal) == true && grant == null) ||
        (grant?.Room is { } room && !rooms.CanRedeem(room)))
        return Results.Ok(new ServerVerifyJoinResponse(null, "falcon_x", 0, true,
            "Vé vào phòng đã hết hạn hoặc không đúng phòng. Hãy kết nối lại.", 1, JoinAllowed: false));
    var res = await repo.VerifyPlayerJoinAsync(req, ct, grant?.Hash);
    return Results.Ok(res);
});

serverGroup.MapPost("/rooms/heartbeat", (RoomHeartbeat heartbeat, PublicRoomDirectory rooms) =>
    rooms.Report(heartbeat) ? Results.NoContent() : Results.BadRequest());

serverGroup.MapPost("/matches/domination-result", async (
    DominationMatchResultRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    try
    {
        var res = await repo.SubmitDominationMatchResultAsync(req, ct);
        return Results.Ok(res);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { message = ex.Message });
    }
});

// =========================================================================
// ADMIN AUTH & RBAC PROTECTED GROUP (/api/admin/*)
// =========================================================================

static string ClientIp(HttpContext ctx) =>
    ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

app.MapPost("/api/admin/auth/login", async (
    HttpContext ctx,
    AdminLoginRequest req,
    AdminAuthService auth,
    GameRepository repo,
    CancellationToken ct) =>
{
    var login = auth.TryLogin(req.Username, req.Password);
    if (login == null)
    {
        await repo.RecordAuditAsync(
            req.Username ?? "unknown",
            "AdminLogin",
            "Session",
            "admin",
            "Đăng nhập quản trị",
            success: false,
            resultSummary: "Sai tên đăng nhập hoặc mật khẩu.",
            payload: null,
            ipAddress: ClientIp(ctx),
            ct: ct);
        return Results.Json(new { ok = false, message = "Tên đăng nhập hoặc mật khẩu không đúng." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    ctx.Response.Cookies.Append(AdminAuthService.CookieName, login.Value.SessionToken, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = !app.Environment.IsDevelopment() || ctx.Request.IsHttps,
        Path = "/",
        Expires = DateTimeOffset.Parse(login.Value.User.ExpiresAtUtc)
    });

    await repo.RecordAuditAsync(
        login.Value.User.Username,
        "AdminLogin",
        "Session",
        login.Value.User.Username,
        "Đăng nhập trang quản trị",
        success: true,
        resultSummary: "Đăng nhập thành công.",
        payload: null,
        ipAddress: ClientIp(ctx),
        ct: ct);

    return Results.Ok(new
    {
        ok = true,
        token = login.Value.SessionToken,
        user = login.Value.User
    });
}).RequireRateLimiting("admin-login");

var adminGroup = app.MapGroup("/api/admin")
    .AddEndpointFilter(async (efiContext, next) =>
    {
        HttpContext ctx = efiContext.HttpContext;
        var auth = ctx.RequestServices.GetRequiredService<AdminAuthService>();
        var repo = ctx.RequestServices.GetRequiredService<GameRepository>();

        var (status, adminUser) = await auth.InspectAdminCallerAsync(ctx, tok => repo.IsValidPlayerTokenAsync(tok));
        if (status == CallerAuthStatus.NonAdminPlayer)
        {
            return Results.Json(
                new { ok = false, message = "Tài khoản người chơi không có quyền truy cập khu vực Quản trị viên (403 Forbidden)." },
                statusCode: StatusCodes.Status403Forbidden);
        }
        if (status != CallerAuthStatus.AdminAuthenticated || adminUser == null)
        {
            return Results.Json(
                new { ok = false, message = "Vui lòng đăng nhập tài khoản Quản trị viên (401 Unauthorized)." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        ctx.Items["AdminUser"] = adminUser;
        return await next(efiContext);
    });

app.MapPaymentEndpoints(adminGroup);
app.MapGameNoticeEndpoints(adminGroup);

static string CurrentAdmin(HttpContext ctx) =>
    (ctx.Items["AdminUser"] as AdminUserDto)?.Username ?? "admin";

adminGroup.MapGet("/auth/me", (HttpContext ctx) =>
{
    var user = ctx.Items["AdminUser"] as AdminUserDto;
    return Results.Ok(new { ok = true, user });
});

adminGroup.MapPost("/auth/logout", async (
    HttpContext ctx,
    AdminAuthService auth,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    auth.Logout(ctx);
    await repo.RecordAuditAsync(admin, "AdminLogout", "Session", admin, "Đăng xuất", true, "Đã đăng xuất.", null, ClientIp(ctx), ct);
    return Results.Ok(new { ok = true });
});

adminGroup.MapGet("/email-login/status",(EmailOtpService otp,IConfiguration config)=>Results.Ok(new
{
    configured=otp.Configured,senderAddress=config["EmailLogin:FromAddress"]??"",
    expiresInSeconds=EmailOtpService.LifetimeSeconds,resendAfterSeconds=EmailOtpService.ResendSeconds,
    maxAttempts=EmailOtpService.MaxAttempts
}));

// Phase 1.2: Dashboard Telemetry
adminGroup.MapGet("/matchmaking/rooms", (PublicRoomDirectory rooms) => Results.Ok(new { rooms = rooms.GetRooms() }));

adminGroup.MapGet("/dashboard", async (
    ServerOperationsService ops,
    PublicRoomDirectory matchmaking,
    GameRepository repo,
    CancellationToken ct) =>
{
    var domination = await ops.ReadDominationTelemetryAsync(ct);
    var room = await ops.GetCurrentRoomStatusAsync(null, ct);
    var counts = await repo.GetDatabaseSummaryCountsAsync(ct);

    return Results.Ok(new
    {
        serverTimeUtc = DateTime.UtcNow.ToString("O"),
        dominationServer = domination,
        privateRoom = room,
        publicRooms = matchmaking.GetRooms(),
        databaseSummary = new
        {
            totalPlayers = counts.TotalPlayers,
            totalMatches = counts.TotalMatches,
            totalCoinsCirculating = counts.TotalCoinsCirculating,
            activeConfigVersion = counts.ActiveConfigVersion,
            provider = dbOptions.Provider.ToString()
        }
    });
});

adminGroup.MapGet("/survival/map", async (SurvivalMapService service, CancellationToken ct) =>
{
    try
    {
        var (status, order) = await service.ReadAsync(ct);
        bool expanded = status == null || status.LayoutVersion >= SurvivalMapLayout.ExpandedVersion;
        var layout = new
        {
            center = expanded ? SurvivalMapLayout.PlayCenter : SurvivalMapLayout.Lighthouse,
            sectorRadius = expanded
                ? (status?.SectorRadiusMeters ?? order?.SectorRadiusMeters ?? SurvivalMapLayout.SectorRadius)
                : SurvivalMapLayout.LegacySectorRadius,
            minSectorRadius = SurvivalMapLayout.MinSectorRadius,
            maxSectorRadius = SurvivalMapLayout.MaxSectorRadius,
            focusRadius = SurvivalMapLayout.FocusRadius,
            eventOrbit = SurvivalMapLayout.EventOrbit,
            carrierOrbit = SurvivalMapLayout.CarrierOrbit,
            densityGrid = SurvivalMapLayout.DensityGrid,
            flockOffset = SurvivalMapLayout.FlockOffset,
            flockZOffset = SurvivalMapLayout.EventFlock(default, 0).Z,
            homes = Enumerable.Range(0, 4).Select(SurvivalMapLayout.FlockHome).ToArray(),
            zones = expanded ? SurvivalMapLayout.DispatchZones : SurvivalMapLayout.DispatchZones.Take(1).ToArray(),
            patrols = Enum.GetValues<SurvivalConvoyKind>().Select(kind => new
            {
                kind, center = status?.Convoys?.FirstOrDefault(convoy => convoy.Kind == kind)?.PatrolCenter ??
                    (expanded ? SurvivalMapLayout.PatrolCenter(kind) : SurvivalMapLayout.Lighthouse)
            }).ToArray()
        };
        return Results.Ok(new { layout, status, order });
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    { return Results.Problem("Không đọc được trạng thái bản đồ Survival.", statusCode: 503); }
});

adminGroup.MapPost("/survival/map/event", async (HttpContext ctx, SurvivalMapRequest request,
    SurvivalMapService service, GameRepository repo, CancellationToken ct) =>
{
    if (!request.IsValid())
        return Results.BadRequest(new { message = "Chọn điểm trong vùng điều phối, từ 0–2 đàn và thời lượng 1–15 phút." });
    return await ApplySurvivalMapAsync(ctx, request.Revision, request, service, repo, ct);
});

adminGroup.MapDelete("/survival/map/event", (HttpContext ctx, string? revision,
    SurvivalMapService service, GameRepository repo, CancellationToken ct) =>
    ApplySurvivalMapAsync(ctx, revision, null, service, repo, ct));

adminGroup.MapPut("/survival/map/fleet", async (HttpContext ctx, SurvivalMapFleetRequest fleet,
    SurvivalMapService service, GameRepository repo, CancellationToken ct) =>
{
    if (!Enum.IsDefined(fleet.Kind))
        return Results.BadRequest(new { message = "Loại tàu không hợp lệ." });
    return await ApplySurvivalMapAsync(ctx, fleet.Revision, null, service, repo, ct, fleet);
});

adminGroup.MapPut("/survival/map/sector-radius", async (HttpContext ctx, SurvivalMapSectorRadiusRequest request,
    SurvivalMapService service, GameRepository repo, CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (order, error) = await service.ApplySectorRadiusAsync(request.Revision, request.SectorRadiusMeters, ct);
    bool ok = error == null && order != null;
    string summary = ok
        ? $"Cập nhật bán kính vùng chơi Survival: {request.SectorRadiusMeters / 1000.0:0.#} km (đường kính {request.SectorRadiusMeters * 2 / 1000.0:0.#} km)"
        : (error ?? "Không thể cập nhật bán kính vùng chơi.");
    await repo.RecordAuditAsync(
        admin,
        "UpdateSurvivalSectorRadius",
        "SurvivalMap",
        "azure-coast",
        summary,
        ok,
        summary,
        request,
        ClientIp(ctx),
        ct);
    return ok ? Results.Ok(order) : Results.BadRequest(new { message = summary });
});

static async Task<IResult> ApplySurvivalMapAsync(HttpContext ctx, string? revision, SurvivalMapRequest? request,
    SurvivalMapService service, GameRepository repo, CancellationToken ct, SurvivalMapFleetRequest? fleet = null)
{
    try
    {
        var (order, error) = await service.ApplyAsync(revision, request, ct, fleet);
        if (order == null) return Results.Conflict(new { message = error });
        string action = fleet != null ? "UpdateSurvivalMapFleet" :
            request == null ? "EndSurvivalMapEvent" : "StartSurvivalMapEvent";
        string summary = fleet != null ? $"Cập nhật trạng thái của {SurvivalConvoyTuning.DefaultName(fleet.Kind)}" :
            request == null ? "Kết thúc điều phối con mồi" : $"Điều phối {SurvivalConvoyTuning.DefaultName(request.Convoy)} và drone";
        try
        {
            await repo.RecordAuditAsync(CurrentAdmin(ctx), action, "Survival", order.Revision, summary, true,
                "Đã gửi lệnh cho worker Survival.", order, ClientIp(ctx), ct);
        }
        catch (Exception auditError) when (auditError is System.Data.Common.DbException or InvalidOperationException or OperationCanceledException)
        {
            ctx.RequestServices.GetRequiredService<ILogger<SurvivalMapService>>()
                .LogError(auditError, "Survival map order {Revision} was accepted but its audit entry could not be saved.", order.Revision);
        }
        return Results.Accepted(value: order);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    { return Results.Problem("Không gửi được lệnh điều phối Survival.", statusCode: 503); }
}

adminGroup.MapGet("/survival/bots", async (SurvivalBotSettingsService service, SurvivalMapService map, CancellationToken ct) =>
{
    try
    {
        var plan = await service.ReadAsync(ct);
        var (status, _) = await map.ReadAsync(ct);
        return Results.Ok(new { plan, writable = service.Writable, zones = SurvivalMapLayout.DispatchZones,
            worker = status?.BotLayers == null ? null : new { revision = status.BotRevision, layers = status.BotLayers } });
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    { return Results.Problem("Không đọc được cấu hình bot Survival.", statusCode: 503); }
});

adminGroup.MapPut("/survival/bots", async (HttpContext ctx, SurvivalBotPlan request,
    SurvivalBotSettingsService service, GameRepository repo, CancellationToken ct) =>
{
    if (request.Validate() is { } error) return Results.BadRequest(new { message = error });
    if (!service.Writable) return Results.Problem("Worker chưa cấu hình nơi lưu layer bot.", statusCode: 503);
    SurvivalBotPlan? saved;
    try { saved = await service.SaveAsync(request, ct); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    { return Results.Problem("Không lưu được layer bot Survival.", statusCode: 503); }
    if (saved == null) return Results.Conflict(new { message = "Cấu hình đã thay đổi. Hãy tải lại trước khi lưu." });
    await repo.RecordAuditAsync(CurrentAdmin(ctx), "ApplySurvivalBots", "SurvivalBotPlan", saved.Revision!,
        "Cập nhật layer phi công AI", true, "Đã lưu cấu hình cho worker.", saved, ClientIp(ctx), ct);
    return Results.Ok(saved);
});

adminGroup.MapGet("/survival/energy", async (SurvivalEnergySettingsService service, SurvivalMapService map, CancellationToken ct) =>
{
    try
    {
        var plan = await service.ReadAsync(ct);
        var (status, _) = await map.ReadAsync(ct);
        return Results.Ok(new
        {
            plan,
            writable = service.Writable,
            catalog = SurvivalEnergyCatalog.Models,
            attraction = new
            {
                minRadius = SurvivalEnergyPlan.MinPickupRadius,
                maxRadius = SurvivalEnergyPlan.MaxPickupRadius,
                defaultRadius = SurvivalEnergyPlan.DefaultPickupRadius
            },
            worker = status?.Energy
        });
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    { return Results.Problem("Không đọc được cấu hình lõi năng lượng Survival.", statusCode: 503); }
});

adminGroup.MapPut("/survival/energy", async (HttpContext ctx, SurvivalEnergyPlan request,
    SurvivalEnergySettingsService service, GameRepository repo, CancellationToken ct) =>
{
    if (request.Validate() is { } error) return Results.BadRequest(new { message = error });
    if (!service.Writable) return Results.Problem("Worker chưa cấu hình nơi lưu lõi năng lượng.", statusCode: 503);
    SurvivalEnergyPlan? saved;
    try { saved = await service.SaveAsync(request, ct); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    { return Results.Problem("Không lưu được cấu hình lõi năng lượng.", statusCode: 503); }
    if (saved == null) return Results.Conflict(new { message = "Cấu hình đã thay đổi. Hãy tải lại trước khi lưu." });
    await repo.RecordAuditAsync(CurrentAdmin(ctx), "UpdateSurvivalEnergy", "SurvivalEnergyPlan", saved.Revision!,
        "Cập nhật mô hình & thông số lõi năng lượng", true, "Đã lưu cấu hình cho worker.", saved, ClientIp(ctx), ct);
    return Results.Ok(saved);
});

adminGroup.MapPost("/survival/energy/recall", async (HttpContext ctx, SurvivalEnergyRecallRequest? req,
    SurvivalEnergySettingsService service, GameRepository repo, CancellationToken ct) =>
{
    if (!service.Writable) return Results.Problem("Worker chưa cấu hình nơi lưu lõi năng lượng.", statusCode: 503);
    SurvivalEnergyPlan saved;
    try { saved = await service.RecallAsync(req?.DisableSpawning, ct); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    { return Results.Problem("Không gửi được lệnh thu hồi lõi năng lượng.", statusCode: 503); }
    await repo.RecordAuditAsync(CurrentAdmin(ctx), "RecallSurvivalEnergy", "SurvivalEnergyPlan", saved.Revision!,
        req?.DisableSpawning == true ? "Thu hồi toàn bộ lõi năng lượng và tạm dừng sinh mới" : "Thu hồi toàn bộ lõi năng lượng đang nổi",
        true, $"RecallSequence={saved.RecallSequence}", saved, ClientIp(ctx), ct);
    return Results.Ok(saved);
});

adminGroup.MapGet("/survival/config", async (SurvivalSettingsService service, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(new { writable = service.Writable, tuning = await service.ReadAsync(ct),
            patrolCenters = Enum.GetValues<SurvivalConvoyKind>().Select(SurvivalMapLayout.PatrolCenter).ToArray() });
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    {
        return Results.Problem("Không đọc được cấu hình Survival. Kiểm tra tệp trên máy chủ.", statusCode: 503);
    }
});

adminGroup.MapPut("/survival/config", async (
    HttpContext ctx, SurvivalTuning tuning, SurvivalSettingsService service, GameRepository repo, CancellationToken ct) =>
{
    if (!service.Writable)
        return Results.Problem("Máy chủ chưa cấu hình nơi lưu thông số Survival.", statusCode: 503);
    if (tuning.Validate() is { } error)
        return Results.BadRequest(new { message = error });
    tuning = tuning.WithNpcDefaults();

    try
    {
        await service.WriteAsync(tuning, ct);
    }
    catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException)
    {
        return Results.Problem("Không lưu được cấu hình Survival. Kiểm tra quyền ghi trên máy chủ.", statusCode: 503);
    }

    await repo.RecordAuditAsync(CurrentAdmin(ctx), "UpdateSurvivalConfig", "SurvivalConfig", "p0",
        "Cập nhật thông số hệ sinh thái", true, "Áp dụng khi worker khởi động lại.", tuning, ClientIp(ctx), ct);
    return Results.Ok(new { writable = true, tuning });
});

// Phase 1.3: Private Room (Elimination UDP 7781) Management
adminGroup.MapGet("/rooms/current", async (string? code, ServerOperationsService ops, CancellationToken ct) =>
{
    var status = await ops.GetCurrentRoomStatusAsync(code, ct);
    return Results.Ok(status);
});

adminGroup.MapPost("/rooms", async (
    HttpContext ctx,
    CreatePrivateRoomRequest? req,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    int maxPlayers = req?.MaxPlayers ?? 8;
    if (maxPlayers is < 2 or > 8)
    {
        return Results.BadRequest(new { ok = false, message = "Số kết nối phòng riêng phải từ 2 đến 8." });
    }

    var status = await ops.CreateRoomAsync(maxPlayers, ct);
    ops.RecordAdminRoomLifecycle("create", status.Code, CurrentAdmin(ctx), maxPlayers, status.Ok, status.Message);
    await repo.RecordAuditAsync(
        CurrentAdmin(ctx),
        "CreatePrivateRoom",
        "EliminationRoom",
        string.IsNullOrEmpty(status.Code) ? "new" : status.Code,
        $"Tạo phòng riêng tối đa {maxPlayers} kết nối",
        status.Ok,
        status.Message,
        new { maxPlayers, status.Code, status.Phase },
        ClientIp(ctx),
        ct);

    return status.Ok ? Results.Ok(status) : Results.BadRequest(status);
});

adminGroup.MapPost("/rooms/{code}/start", async (
    HttpContext ctx,
    string code,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    var status = await ops.StartRoomAsync(code, ct);
    await repo.RecordAuditAsync(
        CurrentAdmin(ctx),
        "StartPrivateRoom",
        "EliminationRoom",
        code.ToUpperInvariant(),
        "Bắt đầu trận phòng riêng",
        status.Ok,
        status.Message,
        new { status.Players, status.Phase },
        ClientIp(ctx),
        ct);

    return status.Ok ? Results.Ok(status) : Results.BadRequest(status);
});

adminGroup.MapPut("/rooms/{code}/lock", async (
    HttpContext ctx, string code, SetPrivateRoomLockRequest? req,
    ServerOperationsService ops, GameRepository repo, CancellationToken ct) =>
{
    if (req?.Locked is not { } locked)
        return Results.BadRequest(new { ok = false, message = "Chọn khóa hoặc mở khóa phòng." });

    var status = await ops.SetRoomLockAsync(code, locked, ct);
    string action = locked ? "LockPrivateRoom" : "UnlockPrivateRoom";
    string reason = locked ? "Khóa người mới vào phòng" : "Cho phép người mới vào phòng";
    if (status.Ok) status = status with { Message = reason + "." };
    await repo.RecordAuditAsync(CurrentAdmin(ctx), action, "EliminationRoom", code.ToUpperInvariant(),
        reason, status.Ok, status.Message, new { status.IsLocked, status.Phase, status.Players }, ClientIp(ctx), ct);
    return status.Ok ? Results.Ok(status) : Results.BadRequest(status);
});

adminGroup.MapPost("/rooms/{code}/close", async (
    HttpContext ctx,
    string code,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    var status = await ops.CloseRoomAsync(code, ct);
    ops.RecordAdminRoomLifecycle("close", code.ToUpperInvariant(), CurrentAdmin(ctx), status.Capacity, status.Ok, status.Message);
    await repo.RecordAuditAsync(
        CurrentAdmin(ctx),
        "ClosePrivateRoom",
        "EliminationRoom",
        code.ToUpperInvariant(),
        "Đóng phòng riêng",
        status.Ok,
        status.Message,
        null,
        ClientIp(ctx),
        ct);

    return status.Ok ? Results.Ok(status) : Results.BadRequest(status);
});

// Strict Admin Private Room Governance & Player Self-Create Controls
adminGroup.MapGet("/rooms/governance", (HttpContext ctx, ServerOperationsService ops) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    return Results.Ok(ops.GetPrivateRoomGovernance());
});

adminGroup.MapPut("/rooms/policy", async (
    HttpContext ctx,
    UpdatePrivateRoomPolicyRequest req,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string admin = CurrentAdmin(ctx);
    var (ok, message, policy) = ops.UpdatePrivateRoomPolicy(req, admin);
    await repo.RecordAuditAsync(
        admin,
        "UpdatePrivateRoomPolicy",
        "PrivateRoomPolicy",
        "elimination_7781",
        req.Reason ?? message,
        ok,
        message,
        req,
        ClientIp(ctx),
        ct);
    return ok ? Results.Ok(new { ok = true, message, policy }) : Results.BadRequest(new { ok = false, message, policy });
});

adminGroup.MapPost("/rooms/blacklist/{playerId}", async (
    HttpContext ctx,
    string playerId,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (ok, message, policy) = ops.SetPlayerRoomBlacklist(playerId, blocked: true, admin);
    await repo.RecordAuditAsync(admin, "BlacklistPrivateRoomPlayer", "Player", playerId, message, ok, message, null, ClientIp(ctx), ct);
    return ok ? Results.Ok(new { ok = true, message, policy }) : Results.BadRequest(new { ok = false, message, policy });
});

adminGroup.MapDelete("/rooms/blacklist/{playerId}", async (
    HttpContext ctx,
    string playerId,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (ok, message, policy) = ops.SetPlayerRoomBlacklist(playerId, blocked: false, admin);
    await repo.RecordAuditAsync(admin, "UnblacklistPrivateRoomPlayer", "Player", playerId, message, ok, message, null, ClientIp(ctx), ct);
    return ok ? Results.Ok(new { ok = true, message, policy }) : Results.BadRequest(new { ok = false, message, policy });
});

// Player Self-Service Private Room Endpoints (strictly enforced by Admin PrivateRoomPolicy)
app.MapPost("/api/rooms/private/create", async (
    HttpContext ctx,
    CreatePrivateRoomRequest? req,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string? token = AdminAuthService.ExtractBearerToken(ctx);
    if (string.IsNullOrWhiteSpace(token))
        return Results.Json(new { ok = false, message = "Cần đăng nhập tài khoản để tạo phòng riêng." }, statusCode: 401);

    var state = await repo.GetHangarStateAsync(token, ct);
    if (state == null)
        return Results.Json(new { ok = false, message = "Phiên đăng nhập không hợp lệ hoặc đã hết hạn." }, statusCode: 401);

    int requestedMax = req?.MaxPlayers ?? 8;
    var (ok, statusCode, status) = await ops.PlayerCreateRoomAsync(state.Player.PlayerId, state.Player.Callsign, requestedMax, ct);
    return Results.Json(status, statusCode: statusCode);
});

app.MapPost("/api/rooms/private/{code}/start", async (
    HttpContext ctx,
    string code,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string? token = AdminAuthService.ExtractBearerToken(ctx);
    if (string.IsNullOrWhiteSpace(token))
        return Results.Json(new { ok = false, message = "Cần đăng nhập." }, statusCode: 401);
    var state = await repo.GetHangarStateAsync(token, ct);
    if (state == null)
        return Results.Json(new { ok = false, message = "Phiên đăng nhập không hợp lệ." }, statusCode: 401);

    var (_, statusCode, status) = await ops.PlayerManageOwnRoomAsync(state.Player.PlayerId, state.Player.Callsign, "start", code, null, ct);
    return Results.Json(status, statusCode: statusCode);
});

app.MapPut("/api/rooms/private/{code}/lock", async (
    HttpContext ctx,
    string code,
    SetPrivateRoomLockRequest? req,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string? token = AdminAuthService.ExtractBearerToken(ctx);
    if (string.IsNullOrWhiteSpace(token))
        return Results.Json(new { ok = false, message = "Cần đăng nhập." }, statusCode: 401);
    var state = await repo.GetHangarStateAsync(token, ct);
    if (state == null)
        return Results.Json(new { ok = false, message = "Phiên đăng nhập không hợp lệ." }, statusCode: 401);

    var (_, statusCode, status) = await ops.PlayerManageOwnRoomAsync(state.Player.PlayerId, state.Player.Callsign, "lock", code, req?.Locked ?? true, ct);
    return Results.Json(status, statusCode: statusCode);
});

app.MapPost("/api/rooms/private/{code}/close", async (
    HttpContext ctx,
    string code,
    ServerOperationsService ops,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string? token = AdminAuthService.ExtractBearerToken(ctx);
    if (string.IsNullOrWhiteSpace(token))
        return Results.Json(new { ok = false, message = "Cần đăng nhập." }, statusCode: 401);
    var state = await repo.GetHangarStateAsync(token, ct);
    if (state == null)
        return Results.Json(new { ok = false, message = "Phiên đăng nhập không hợp lệ." }, statusCode: 401);

    var (_, statusCode, status) = await ops.PlayerManageOwnRoomAsync(state.Player.PlayerId, state.Player.Callsign, "close", code, null, ct);
    return Results.Json(status, statusCode: statusCode);
});

// Phase 2: Economy, Aircraft Pricing & Player Inventory Management
adminGroup.MapGet("/economy", async (GameRepository repo, CancellationToken ct) =>
{
    var (catalog, rewards) = await repo.GetAdminEconomyAsync(ct);
    return Results.Ok(new { catalog, rewards });
});

adminGroup.MapPut("/aircraft/{code}/pricing", async (
    HttpContext ctx,
    string code,
    UpdateAircraftPricingRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    var (ok, message) = await repo.UpdateAircraftPricingAsync(code, req, ct);
    await repo.RecordAuditAsync(
        CurrentAdmin(ctx),
        "UpdateAircraftPricing",
        "Aircraft",
        code.ToLowerInvariant(),
        req.Reason ?? "Cập nhật giá xu / cách nhận / chỉ số hiển thị Hangar",
        ok,
        message,
        req,
        ClientIp(ctx),
        ct);

    return ok ? Results.Ok(new { ok = true, message }) : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapPut("/economy/rewards", async (
    HttpContext ctx,
    UpdateEconomyRewardsRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (ok, message) = await repo.UpdateEconomyRewardsAsync(req, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        "UpdateEconomyRewards",
        "EconomySettings",
        "domination_default",
        req.Reason ?? "Cập nhật mức thưởng xu Domination",
        ok,
        message,
        req,
        ClientIp(ctx),
        ct);

    return ok ? Results.Ok(new { ok = true, message }) : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapGet("/monetization", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var promo = await repo.GetMonetizationPromotionAsync(ct);
    return Results.Ok(promo);
});

adminGroup.MapGet("/progression/levels", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var cfg = await repo.GetLevelProgressionConfigAsync(ct);
    return Results.Ok(cfg);
});

adminGroup.MapPut("/progression/levels", async (
    HttpContext ctx,
    SaveLevelProgressionRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string admin = CurrentAdmin(ctx);
    var (ok, message, saved) = await repo.SaveLevelProgressionConfigAsync(req, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        "UpdateLevelProgression",
        "LevelProgressionConfig",
        GameRepository.DefaultLevelConfigKey,
        req.Reason ?? $"Cập nhật hệ thống Cấp độ (Max Lv.{req.MaxLevel})",
        ok,
        message,
        new { req.MaxLevel, LevelCount = req.Levels?.Count ?? 0, req.Reason },
        ClientIp(ctx),
        ct);

    return ok
        ? Results.Ok(new { ok = true, message, config = saved })
        : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapPut("/monetization", async (
    HttpContext ctx,
    MonetizationPromotionDto req,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string admin = CurrentAdmin(ctx);
    var (ok, conflict, message, saved) = await repo.UpdateMonetizationPromotionAsync(req, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        "UpdateMonetizationPromotion",
        "MonetizationPromotion",
        req.PromoKey,
        $"Cập nhật Popup Khuyến mãi & Gói Kim Cương (Enabled={req.Enabled})",
        ok,
        message,
        req,
        ClientIp(ctx),
        ct);

    if (conflict) return Results.Conflict(new { ok = false, message });
    return ok ? Results.Ok(saved) : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapGet("/players", async (string? q, int? limit, int? page, HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    int pageSize = Math.Clamp(limit ?? 50, 1, 200);
    int pageNumber = Math.Clamp(page ?? 1, 1, 10000);
    var items = await repo.SearchPlayersAsync(q, pageSize, ct, pageNumber);
    return Results.Ok(new { items = items.Take(pageSize), hasMore = pageNumber < 10000 && items.Count > pageSize });
});

adminGroup.MapGet("/device-access", async (string? q, string? status, int? page, HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    if (status is not (null or "Pending" or "Approved" or "Rejected" or "Revoked"))
        return Results.BadRequest(new { message = "Trạng thái thiết bị không hợp lệ." });
    int pageNumber = Math.Clamp(page ?? 1, 1, 10000);
    var rows = await repo.ListDeviceAccessAsync(q, status, null, ct, pageNumber);
    return Results.Ok(new { items = rows.Take(50), hasMore = rows.Count > 50 });
});

adminGroup.MapGet("/device-access/desktop-policy", async (HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    return Results.Ok(await repo.GetDesktopDevicePolicyAsync(ct));
});

adminGroup.MapPut("/device-access/desktop-policy", async (
    DesktopDevicePolicyUpdate update, HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    if (update.Enabled is not bool enabled)
        return Results.BadRequest(new { message = "Hãy chọn bật hoặc tắt duyệt tự động." });
    return Results.Ok(await repo.UpdateDesktopDevicePolicyAsync(enabled, CurrentAdmin(ctx), ClientIp(ctx), ct));
});

adminGroup.MapPut("/device-access/{id}", async (
    string id, DeviceAccessReview review, HttpContext ctx, GameRepository repo, CancellationToken ct) =>
{
    bool transition = (review.ExpectedStatus, review.Status) is
        ("Pending", "Approved" or "Rejected") or ("Approved", "Revoked") or ("Rejected" or "Revoked", "Approved");
    string reason = review.Reason?.Trim() ?? "";
    if (!transition || reason.Length is < 1 or > 300)
        return Results.BadRequest(new { message = "Hãy chọn thao tác hợp lệ và nhập lý do từ 1 đến 300 ký tự." });
    string admin = CurrentAdmin(ctx);
    var (ok, message) = await repo.ReviewDeviceAccessAsync(id, review with { Reason = reason }, admin, ClientIp(ctx), ct);
    return Results.Json(new { ok, message }, statusCode: ok ? 200 : 409);
});

adminGroup.MapGet("/players/{playerId}", async (string playerId, GameRepository repo, CancellationToken ct) =>
{
    var detail = await repo.GetPlayerDetailAsync(playerId, ct);
    return detail != null
        ? Results.Ok(detail)
        : Results.NotFound(new { message = "Không tìm thấy hồ sơ người chơi." });
});

adminGroup.MapPost("/players/{playerId}/grant-aircraft", async (
    HttpContext ctx,
    string playerId,
    GrantAircraftRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (ok, message) = await repo.GrantAircraftAsync(playerId, req, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        "GrantAircraft",
        "Player",
        playerId,
        req.Reason,
        ok,
        message,
        req,
        ClientIp(ctx),
        ct);

    return ok ? Results.Ok(new { ok = true, message }) : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapPost("/players/{playerId}/revoke-aircraft", async (
    HttpContext ctx,
    string playerId,
    RevokeAircraftRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (ok, message, refundTxId) = await repo.RevokeAircraftAsync(playerId, req, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        "RevokeAircraft",
        "Player",
        playerId,
        req.Reason,
        ok,
        message,
        new { req.AircraftCode, req.RefundCoins, req.RefundAmount, req.RefundDiamonds, req.RefundDiamondAmount, refundTxId },
        ClientIp(ctx),
        ct);

    return ok
        ? Results.Ok(new { ok = true, message, refundTransactionId = refundTxId })
        : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapPost("/players/{playerId}/grant-coins", async (
    HttpContext ctx,
    string playerId,
    AdjustCoinsRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (ok, message, newBalance, txId) = await repo.AdjustCoinsAsync(playerId, req, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        "GrantCoins",
        "Player",
        playerId,
        req.Reason,
        ok,
        message,
        new { req.Amount, txId },
        ClientIp(ctx),
        ct);

    return ok
        ? Results.Ok(new { ok = true, message, newBalance, transactionId = txId })
        : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapPost("/players/{playerId}/grant-diamonds", async (
    HttpContext ctx,
    string playerId,
    AdjustDiamondsRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    string admin = CurrentAdmin(ctx);
    var (ok, message, newBalance, txId, entryHash) = await repo.AdjustDiamondsAsync(playerId, req, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        req.Amount >= 0 ? "GrantDiamonds" : "DeductDiamonds",
        "Player",
        playerId,
        req.Reason,
        ok,
        message,
        new { req.Amount, txId, entryHash },
        ClientIp(ctx),
        ct);

    return ok
        ? Results.Ok(new { ok = true, message, newBalance, transactionId = txId, entryHash })
        : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapGet("/players/{playerId}/diamond-integrity", async (
    HttpContext ctx,
    string playerId,
    GameRepository repo,
    CancellationToken ct) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var integrity = await repo.VerifyDiamondLedgerIntegrityAsync(playerId, ct);
    return Results.Ok(integrity);
});

// Phase 3: Versioned Aircraft Simulation Stats
adminGroup.MapGet("/stats-versions", async (GameRepository repo, CancellationToken ct) =>
{
    var versions = await repo.GetAllStatsVersionsAsync(ct);
    return Results.Ok(new { items = versions });
});

adminGroup.MapPost("/stats-versions/draft", async (
    HttpContext ctx,
    SaveDraftVersionRequest req,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (ok, message, draft) = await repo.SaveDraftVersionAsync(req, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        "SaveStatsDraft",
        "StatsVersion",
        draft?.Header.VersionNumber.ToString() ?? "draft",
        req.Title,
        ok,
        message,
        new { req.Title, req.Notes },
        ClientIp(ctx),
        ct);

    return ok ? Results.Ok(new { ok = true, message, draft }) : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapPost("/stats-versions/{version:int}/publish", async (
    HttpContext ctx,
    int version,
    PublishVersionRequest? req,
    GameRepository repo,
    CancellationToken ct) =>
{
    string admin = CurrentAdmin(ctx);
    var (ok, message, published) = await repo.PublishVersionAsync(version, admin, ct);
    await repo.RecordAuditAsync(
        admin,
        "PublishStatsVersion",
        "StatsVersion",
        $"v{version}",
        req?.Reason ?? $"Công bố phiên bản thông số v{version}",
        ok,
        message,
        new { version },
        ClientIp(ctx),
        ct);

    return ok ? Results.Ok(new { ok = true, message, published }) : Results.BadRequest(new { ok = false, message });
});

adminGroup.MapGet("/audit-logs", async (int? limit, GameRepository repo, CancellationToken ct) =>
{
    var logs = await repo.GetAuditLogsAsync(limit ?? 100, ct);
    return Results.Ok(new { items = logs });
});

adminGroup.MapPost("/rockets/assets", async (HttpContext ctx, RocketRepository rockets, CancellationToken ct) =>
{
    if (ctx.Request.ContentLength is not (>= 32 and <= RocketCatalog.MaxModelBytes) ||
        !string.Equals(ctx.Request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { message = "Gửi một file GLB dạng nhị phân, tối đa 4 MB." });
    try
    {
        byte[] asset = new byte[(int)ctx.Request.ContentLength.Value];
        await ctx.Request.Body.ReadExactlyAsync(asset, ct);
        return Results.Ok(new { assetHash = await rockets.UploadAsync(asset, ct) });
    }
    catch (InvalidDataException error)
    {
        return Results.BadRequest(new { message = error.Message });
    }
    catch (EndOfStreamException)
    {
        return Results.BadRequest(new { message = "File GLB tải lên chưa đầy đủ." });
    }
});

adminGroup.MapPut("/rockets/catalog", async (RocketCatalog input, HttpContext ctx, RocketRepository rockets,
    GameRepository repo, CancellationToken ct) =>
{
    try
    {
        string admin = CurrentAdmin(ctx);
        RocketCatalog? catalog = await rockets.PublishAsync(input, admin, ct);
        if (catalog == null) return Results.Conflict(new { message = "Đã có bản cấu hình mới hơn. Tải lại trước khi lưu." });
        await repo.RecordAuditAsync(admin, "PublishRocketCatalog", "RocketCatalog", catalog.Version.ToString(),
            "Công bố cấu hình rocket", true, "Đã lưu cấu hình cho trận mới.", new { catalog.Version }, ClientIp(ctx), ct);
        return Results.Ok(catalog);
    }
    catch (InvalidDataException error)
    {
        return Results.BadRequest(new { message = error.Message });
    }
});

// Client routes fall back to the SPA. Requests for assets keep normal static-file handling and 404s.
app.MapGet("/admin", (IWebHostEnvironment env) => ServeAdminSpaIndex(env));
app.MapFallbackToFile("/admin/{*subpath:nonfile}", "admin/index.html");

await app.RunAsync();
return 0;

static IResult ServeAdminSpaIndex(IWebHostEnvironment env)
{
    string indexPath = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), "admin", "index.html");
    if (!File.Exists(indexPath))
    {
        return Results.Content(
            "SkyBattle 3D Admin UI has not been built yet. Run 'npm run build' inside frontend/admin/.",
            "text/plain; charset=utf-8",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    return Results.File(indexPath, "text/html; charset=utf-8");
}

static async Task<int> CheckDatabaseAsync(string? connectionString)
{
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        Console.Error.WriteLine("Configure ConnectionStrings:GameDb or fill in game-db.local.txt in Development before checking Azure SQL.");
        return 1;
    }

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    try
    {
        var settings = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(settings.InitialCatalog))
        {
            Console.Error.WriteLine("Specify Database or Initial Catalog in the GameDb connection string.");
            return 1;
        }

        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(timeout.Token);
        await using var command = new SqlCommand("SELECT DB_NAME();", connection);
        var database = await command.ExecuteScalarAsync(timeout.Token);
        Console.WriteLine($"Connected to database: {database}");
        return 0;
    }
    catch (ArgumentException)
    {
        Console.Error.WriteLine("The GameDb connection string is invalid.");
    }
    catch (SqlException exception)
    {
        Console.Error.WriteLine($"Database check failed. SQL error number: {exception.Number}");
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("Database check timed out.");
    }

    return 1;
}
