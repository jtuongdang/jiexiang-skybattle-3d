using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using SkyBattle3D.Api.Services;

namespace SkyBattle3D.Api.Data;

public sealed record PlayerDeviceRegistration(string? DeviceCode, string? DeviceProof, string? Platform)
{
    public bool IsValid => IsHash(DeviceCode) && IsHash(DeviceProof) && Platform is "Windows" or "macOS" or "Linux" or "iOS" or "Other";

    private static bool IsHash(string? value)
        => value?.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

public sealed record PlayerDeviceStatus(string DeviceCode, string Platform, string Status, string RequestedAtUtc,
    string SessionExpiresAtUtc, string AccessId);
public sealed record DeviceAccessReview(string? Status, string? ExpectedStatus, string? Reason);
public sealed record DesktopDevicePolicy(bool Enabled, string? UpdatedAtUtc, string? UpdatedBy);
public sealed record DesktopDevicePolicyUpdate(bool? Enabled);
public sealed record AdminDeviceAccess(string Id, string PlayerId, string Callsign, string Email, string DeviceCode,
    string Platform, string Status, string RequestedAtUtc, string LastSeenAtUtc,
    string? ReviewedAtUtc, string? ReviewedBy, string? ReviewReason, bool EmailCurrent);

public sealed partial class GameRepository
{
    private const string DesktopAutoReviewer = "DesktopAutoApproval";

    public async Task<DesktopDevicePolicy> GetDesktopDevicePolicyAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        return await ReadDesktopDevicePolicyAsync(conn, null, ct);
    }

    private async Task<DesktopDevicePolicy> ReadDesktopDevicePolicyAsync(DbConnection conn, DbTransaction? tx, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT DesktopAutoApproval, UpdatedAtUtc, UpdatedBy FROM {_db.T("player_access_policy")} WHERE Id = 1;";
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return new(false, null, null);
        return new(Convert.ToBoolean(row.GetValue(0)), row.IsDBNull(1) ? null : row.GetString(1),
            row.IsDBNull(2) ? null : row.GetString(2));
    }

