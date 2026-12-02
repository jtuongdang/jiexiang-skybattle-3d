using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkyBattle3D.Api.Models;
using SkyBattle3D.Api.Services;

namespace SkyBattle3D.Api.Data;

public sealed partial class GameRepository
{
    private static readonly JsonSerializerOptions PaymentJson = new(JsonSerializerDefaults.Web);
    private static string PaymentNow => DateTimeOffset.UtcNow.ToString("O");
    private static string NewPaymentId() => "SB" + Convert.ToHexString(RandomNumberGenerator.GetBytes(10));
    private static void CheckPaymentRequestKey(string key)
    {
        if (key == null || !Regex.IsMatch(key, "^[a-zA-Z0-9_-]{16,64}$"))
            throw new PaymentFailure(400, "Mã yêu cầu không hợp lệ.");
    }

    private async Task<int> PaymentExecuteAsync(DbConnection conn, DbTransaction? tx, string sql, CancellationToken ct,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) P(command, name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private async Task<PaymentOrder?> ReadPaymentAsync(DbConnection conn, DbTransaction? tx, string orderId,
        string? playerId, bool admin, PaymentSecurity security, CancellationToken ct)
    {
        string readColumn = admin ? "AdminReadAtUtc" : "PlayerReadAtUtc";
        await using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = $@"SELECT o.SnapshotJson, o.SnapshotMac, o.KeyId, o.Status, o.ReportedAtUtc,
            o.ApprovedAtUtc, o.ReceiptId, o.LedgerTransactionId, o.BankReference, o.ReviewedBy, o.ReviewReason,
            o.ApprovalMac, COALESCE(m.Status, 'Unavailable'), COALESCE(m.Attempts,0), m.SentAtUtc,
            (SELECT COUNT(*) FROM {_db.T("payment_messages")} msg WHERE msg.OrderId=o.OrderId
                AND msg.SenderRole=@other AND msg.CreatedAtUtc > o.{readColumn}),
            o.LedgerEntryHash,
            (SELECT EntryHash FROM {_db.T("diamond_transactions")} d WHERE d.TransactionId=o.LedgerTransactionId)
            FROM {_db.T("payment_orders")} o LEFT JOIN {_db.T("payment_mail")} m ON m.OrderId=o.OrderId
            WHERE o.OrderId=@id AND (@pid IS NULL OR o.PlayerId=@pid);";
        P(command, "@id", orderId);
        P(command, "@pid", (object?)playerId ?? DBNull.Value);
        P(command, "@other", admin ? "Player" : "Admin");
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        string raw = reader.GetString(0), mac = reader.GetString(1), keyId = reader.GetString(2);
        security.Verify(keyId, raw, mac);
        var snapshot = JsonSerializer.Deserialize<PaymentSnapshot>(raw, PaymentJson)!;
        if (snapshot.OrderId != orderId || (playerId != null && snapshot.PlayerId != playerId))
            throw new PaymentFailure(409, "Đơn nạp không khớp tài khoản.");
        string? Value(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        string state = reader.GetString(3);
        if (state == "Pending" && DateTimeOffset.Parse(snapshot.ExpiresAtUtc) <= DateTimeOffset.UtcNow) state = "Expired";
        string? reported = Value(4), approved = Value(5), receipt = Value(6), ledger = Value(7), bank = Value(8), by = Value(9);
        if (state == "Approved" || ledger != null)
        {
            if (state != "Approved" || Value(16) != Value(17))
                throw new PaymentFailure(409, "Trạng thái đơn và sổ kim cương cần được kiểm tra.");
            security.Verify(keyId, ApprovalProof(mac, approved!, receipt!, ledger!, bank!, by!, Value(10)!, Value(16)!), Value(11) ?? "");
        }
        string? supportAt = reported == null ? null : DateTimeOffset.Parse(reported).AddMinutes(10).ToString("O");
        return new(snapshot, state, reported, approved, receipt, ledger, bank, by, Value(10), reader.GetInt32(15),
            reader.GetString(12), reader.GetInt32(13), Value(14),
            state == "Reported" && supportAt != null && DateTimeOffset.UtcNow >= DateTimeOffset.Parse(supportAt), supportAt);
    }

    private static string ApprovalProof(params string[] values) => JsonSerializer.Serialize(values, PaymentJson);

    public async Task<PaymentOrder> CreatePaymentAsync(PlayerProfileDto player, CreatePaymentRequest request,
        PaymentSecurity security, CancellationToken ct)
    {
        CheckPaymentRequestKey(request.IdempotencyKey);
        var gate = AcquirePlayerLock(player.PlayerId);
        await gate.WaitAsync(ct);
        try
        {
            await using var conn = await _db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            // Serialize order creation with other purchases for this player, including across API processes.
            await using (var playerLock = conn.CreateCommand())
            {
                playerLock.Transaction = tx;
                playerLock.CommandText = $"SELECT PlayerId FROM {_db.T("players")}{SqlWriteLock} WHERE PlayerId=@pid;";
                P(playerLock, "@pid", player.PlayerId);
                await playerLock.ExecuteScalarAsync(ct);
            }
            await using (var existing = conn.CreateCommand())
            {
                existing.Transaction = tx;
                existing.CommandText = $"SELECT OrderId FROM {_db.T("payment_orders")} WHERE PlayerId=@pid AND RequestKey=@key;";
                P(existing, "@pid", player.PlayerId);
                P(existing, "@key", request.IdempotencyKey);
                if (await existing.ExecuteScalarAsync(ct) is string id)
                {
                    var previous = (await ReadPaymentAsync(conn, tx, id, player.PlayerId, false, security, ct))!;
                    if (previous.Details.Pack.Id != request.PackId) throw new PaymentFailure(409, "Yêu cầu đã dùng cho gói khác.");
                    await tx.CommitAsync(ct);
                    return previous;
                }
            }
            var config = security.Configuration;
            var pack = config.Packs.FirstOrDefault(p => p.Id == request.PackId && p.Enabled);
            if (!config.Enabled || pack == null) throw new PaymentFailure(400, "Gói nạp chưa được mở hoặc đã ngừng bán.");
            await using (var count = conn.CreateCommand())
            {
                count.Transaction = tx;
                count.CommandText = $"SELECT COUNT(*) FROM {_db.T("payment_orders")} WHERE PlayerId=@pid AND Status IN ('Pending','Reported') AND (ExpiresAtUtc>@now OR Status='Reported');";
                P(count, "@pid", player.PlayerId);
                P(count, "@now", PaymentNow);
                if (Convert.ToInt32(await count.ExecuteScalarAsync(ct)) >= 3)
                    throw new PaymentFailure(409, "Bạn đang có ba đơn chờ. Hãy mở lịch sử hoặc liên hệ hỗ trợ.");
            }
            string? email = null;
            await using (var mailbox = conn.CreateCommand())
            {
                mailbox.Transaction = tx;
                mailbox.CommandText = $"SELECT Email FROM {_db.T("player_google")} WHERE PlayerId=@pid AND EmailVerified=1;";
                P(mailbox, "@pid", player.PlayerId);
                email = await mailbox.ExecuteScalarAsync(ct) as string;
            }
            string now = PaymentNow, orderId = NewPaymentId();
            var snapshot = new PaymentSnapshot(orderId, player.PlayerId, player.Callsign, pack, config.Payee, orderId,
                now, DateTimeOffset.UtcNow.AddMinutes(30).ToString("O"),
                email == null ? null : security.Protect(email));
            string json = JsonSerializer.Serialize(snapshot, PaymentJson);
            await PaymentExecuteAsync(conn, tx, $@"INSERT INTO {_db.T("payment_orders")}
                (OrderId, PlayerId, RequestKey, SnapshotJson, SnapshotMac, KeyId, Status, CreatedAtUtc, ExpiresAtUtc, PlayerReadAtUtc, AdminReadAtUtc)
                VALUES (@id,@pid,@key,@json,@mac,@kid,'Pending',@now,@expires,@now,@now);", ct,
                ("@id",orderId),("@pid",player.PlayerId),("@key",request.IdempotencyKey),("@json",json),
                ("@mac",security.Sign(json)),("@kid",security.KeyId),("@now",now),("@expires",snapshot.ExpiresAtUtc));
            var result = (await ReadPaymentAsync(conn, tx, orderId, player.PlayerId, false, security, ct))!;
            await tx.CommitAsync(ct);
            return result;
        }
        finally { gate.Release(); }
    }

    public async Task<IReadOnlyList<PaymentOrder>> ListPaymentsAsync(string? playerId, bool admin,
        PaymentSecurity security, CancellationToken ct, string? before = null)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        var ids = new List<string>();
        string? beforeTime = null;
        if (!string.IsNullOrEmpty(before))
        {
            var cursor = await ReadPaymentAsync(conn, null, before, playerId, admin, security, ct)
                ?? throw new PaymentFailure(404, "Không tìm thấy mốc lịch sử.");
            beforeTime = cursor.Details.CreatedAtUtc;
        }
        await using (var command = conn.CreateCommand())
        {
            command.CommandText = SelectTopSql(100, $@"OrderId FROM {_db.T("payment_orders")}
                WHERE (@pid IS NULL OR PlayerId=@pid) AND (@time IS NULL OR CreatedAtUtc<@time
                    OR (CreatedAtUtc=@time AND OrderId<@before))
                ORDER BY CreatedAtUtc DESC, OrderId DESC");
            P(command, "@pid", (object?)playerId ?? DBNull.Value);
            P(command, "@time", (object?)beforeTime ?? DBNull.Value);
            P(command, "@before", before ?? "");
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) ids.Add(reader.GetString(0));
        }
        var orders = new List<PaymentOrder>();
        foreach (string id in ids)
            if (await ReadPaymentAsync(conn, null, id, playerId, admin, security, ct) is { } order) orders.Add(order);
        return orders;
    }

    public async Task<PaymentThread> GetPaymentThreadAsync(string orderId, string? playerId, bool admin,
        PaymentSecurity security, CancellationToken ct, bool markRead = true)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        var order = await ReadPaymentAsync(conn, null, orderId, playerId, admin, security, ct)
            ?? throw new PaymentFailure(404, "Không tìm thấy đơn nạp.");
        string cutoff = PaymentNow;
        var messages = new List<PaymentMessage>();
        await using (var command = conn.CreateCommand())
        {
            command.CommandText = $"SELECT Id, SenderRole, MessageText, CreatedAtUtc FROM {_db.T("payment_messages")} WHERE OrderId=@id AND CreatedAtUtc<=@cutoff ORDER BY CreatedAtUtc, Id;";
            P(command, "@id", orderId);
            P(command, "@cutoff", cutoff);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) messages.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3)));
        }
        if (markRead)
        {
            string column = admin ? "AdminReadAtUtc" : "PlayerReadAtUtc";
            await PaymentExecuteAsync(conn, null, $"UPDATE {_db.T("payment_orders")} SET {column}=@now WHERE OrderId=@id;", ct,
                ("@now", cutoff),("@id",orderId));
        }
        return new(order with { UnreadMessages = markRead ? 0 : order.UnreadMessages }, messages);
    }

    public async Task<PaymentOrder> ReportPaymentAsync(string orderId, string playerId, PaymentSecurity security, CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        _ = await ReadPaymentAsync(conn, null, orderId, playerId, false, security, ct)
            ?? throw new PaymentFailure(404, "Không tìm thấy đơn nạp.");
        await PaymentExecuteAsync(conn, null, $"UPDATE {_db.T("payment_orders")} SET Status='Reported',ReportedAtUtc=@now WHERE OrderId=@id AND PlayerId=@pid AND Status='Pending';",
            ct,("@now",PaymentNow),("@id",orderId),("@pid",playerId));
        return (await ReadPaymentAsync(conn, null, orderId, playerId, false, security, ct))!;
    }

    public async Task SendPaymentMessageAsync(string orderId, string? playerId, bool admin,
        PaymentMessageRequest request, PaymentSecurity security, CancellationToken ct)
    {
        CheckPaymentRequestKey(request.IdempotencyKey);
        string text = request.Text?.Trim() ?? "";
        if (text.Length is < 1 or > 2000 || text.Any(c => char.IsControl(c) && c != '\n' && c != '\t'))
            throw new PaymentFailure(400, "Tin nhắn cần từ 1 đến 2.000 ký tự.");
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        _ = await ReadPaymentAsync(conn, tx, orderId, playerId, admin, security, ct)
            ?? throw new PaymentFailure(404, "Không tìm thấy đơn nạp.");
        string role = admin ? "Admin" : "Player";
        await using (var check = conn.CreateCommand())
        {
            check.Transaction = tx;
            check.CommandText = $"SELECT MessageText FROM {_db.T("payment_messages")} WHERE OrderId=@id AND SenderRole=@role AND RequestKey=@key;";
            P(check,"@id",orderId); P(check,"@role",role); P(check,"@key",request.IdempotencyKey);
            if (await check.ExecuteScalarAsync(ct) is string previous)
            {
                if (previous != text) throw new PaymentFailure(409, "Mã gửi đã dùng cho tin nhắn khác.");
                await tx.CommitAsync(ct);
                return;
            }
        }
        await using (var limit = conn.CreateCommand())
        {
            limit.Transaction = tx;
            limit.CommandText = $"SELECT COUNT(*) FROM {_db.T("payment_messages")} WHERE OrderId=@id;";
            P(limit,"@id",orderId);
            if (Convert.ToInt32(await limit.ExecuteScalarAsync(ct)) >= 300)
                throw new PaymentFailure(409, "Cuộc trò chuyện đã đạt giới hạn. Hãy chờ hỗ trợ xử lý.");
        }
        await PaymentExecuteAsync(conn, tx, $@"INSERT INTO {_db.T("payment_messages")}
            (Id, OrderId, SenderRole, MessageText, CreatedAtUtc, RequestKey) VALUES (@mid,@id,@role,@text,@now,@key);",
            ct,("@mid",Guid.NewGuid().ToString("N")),("@id",orderId),("@role",role),("@text",text),
            ("@now",PaymentNow),("@key",request.IdempotencyKey));
        await tx.CommitAsync(ct);
    }

    public async Task<PaymentOrder> ReviewPaymentAsync(string orderId, PaymentReviewRequest request, string admin,
        PaymentSecurity security, CancellationToken ct)
    {
        if (request.Decision is not ("Approve" or "Reject"))
            throw new PaymentFailure(400, "Thao tác duyệt không hợp lệ.");
        string reason = SanitizePlainText(request.Reason, 450);
        string bankReference = (request.BankReference ?? "").Trim().ToUpperInvariant();
        if (reason.Length < 3) throw new PaymentFailure(400, "Hãy ghi nội dung đối chiếu hoặc lý do.");
        if (request.Decision == "Approve" && !Regex.IsMatch(bankReference, "^[A-Z0-9][A-Z0-9_:/.-]{5,79}$"))
            throw new PaymentFailure(400, "Hãy nhập mã giao dịch thực tế trên ngân hàng.");
        var initial = await GetPaymentThreadAsync(orderId, null, true, security, ct, false);
        var gate = AcquirePlayerLock(initial.Order.Details.PlayerId);
        await gate.WaitAsync(ct);
        try
        {
            await using var conn = await _db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            int balance;
            await using (var player = conn.CreateCommand())
            {
                player.Transaction = tx;
                player.CommandText = $"SELECT DiamondBalance FROM {_db.T("players")}{SqlWriteLock} WHERE PlayerId=@pid;";
                P(player,"@pid",initial.Order.Details.PlayerId);
                balance = Convert.ToInt32(await player.ExecuteScalarAsync(ct));
            }
            var order = (await ReadPaymentAsync(conn, tx, orderId, null, true, security, ct))!;
            if (order.Status == "Approved")
            {
                if (request.Decision != "Approve" || order.BankReference != bankReference || request.AmountVnd != order.Details.Pack.AmountVnd)
                    throw new PaymentFailure(409, "Đơn đã được duyệt với thông tin khác.");
                await tx.CommitAsync(ct);
                return order;
            }
            if (order.Status == "Rejected")
            {
                if (request.Decision != "Reject") throw new PaymentFailure(409, "Đơn đã từ chối. Hãy tạo đơn mới để đối soát.");
                await tx.CommitAsync(ct);
                return order;
            }
            string now = PaymentNow;
            if (request.Decision == "Reject")
            {
                await PaymentExecuteAsync(conn, tx, $"UPDATE {_db.T("payment_orders")} SET Status='Rejected',ReviewedBy=@by,ReviewReason=@reason WHERE OrderId=@id;",ct,
                    ("@by",admin),("@reason",reason),("@id",orderId));
            }
            else
            {
                if (order.Status != "Reported") throw new PaymentFailure(409, "Phi công chưa báo đã chuyển tiền.");
                if (request.AmountVnd != order.Details.Pack.AmountVnd)
                    throw new PaymentFailure(400, "Số tiền thực nhận chưa khớp đơn.");
                await using (var duplicate = conn.CreateCommand())
                {
                    duplicate.Transaction = tx;
                    duplicate.CommandText = $"SELECT OrderId FROM {_db.T("payment_orders")}{SqlWriteLock} WHERE BankReference=@ref;";
                    P(duplicate,"@ref",bankReference);
                    if (await duplicate.ExecuteScalarAsync(ct) != null)
                        throw new PaymentFailure(409, "Mã giao dịch ngân hàng đã dùng cho đơn khác.");
                }
                var integrity = await VerifyDiamondLedgerIntegrityInternalAsync(conn, tx, order.Details.PlayerId, balance, ct);
                if (!integrity.Valid) throw new PaymentFailure(409, "Ví cần kiểm tra tính toàn vẹn trước khi cấp kim cương.");
                int diamonds = checked(order.Details.Pack.Diamonds + order.Details.Pack.BonusDiamonds);
                var credited = await AppendDiamondLedgerEntryInternalAsync(conn,tx,order.Details.PlayerId,balance,diamonds,
                    "payment:"+orderId,"PaymentTopUp","PaymentOrder",orderId,reason,admin,now,ct);
                if (!credited.Ok) throw new PaymentFailure(409, credited.Error!);
                string receipt = "RC-" + orderId;
                string raw = JsonSerializer.Serialize(order.Details, PaymentJson);
                string proof = security.Sign(ApprovalProof(security.Sign(raw),now,receipt,credited.TransactionId!,bankReference,admin,reason,credited.EntryHash!));
                await PaymentExecuteAsync(conn,tx,$@"UPDATE {_db.T("payment_orders")} SET Status='Approved',
                    ApprovedAtUtc=@now,ReceiptId=@receipt,LedgerTransactionId=@ledger,BankReference=@ref,
                    ReviewedBy=@by,ReviewReason=@reason,ApprovalMac=@proof,LedgerEntryHash=@entryHash WHERE OrderId=@id;",ct,
                    ("@now",now),("@receipt",receipt),("@ledger",credited.TransactionId),("@ref",bankReference),
                    ("@by",admin),("@reason",reason),("@proof",proof),("@entryHash",credited.EntryHash),("@id",orderId));
                if (order.Details.EmailCiphertext != null)
                    await PaymentExecuteAsync(conn,tx,$@"INSERT INTO {_db.T("payment_mail")}
                        (OrderId,Status,Attempts,AvailableAtUtc,LastRequestedAtUtc) VALUES (@id,'Pending',0,@now,@now);",
                        ct,("@id",orderId),("@now",now));
            }
            var result = (await ReadPaymentAsync(conn,tx,orderId,null,true,security,ct))!;
            await tx.CommitAsync(ct);
            return result;
        }
        finally { gate.Release(); }
    }
}
