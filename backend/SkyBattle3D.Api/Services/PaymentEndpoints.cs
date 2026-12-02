using System.Data.Common;
using SkyBattle3D.Api.Data;
using SkyBattle3D.Api.Models;

namespace SkyBattle3D.Api.Services;

public static class PaymentEndpoints
{
    private static PaymentOrder Public(PaymentOrder order) =>
        order with { Details = order.Details with { EmailCiphertext = null } };
    private static PaymentThread Public(PaymentThread thread) => thread with { Order = Public(thread.Order) };
    private static string Player(HttpContext ctx) => ((PlayerProfileDto)ctx.Items["PaymentPlayer"]!).PlayerId;
    private static string Admin(HttpContext ctx) => ((AdminUserDto)ctx.Items["AdminUser"]!).Username;

    private static async Task<IResult> Handle(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (PaymentFailure error) { return Results.Json(new { message = error.Message }, statusCode:error.Status); }
        catch (DbException)
        {
            return Results.Json(new { message = "Giao dịch đang được xử lý hoặc mã đã dùng. Hãy tải lại đơn trước khi thử lại." },statusCode:409);
        }
    }

    private static void StepUp(HttpContext ctx, AdminAuthService auth, PaymentSecurity security, string password, string? totp)
    {
        if (!auth.VerifyCredentials(Admin(ctx),password))
            throw new PaymentFailure(403,"Mật khẩu quản trị chưa đúng.");
        security.RequireTotp(totp);
    }