    public async Task<DesktopDevicePolicy> UpdateDesktopDevicePolicyAsync(
        bool enabled, string admin, string ipAddress, CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            UPDATE {_db.T("player_access_policy")} SET DesktopAutoApproval = @enabled, UpdatedAtUtc = @now, UpdatedBy = @admin
            WHERE Id = 1 AND DesktopAutoApproval <> @enabled;
            """;
        P(cmd, "@enabled", enabled ? 1 : 0);
        P(cmd, "@now", DateTime.UtcNow.ToString("O"));
        P(cmd, "@admin", admin);
        if (await cmd.ExecuteNonQueryAsync(ct) == 1)
        {
            string message = enabled ? "Bật duyệt tự động cho desktop" : "Tắt duyệt tự động cho desktop";
            await WriteAdminAuditAsync(conn, tx, admin, "UpdateDesktopAutoApproval", "PlayerAccessPolicy",
                "desktop", message, true, message, new { enabled }, ipAddress, ct);
        }
        var policy = await ReadDesktopDevicePolicyAsync(conn, tx, ct);
        await tx.CommitAsync(ct);
        return policy;
    }

    private async Task<bool> TryAutoApproveDesktopAsync(DbConnection conn, DbTransaction tx,
        string playerId, string email, string sessionHash, string nowUtc, CancellationToken ct)
    {
        string devices = _db.T("player_devices");
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            UPDATE {devices}
            SET Status = 'Approved', ReviewedAtUtc = @now, ReviewedBy = @reviewer, ReviewReason = @reason
            WHERE PlayerId = @pid AND SessionHash = @session AND Email = @email AND SessionExpiresAtUtc > @now
                AND Platform IN ('Windows', 'macOS', 'Linux') AND Status = 'Pending'
                AND EXISTS (SELECT 1 FROM {_db.T("player_access_policy")} WHERE Id = 1 AND DesktopAutoApproval = 1)
                AND EXISTS (SELECT 1 FROM {_db.T("player_google")} g WHERE g.PlayerId = @pid
                    AND LOWER(g.Email) = @email AND g.EmailVerified = 1 AND g.GoogleSubject NOT LIKE 'emailotp:%')
                AND NOT EXISTS (
                    SELECT 1 FROM {devices} history
                    WHERE history.PlayerId = @pid AND history.Platform IN ('Windows', 'macOS', 'Linux')
                        AND history.Status IN ('Rejected', 'Revoked')
                )
                AND NOT EXISTS (
                    SELECT 1 FROM {devices} currentDevice JOIN {devices} other ON other.DeviceCode = currentDevice.DeviceCode
                    WHERE currentDevice.SessionHash = @session AND other.PlayerId <> @pid
                );
            """;
        const string reason = "Google đã xác minh email. Thiết bị riêng và tài khoản không có lịch sử bị chặn trên desktop.";
        P(cmd, "@pid", playerId);
        P(cmd, "@session", sessionHash);
        P(cmd, "@email", email.Trim().ToLowerInvariant());
        P(cmd, "@now", nowUtc);
        P(cmd, "@reviewer", DesktopAutoReviewer);
        P(cmd, "@reason", reason);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    private async Task RegisterDeviceSessionAsync(DbConnection conn, DbTransaction tx, string playerId,
        string email, PlayerDeviceRegistration device, string token, string nowUtc, string expiresUtc, CancellationToken ct)
    {
        string emailKey = email.Trim().ToLowerInvariant();
        string proofHash = AdminAuthService.Sha256Hex(device.DeviceProof!);
        string sessionHash = AdminAuthService.Sha256Hex(token + "." + device.DeviceProof);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"UPDATE {_db.T("player_devices")}
            SET SessionExpiresAtUtc = @now WHERE PlayerId = @pid AND Email <> @email AND SessionExpiresAtUtc > @now;";
        P(cmd, "@now", nowUtc);
        P(cmd, "@pid", playerId);
        P(cmd, "@email", emailKey);
        await cmd.ExecuteNonQueryAsync(ct);

        cmd.CommandText = $@"
            UPDATE {_db.T("player_devices")}{SqlWriteLock}
            SET SessionHash = @session, SessionExpiresAtUtc = @expires, LastSeenAtUtc = @now
            WHERE PlayerId = @pid AND DeviceCode = @code AND ProofHash = @proof AND Email = @email;";
        P(cmd, "@session", sessionHash);
        P(cmd, "@expires", expiresUtc);
        P(cmd, "@code", device.DeviceCode!);
        P(cmd, "@proof", proofHash);
        if (await cmd.ExecuteNonQueryAsync(ct) > 0) return;

        cmd.CommandText = $@"INSERT INTO {_db.T("player_devices")}
            (DeviceAccessId, PlayerId, DeviceCode, ProofHash, Platform, Email, Status,
             RequestedAtUtc, LastSeenAtUtc, SessionHash, SessionExpiresAtUtc)
            VALUES (@id, @pid, @code, @proof, @platform, @email, 'Pending', @now, @now, @session, @expires);";
        P(cmd, "@id", "dev_" + Guid.NewGuid().ToString("N"));
        P(cmd, "@platform", device.Platform!);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<PlayerDeviceStatus?> ReadDeviceSessionAsync(
        DbConnection conn, DbTransaction? tx, string tokenHash, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"SELECT d.DeviceCode, d.Platform, d.Status, d.RequestedAtUtc, d.SessionExpiresAtUtc, d.DeviceAccessId
            FROM {_db.T("player_devices")} d JOIN {_db.T("player_google")} g ON g.PlayerId = d.PlayerId
            WHERE d.SessionHash = @hash AND d.Email = LOWER(g.Email) AND g.EmailVerified = 1 AND d.SessionExpiresAtUtc > @now;";
        P(cmd, "@hash", tokenHash);
        P(cmd, "@now", DateTime.UtcNow.ToString("O"));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct)
            ? new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)) : null;
    }

    public async Task<IReadOnlyList<AdminDeviceAccess>> ListDeviceAccessAsync(
        string? query, string? status, string? playerId, CancellationToken ct, int page = 1)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        string search = (query ?? "").Trim();
        if (search.Length > 320) search = search[..320];
        int offset = (page - 1) * 50;
        string paging = _db.Options.Provider == DatabaseProviderKind.SqlServer
            ? "OFFSET @offset ROWS FETCH NEXT 51 ROWS ONLY" : "LIMIT 51 OFFSET @offset";
        cmd.CommandText = $@"SELECT d.DeviceAccessId, d.PlayerId, p.Callsign, d.Email, d.DeviceCode,
            d.Platform, d.Status, d.RequestedAtUtc, d.LastSeenAtUtc, d.ReviewedAtUtc, d.ReviewedBy, d.ReviewReason,
            CASE WHEN d.Email = LOWER(g.Email) AND g.EmailVerified = 1 THEN 1 ELSE 0 END
            FROM {_db.T("player_devices")} d
            JOIN {_db.T("players")} p ON p.PlayerId = d.PlayerId
            JOIN {_db.T("player_google")} g ON g.PlayerId = d.PlayerId
            WHERE (@status = '' OR d.Status = @status) AND (@pid = '' OR d.PlayerId = @pid)
            AND (@q = '' OR d.DeviceCode LIKE @pattern OR d.Email LIKE @pattern OR p.Callsign LIKE @pattern
                OR d.DeviceAccessId LIKE @pattern OR d.PlayerId LIKE @pattern)
            ORDER BY CASE WHEN d.Status = 'Pending' THEN 0 ELSE 1 END, d.RequestedAtUtc DESC, d.DeviceAccessId {paging};";
        P(cmd, "@status", status ?? "");
        P(cmd, "@pid", playerId ?? "");
        P(cmd, "@q", search);
        P(cmd, "@pattern", $"%{search}%");
        P(cmd, "@offset", offset);
        var rows = new List<AdminDeviceAccess>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            rows.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(11) ? null : r.GetString(11), Convert.ToInt32(r.GetValue(12)) == 1));
        return rows;
    }

    public async Task<(bool Ok, string Message)> ReviewDeviceAccessAsync(
        string id, DeviceAccessReview review, string admin, string ipAddress, CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"UPDATE {_db.T("player_devices")}
            SET Status = @status, ReviewedAtUtc = @now, ReviewedBy = @admin, ReviewReason = @reason,
                SessionHash = CASE WHEN @status = 'Revoked' THEN @revokedHash ELSE SessionHash END
            WHERE DeviceAccessId = @id AND Status = @expected
            AND (@status <> 'Approved' OR @id IN (
                SELECT d.DeviceAccessId FROM {_db.T("player_devices")} d
                JOIN {_db.T("player_google")} g ON g.PlayerId = d.PlayerId
                WHERE g.EmailVerified = 1 AND d.Email = LOWER(g.Email) AND d.DeviceAccessId = @id
            ));";
        P(cmd, "@id", id);
        P(cmd, "@status", review.Status!);
        P(cmd, "@expected", review.ExpectedStatus!);
        P(cmd, "@admin", admin);
        P(cmd, "@reason", review.Reason!.Trim());
        P(cmd, "@now", DateTime.UtcNow.ToString("O"));
        P(cmd, "@revokedHash", Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
        bool ok = await cmd.ExecuteNonQueryAsync(ct) == 1;
        string message = ok ? "Đã cập nhật quyền thiết bị." : "Yêu cầu đã thay đổi hoặc email không còn khớp. Hãy tải lại danh sách.";
        await WriteAdminAuditAsync(conn, tx, admin, "ReviewDeviceAccess", "PlayerDevice", id, review.Reason!, ok,
            message, new { review.ExpectedStatus, review.Status }, ipAddress, ct);
        await tx.CommitAsync(ct);
        return (ok, message);
    }

    private async Task TouchDeviceSessionAsync(DbConnection conn, DbTransaction? tx, string token, string now, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"UPDATE {_db.T("player_devices")} SET LastSeenAtUtc = @now
            WHERE SessionHash = @hash AND LastSeenAtUtc < @before;";
        P(cmd, "@now", now);
        P(cmd, "@before", DateTime.UtcNow.AddMinutes(-1).ToString("O"));
        P(cmd, "@hash", AdminAuthService.Sha256Hex(token));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
