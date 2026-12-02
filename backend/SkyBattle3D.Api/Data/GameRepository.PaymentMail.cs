using System.Data;
using System.Data.Common;
using SkyBattle3D.Api.Models;
using SkyBattle3D.Api.Services;

namespace SkyBattle3D.Api.Data;

public sealed partial class GameRepository
{
    public async Task<PaymentMailWork?> ClaimPaymentMailAsync(PaymentSecurity security, CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        string now = PaymentNow;
        string? id;
        await using (var command = conn.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = SelectTopSql(1, $@"OrderId FROM {_db.T("payment_mail")}{SqlWriteLock}
                WHERE (Status='Pending' OR (Status='Sending' AND LeaseUntilUtc<@now))
                AND AvailableAtUtc<=@now ORDER BY AvailableAtUtc,OrderId");
            P(command, "@now", now);
            id = await command.ExecuteScalarAsync(ct) as string;
        }
        if (id == null) { await tx.CommitAsync(ct); return null; }
        string lease = Guid.NewGuid().ToString("N");
        await PaymentExecuteAsync(conn, tx, $@"UPDATE {_db.T("payment_mail")}
            SET Status='Sending',Attempts=Attempts+1,Lease=@lease,LeaseUntilUtc=@until
            WHERE OrderId=@id;",ct,("@lease",lease),("@until",DateTimeOffset.UtcNow.AddMinutes(2).ToString("O")),("@id",id));
        var order = (await ReadPaymentAsync(conn, tx, id, null, true, security, ct))!;
        if (order.Status != "Approved" || order.Details.EmailCiphertext == null)
            throw new PaymentFailure(409, "Chứng từ gửi email chưa hợp lệ.");
        string recipient = security.Unprotect(order.Details.EmailCiphertext);
        await tx.CommitAsync(ct);
        return new(id, lease, order, recipient);
    }

    public async Task CompletePaymentMailAsync(PaymentMailWork work, bool success, CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        string status = success ? "Sent" : work.Order.EmailAttempts >= 8 ? "Failed" : "Pending";
        int delay = Math.Min(360, (int)Math.Pow(2, Math.Min(work.Order.EmailAttempts, 8)));
        await PaymentExecuteAsync(conn, null, $@"UPDATE {_db.T("payment_mail")}
            SET Status=@status,SentAtUtc=@sent,AvailableAtUtc=@next,Lease=NULL,LeaseUntilUtc=NULL
            WHERE OrderId=@id AND Lease=@lease AND Status='Sending';", ct,
            ("@status",status),("@sent",success ? PaymentNow : null),
            ("@next",DateTimeOffset.UtcNow.AddMinutes(delay).ToString("O")),("@id",work.OrderId),("@lease",work.Lease));
    }

    public async Task ResendPaymentMailAsync(string orderId, PaymentSecurity security, CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        var order = await ReadPaymentAsync(conn, null, orderId, null, true, security, ct)
            ?? throw new PaymentFailure(404, "Không tìm thấy đơn.");
        if (order.Status != "Approved" || order.Details.EmailCiphertext == null)
            throw new PaymentFailure(409, "Đơn chưa có biên nhận hoặc chưa có email đã xác minh.");
        int changed = await PaymentExecuteAsync(conn, null, $@"UPDATE {_db.T("payment_mail")}
            SET Status='Pending',Attempts=0,AvailableAtUtc=@now,LastRequestedAtUtc=@now
            WHERE OrderId=@id AND Status IN ('Sent','Failed')
            AND LastRequestedAtUtc<@cooldown;",ct,("@now",PaymentNow),("@id",orderId),
            ("@cooldown",DateTimeOffset.UtcNow.AddMinutes(-2).ToString("O")));
        if (changed == 0) throw new PaymentFailure(409, "Email đang gửi hoặc vừa được yêu cầu. Hãy chờ hai phút.");
    }
}
