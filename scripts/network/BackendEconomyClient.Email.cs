using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Mobile;

namespace SkyBattle3D.Network;

internal sealed record EmailLoginChallenge(string ChallengeId,int ExpiresInSeconds,int ResendAfterSeconds);
internal sealed record EmailLoginReply(string Message,EmailLoginChallenge? Challenge=null);

public static partial class BackendEconomyClient
{
    private sealed record EmailStartPayload(string Email,PilotDeviceIdentity Device);
    private sealed record EmailVerifyPayload(string ChallengeId,string Code,PilotDeviceIdentity Device);
    private static PilotDeviceIdentity EmailDevice()
    {
        var device=PilotDeviceIdentity.GetCurrent();
        return OS.HasFeature("editor") && MobilePlatform.OnlineEnabled?device with {Platform="iOS"}:device;
    }
    internal static async Task<EmailLoginReply> RequestEmailCodeAsync(string email,CancellationToken ct)
    {
        if(!MobilePlatform.OnlineEnabled || IsBackendDisabledByCli()) return new("Bản thử hiện đang ở chế độ offline.");
        try
        {
            using var response=await SendAccountRequestAsync(HttpMethod.Post,"/api/player/auth/email/request",
                new EmailStartPayload(email.Trim(),EmailDevice()),null,ct);
            var reply=JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct),AccountJson.Default.EmailLoginReply);
            return response.IsSuccessStatusCode && reply?.Challenge!=null?reply:new(reply?.Message??"Chưa gửi được mã xác nhận.");
        }
        catch(Exception ex) when(IsAccountRequestError(ex,ct)) { return new("Chưa kết nối được dịch vụ gửi mã. Hãy thử lại."); }
    }
    internal static async Task<ProfileReply> VerifyEmailCodeAsync(string challengeId,string code,CancellationToken ct)
    {
        if(!MobilePlatform.OnlineEnabled || IsBackendDisabledByCli()) return new(null,"Bản thử hiện đang ở chế độ offline.");
        try
        {
            using var response=await SendAccountRequestAsync(HttpMethod.Post,"/api/player/auth/email/verify",
                new EmailVerifyPayload(challengeId,code.Trim(),EmailDevice()),null,ct);
            if(!response.IsSuccessStatusCode) return await ReadAccountErrorAsync(response,ct);
            var result=JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct),AccountJson.Default.GoogleExchangeReply);
            if(result?.Profile?.Player==null || string.IsNullOrWhiteSpace(result.PlayerToken)) return new(null,"Máy chủ chưa cấp được phiên đăng nhập.");
            ProfileLoginSucceeded(result);
            return new(result.Profile,"");
        }
        catch(Exception ex) when(IsAccountRequestError(ex,ct)) { return new(null,"Chưa xác nhận được mã. Hãy thử lại."); }
    }

    internal static async Task<string?> DeleteMobileAccountAsync(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(PlayerToken)) return "Hãy đăng nhập lại trước khi xóa tài khoản.";
        try
        {
            using var response = await SendAccountRequestAsync(HttpMethod.Delete, "/api/player/profile",
                null, PlayerToken, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                ForgetGoogleSession();
                return "Phiên đã hết hạn. Hãy đăng nhập lại để xóa tài khoản.";
            }
            if (!response.IsSuccessStatusCode)
                return "Máy chủ chưa xác nhận việc xóa tài khoản. Hãy thử lại.";
            ForgetGoogleSession();
            return null;
        }
        catch (Exception ex) when (IsAccountRequestError(ex, ct))
        {
            return "Không kết nối được với máy chủ. Hãy thử lại.";
        }
    }
}
