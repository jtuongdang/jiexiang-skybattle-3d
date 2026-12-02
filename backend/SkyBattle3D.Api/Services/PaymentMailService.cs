using MailKit.Security;
using MimeKit;
using SkyBattle3D.Api.Data;
using SkyBattle3D.Api.Models;

namespace SkyBattle3D.Api.Services;

public interface IPaymentEmailSender
{
    bool Configured { get; }
    Task SendAsync(PaymentMailWork work, CancellationToken ct);
}

public sealed class PaymentEmailSender(IConfiguration config) : IPaymentEmailSender
{
    private string Value(string name) => config["EmailLogin:" + name]?.Trim() ?? "";
    public bool Configured => config.GetValue<bool>("EmailLogin:Enabled") && Value("Host").Length > 0 &&
        Value("Username").Length > 0 && Value("Password").Length > 0 &&
        EmailOtpService.NormalizeEmail(Value("FromAddress")) != null;

    public async Task SendAsync(PaymentMailWork work, CancellationToken ct)
    {
        if (!Configured) throw new InvalidOperationException("Email sender is not configured.");
        using var message = CreateMessage(work);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        int port = config.GetValue<int>("EmailLogin:Port",587);
        using var client = new MailKit.Net.Smtp.SmtpClient();
        await client.ConnectAsync(Value("Host"),port,port==465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,deadline.Token);
        await client.AuthenticateAsync(Value("Username"),Value("Password"),deadline.Token);
        await client.SendAsync(message,deadline.Token);
        await client.DisconnectAsync(true,deadline.Token);
    }

    public MimeMessage CreateMessage(PaymentMailWork work)
    {
        var order = work.Order;
        var details = order.Details;
        var message = new MimeMessage();
        message.MessageId = order.ReceiptId!.ToLowerInvariant() + "@skybattle-receipts";
        message.From.Add(new MailboxAddress("SkyBattle 3D", Value("FromAddress")));
        message.To.Add(MailboxAddress.Parse(work.Recipient));
        message.Subject = "Cảm ơn bạn • Biên nhận SkyBattle " + order.ReceiptId;
        var body = new BodyBuilder {
            TextBody = $"Cảm ơn bạn đã đồng hành cùng SkyBattle 3D!\n\n" +
                $"Đơn {details.OrderId} đã được xác nhận thanh toán.\n" +
                $"Số tiền: {details.Pack.AmountVnd:N0} VNĐ\n" +
                $"Kim cương: {details.Pack.Diamonds:N0} + {details.Pack.BonusDiamonds:N0} thưởng.\n\n" +
                "Biên nhận PDF được đính kèm. Bạn cũng có thể tải lại trong Lịch sử nạp.\n" +
                "Nếu cần hỗ trợ, mở đơn này trong game và chọn Liên hệ hỗ trợ."
        };
        body.Attachments.Add(order.ReceiptId + ".pdf", PaymentDocuments.ReceiptPdf(order), ContentType.Parse("application/pdf"));
        message.Body = body.ToMessageBody();
        return message;
    }
}

public sealed class PaymentMailService(GameRepository repository, PaymentSecurity security,
    IPaymentEmailSender sender, ILogger<PaymentMailService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (sender.Configured)
                {
                    var work = await repository.ClaimPaymentMailAsync(security, stoppingToken);
                    if (work != null)
                    {
                        bool sent = false;
                        try { await sender.SendAsync(work, stoppingToken); sent = true; }
                        catch (Exception) when (!stoppingToken.IsCancellationRequested)
                        {
                            logger.LogWarning("Receipt email delivery failed for {OrderId}; retry is scheduled.",work.OrderId);
                        }
                        await repository.CompletePaymentMailAsync(work,sent,stoppingToken);
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(10),stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                logger.LogWarning("Payment receipt worker will retry after a processing error.");
                await Task.Delay(TimeSpan.FromSeconds(20),stoppingToken);
            }
        }
    }
}
