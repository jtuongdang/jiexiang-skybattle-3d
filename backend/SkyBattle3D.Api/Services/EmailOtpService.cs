using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using SkyBattle3D.Api.Data;

namespace SkyBattle3D.Api.Services;

public interface ILoginEmailSender
{
    bool Configured { get; }
    Task SendCodeAsync(string email,string code,int validMinutes,CancellationToken ct);
}
public sealed record EmailCodeStartRequest(string? Email,PlayerDeviceRegistration? Device);
public sealed record EmailCodeVerifyRequest(string? ChallengeId,string? Code,PlayerDeviceRegistration? Device);
public sealed record EmailCodeIssued(string ChallengeId,int ExpiresInSeconds,int ResendAfterSeconds);
public sealed record EmailOtpResult(int Status,string Message,EmailCodeIssued? Challenge=null,string? VerifiedEmail=null);

/// <summary>Bounded, single-use challenges for this VM. Restarting the API invalidates outstanding codes.</summary>
public sealed class EmailOtpService(ILoginEmailSender sender,TimeProvider clock)
{
    private sealed record Challenge(string Email,string Device,string Proof,byte[] Hash,DateTimeOffset Expires)
    { public int Attempts; public bool Delivered; }
    private sealed class SendWindow(DateTimeOffset now)
    { public DateTimeOffset Started=now,Last=now; public int Count; }
    private readonly object _gate=new();
    private readonly Dictionary<string,Challenge> _challenges=new(StringComparer.Ordinal);
    private readonly Dictionary<string,SendWindow> _sends=new(StringComparer.Ordinal);
    private readonly byte[] _key=RandomNumberGenerator.GetBytes(32);
    public const int LifetimeSeconds=300,ResendSeconds=60,MaxAttempts=5;
    public bool Configured=>sender.Configured;
    public static string? NormalizeEmail(string? input)
    {
        string value=(input??"").Trim();
        if(value.Length is <3 or >254 || value.Any(char.IsControl) ||
            !MailAddress.TryCreate(value,out var parsed) || parsed.Address!=value || !parsed.Host.Contains('.')) return null;
        return parsed.Address.ToLowerInvariant();
    }
    private byte[] CodeHash(string id,string code)=>HMACSHA256.HashData(_key,Encoding.UTF8.GetBytes(id+":"+code));
    private static string Proof(PlayerDeviceRegistration d)=>AdminAuthService.Sha256Hex(d.DeviceProof!);
    private void Prune(DateTimeOffset now)
    {
        foreach(var id in _challenges.Where(p=>p.Value.Expires<=now).Select(p=>p.Key).ToArray()) _challenges.Remove(id);
        foreach(var email in _sends.Where(p=>now-p.Value.Started>=TimeSpan.FromMinutes(15)).Select(p=>p.Key).ToArray()) _sends.Remove(email);
    }
    public async Task<EmailOtpResult> RequestAsync(EmailCodeStartRequest request,CancellationToken ct)
    {
        string? email=NormalizeEmail(request.Email);
        if(email==null || request.Device is not {IsValid:true,Platform:"iOS"} device)
            return new(400,"Email hoặc mã thiết bị iPhone không hợp lệ.");
        if(!sender.Configured) return new(503,"Dịch vụ gửi mã chưa sẵn sàng. Hãy thử lại sau.");
        string id=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        string code=RandomNumberGenerator.GetInt32(1000000).ToString("D6");
        Challenge challenge;
        lock(_gate)
        {
            var now=clock.GetUtcNow(); Prune(now);
            if(_challenges.Count>=5000 || _sends.Count>=5000) return new(429,"Đang có nhiều yêu cầu. Hãy thử lại sau.");
            if(_sends.TryGetValue(email,out var window))
            {
                if(now-window.Last<TimeSpan.FromSeconds(ResendSeconds) || window.Count>=3)
                    return new(429,"Hãy chờ trước khi yêu cầu mã mới.");
            }
            else _sends[email]=window=new(now);
            window.Count++;window.Last=now;
            challenge=new(email,device.DeviceCode!,Proof(device),CodeHash(id,code),now.AddSeconds(LifetimeSeconds));
            // Only the most recent request for this mailbox and installation can be used.
            foreach(string old in _challenges.Where(p=>p.Value.Email==email && p.Value.Device==device.DeviceCode && p.Value.Proof==challenge.Proof).Select(p=>p.Key).ToArray())
                _challenges.Remove(old);
            _challenges[id]=challenge;
        }
        try
        {
            await sender.SendCodeAsync(email,code,LifetimeSeconds/60,ct);
            lock(_gate)
            {
                if(!_challenges.TryGetValue(id,out var current) || !ReferenceEquals(current,challenge) || current.Expires<=clock.GetUtcNow())
                    return new(400,"Mã đã hết hạn. Hãy yêu cầu mã mới.");
                challenge.Delivered=true;
            }
            return new(200,"Đã gửi mã xác nhận. Hãy kiểm tra hộp thư và thư rác.",new(id,LifetimeSeconds,ResendSeconds));
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested)
        { lock(_gate) _challenges.Remove(id);throw; }
        catch
        {
            lock(_gate) _challenges.Remove(id);
            // Do not return or log SMTP credentials, message contents or provider exception details.
            return new(503,"Chưa gửi được mã xác nhận. Hãy thử lại sau.");
        }
    }
    public EmailOtpResult Verify(EmailCodeVerifyRequest request)
    {
        if(request.ChallengeId?.Length!=48 || request.Device is not {IsValid:true,Platform:"iOS"} device ||
            request.Code?.Length!=6 || !request.Code.All(char.IsAsciiDigit))
            return new(400,"Mã xác nhận không hợp lệ hoặc đã hết hạn.");
        lock(_gate)
        {
            var now=clock.GetUtcNow();Prune(now);
            if(!_challenges.TryGetValue(request.ChallengeId,out var challenge) || !challenge.Delivered)
                return new(400,"Mã xác nhận không hợp lệ hoặc đã hết hạn.");
            if(challenge.Device!=device.DeviceCode || challenge.Proof!=Proof(device))
                return new(400,"Mã xác nhận không hợp lệ hoặc đã hết hạn.");
            challenge.Attempts++;
            bool ok=CryptographicOperations.FixedTimeEquals(challenge.Hash,CodeHash(request.ChallengeId,request.Code));
            if(ok || challenge.Attempts>=MaxAttempts) _challenges.Remove(request.ChallengeId);
            return ok?new(200,"Đã xác minh email.",VerifiedEmail:challenge.Email):new(400,"Mã xác nhận không hợp lệ hoặc đã hết hạn.");
        }
    }
}