    public static void MapPaymentEndpoints(this WebApplication app, RouteGroupBuilder adminGroup)
    {
        var player = app.MapGroup("/api/player/payments").RequireRateLimiting("payments-read")
            .AddEndpointFilter(async (context,next) =>
            {
                var ctx = context.HttpContext;
                ctx.Response.Headers.CacheControl = "no-store";
                var repository = ctx.RequestServices.GetRequiredService<GameRepository>();
                var profile = await repository.GetPlayerByTokenAsync(AdminAuthService.ExtractBearerToken(ctx),ctx.RequestAborted);
                if (profile == null) return Results.Json(new {message="Hãy đăng nhập để xem đơn nạp."},statusCode:401);
                ctx.Items["PaymentPlayer"] = profile;
                return await GuardRequest(ctx, () => next(context));
            });

        player.MapGet("/catalog",(PaymentSecurity security) =>
        {
            var config = security.Configuration;
            return Results.Ok(new PaymentCatalog(config.Enabled, config.Enabled ? config.Payee : null,
                config.Enabled ? config.Packs.Where(p=>p.Enabled).ToArray() : []));
        });
        player.MapGet("/orders",(HttpContext ctx, GameRepository repo, PaymentSecurity security, string? before, CancellationToken ct) =>
            Handle(async()=>Results.Ok((await repo.ListPaymentsAsync(Player(ctx),false,security,ct,before)).Select(Public))));
        player.MapPost("/orders",(HttpContext ctx, CreatePaymentRequest request, GameRepository repo, PaymentSecurity security, CancellationToken ct) =>
            Handle(async()=>Results.Ok(Public(await repo.CreatePaymentAsync((PlayerProfileDto)ctx.Items["PaymentPlayer"]!,request,security,ct)))))
            .RequireRateLimiting("payments-write");
        player.MapGet("/orders/{id}",(string id,HttpContext ctx,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>Results.Ok(Public(await repo.GetPaymentThreadAsync(id,Player(ctx),false,security,ct)))));
        player.MapPost("/orders/{id}/reported",(string id,HttpContext ctx,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>Results.Ok(Public(await repo.ReportPaymentAsync(id,Player(ctx),security,ct)))))
            .RequireRateLimiting("payments-write");
        player.MapPost("/orders/{id}/messages",(string id,PaymentMessageRequest request,HttpContext ctx,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>
            {
                await repo.SendPaymentMessageAsync(id,Player(ctx),false,request,security,ct);
                return Results.Ok(new {ok=true});
            })).RequireRateLimiting("payments-write");
        player.MapGet("/orders/{id}/qr",(string id,HttpContext ctx,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>
            {
                var thread = await repo.GetPaymentThreadAsync(id,Player(ctx),false,security,ct,false);
                if (thread.Order.Status is not ("Pending" or "Reported")) throw new PaymentFailure(409,"Đơn đã hết hạn hoặc đã được xử lý.");
                return Results.File(PaymentDocuments.QrPng(thread.Order.Details),"image/png");
            }));
        player.MapGet("/orders/{id}/receipt",(string id,HttpContext ctx,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>
            {
                var thread = await repo.GetPaymentThreadAsync(id,Player(ctx),false,security,ct,false);
                return Results.File(PaymentDocuments.ReceiptPdf(thread.Order),"application/pdf",thread.Order.ReceiptId+".pdf");
            }));

        var admin = adminGroup.MapGroup("/payments").RequireRateLimiting("payment-admin")
            .AddEndpointFilter(async (context,next) =>
            {
                context.HttpContext.Response.Headers.CacheControl="no-store";
                return await GuardRequest(context.HttpContext, () => next(context));
            });
        admin.MapGet("/settings",(PaymentSecurity security,IPaymentEmailSender mail)=>
            Results.Ok(new {configuration=security.Configuration,security=new PaymentSecurityStatus(security.MfaEnabled,security.MfaRequired,mail.Configured)}));
        admin.MapPut("/settings",(HttpContext ctx,PaymentConfigurationRequest request,PaymentSecurity security,AdminAuthService auth,GameRepository repo,CancellationToken ct)=>
            Handle(async()=>
            {
                StepUp(ctx,auth,security,request.Password,request.TotpCode);
                security.SaveConfiguration(request.Configuration);
                await repo.RecordAuditAsync(Admin(ctx),"PaymentConfiguration","Payment","recipient",
                    "Cập nhật cấu hình nhận tiền",true,"Đã lưu cấu hình nhận tiền",new {revision=security.Configuration.Revision},ctx.Connection.RemoteIpAddress?.ToString()??"",ct);
                return Results.Ok(new {configuration=security.Configuration});
            })).RequireRateLimiting("payment-sensitive");
        admin.MapPost("/mfa/enroll",(HttpContext ctx,PaymentMfaRequest request,PaymentSecurity security,AdminAuthService auth)=>
            Handle(()=>
            {
                if (!auth.VerifyCredentials(Admin(ctx),request.Password)) throw new PaymentFailure(403,"Mật khẩu quản trị chưa đúng.");
                string secret=security.BeginMfaEnrollment();
                return Task.FromResult<IResult>(Results.Ok(new {secret,uri="otpauth://totp/SkyBattle%3APayments?secret="+secret+"&issuer=SkyBattle&digits=6&period=30"}));
            })).RequireRateLimiting("payment-sensitive");
        admin.MapPost("/mfa/confirm",(HttpContext ctx,PaymentMfaRequest request,PaymentSecurity security,AdminAuthService auth)=>
            Handle(()=>
            {
                if (!auth.VerifyCredentials(Admin(ctx),request.Password)) throw new PaymentFailure(403,"Mật khẩu quản trị chưa đúng.");
                security.CompleteMfaEnrollment(request.Code??"");
                return Task.FromResult<IResult>(Results.Ok(new {ok=true}));
            })).RequireRateLimiting("payment-sensitive");
        admin.MapGet("/orders",(GameRepository repo,PaymentSecurity security,string? before,CancellationToken ct)=>
            Handle(async()=>Results.Ok((await repo.ListPaymentsAsync(null,true,security,ct,before)).Select(Public))));
        admin.MapGet("/orders/{id}",(string id,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>Results.Ok(Public(await repo.GetPaymentThreadAsync(id,null,true,security,ct)))));
        admin.MapPost("/orders/{id}/review",(string id,PaymentReviewRequest request,HttpContext ctx,GameRepository repo,PaymentSecurity security,AdminAuthService auth,CancellationToken ct)=>
            Handle(async()=>
            {
                StepUp(ctx,auth,security,request.Password,request.TotpCode);
                var order=await repo.ReviewPaymentAsync(id,request,Admin(ctx),security,ct);
                await repo.RecordAuditAsync(Admin(ctx),"PaymentReview","PaymentOrder",id,"Đối chiếu đơn nạp",true,
                    order.Status,new {orderId=id,decision=request.Decision},ctx.Connection.RemoteIpAddress?.ToString()??"",ct);
                return Results.Ok(Public(order));
            })).RequireRateLimiting("payment-sensitive");
        admin.MapPost("/orders/{id}/messages",(string id,PaymentMessageRequest request,HttpContext ctx,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>
            {
                await repo.SendPaymentMessageAsync(id,null,true,request,security,ct);
                return Results.Ok(new {ok=true});
            }));
        admin.MapPost("/orders/{id}/resend",(string id,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>
            {
                await repo.ResendPaymentMailAsync(id,security,ct);
                return Results.Ok(new {ok=true});
            }));
        admin.MapGet("/orders/{id}/receipt",(string id,GameRepository repo,PaymentSecurity security,CancellationToken ct)=>
            Handle(async()=>
            {
                var thread=await repo.GetPaymentThreadAsync(id,null,true,security,ct,false);
                return Results.File(PaymentDocuments.ReceiptPdf(thread.Order),"application/pdf",thread.Order.ReceiptId+".pdf");
            }));
    }

    private static async ValueTask<object?> GuardRequest(HttpContext ctx, Func<ValueTask<object?>> next)
    {
        if (ctx.Request.Method is not ("GET" or "HEAD"))
        {
            if (ctx.Request.Headers["X-SkyBattle-Payment"]!="1")
                return Results.Json(new {message="Thiếu xác nhận yêu cầu."},statusCode:403);
            string origin=ctx.Request.Headers.Origin.ToString();
            if (origin.Length>0 && (!Uri.TryCreate(origin,UriKind.Absolute,out var uri) ||
                !string.Equals(uri.Authority,ctx.Request.Host.Value,StringComparison.OrdinalIgnoreCase) ||
                uri.Scheme!=ctx.Request.Scheme))
                return Results.Json(new {message="Nguồn yêu cầu không hợp lệ."},statusCode:403);
        }
        return await next();
    }
}
