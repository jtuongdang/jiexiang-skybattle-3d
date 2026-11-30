using MailKit.Security;
using MimeKit;

namespace SkyBattle3D.Api.Services;

public sealed class SmtpLoginEmailSender(IConfiguration config):ILoginEmailSender
{
    private string Value(string name)=>config["EmailLogin:"+name]?.Trim()??"";
    public bool Configured=>config.GetValue<bool>("EmailLogin:Enabled") && Value("Host").Length>0 &&
        Value("Username").Length>0 && Value("Password").Length>0 && EmailOtpService.NormalizeEmail(Value("FromAddress"))!=null &&
        config.GetValue<int>("EmailLogin:Port",587) is >0 and <=65535;
    public async Task SendCodeAsync(string email,string code,int validMinutes,CancellationToken ct)
    {
        if(!Configured) throw new InvalidOperationException("Email sender is not configured.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var message=new MimeMessage();
        message.From.Add(new MailboxAddress("SkyBattle Nexus",Value("FromAddress")));
        message.To.Add(MailboxAddress.Parse(email));
        message.Subject="Mã xác nhận đăng nhập SkyBattle";
        message.Body=new TextPart("plain") { Text=$"Mã đăng nhập SkyBattle của bạn: {code}\n\nMã có hiệu lực {validMinutes} phút và chỉ sử dụng một lần. Không chia sẻ mã này.\nNếu bạn không yêu cầu đăng nhập, hãy bỏ qua email này." };
        int port=config.GetValue<int>("EmailLogin:Port",587);
        using var smtp=new MailKit.Net.Smtp.SmtpClient();
        await smtp.ConnectAsync(Value("Host"),port,port==465?SecureSocketOptions.SslOnConnect:SecureSocketOptions.StartTls,deadline.Token);
        await smtp.AuthenticateAsync(Value("Username"),Value("Password"),deadline.Token);
        await smtp.SendAsync(message,deadline.Token);
        await smtp.DisconnectAsync(true,deadline.Token);
    }
}
