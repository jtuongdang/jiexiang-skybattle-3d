using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SkyBattle3D.Api.Models;
using SkyBattle3D.Api.Services;

namespace SkyBattle3D.Api.Data;

public sealed record GoogleProfileDto(string Email, bool EmailVerified, string GoogleName,
    string LastSignInAtUtc, string? LastCallsignAtUtc, string? NextCallsignChangeAtUtc, string AuthProvider = "Google");
public sealed record SignedInPilotDto(PlayerProfileDto Player, GoogleProfileDto Google, string SessionExpiresAtUtc,
    PlayerDeviceStatus? Device = null)
{
    public bool NeedsCallsign => string.IsNullOrWhiteSpace(Player.Callsign);
}
public sealed record PilotLoginResult(string PlayerToken, SignedInPilotDto Profile);
public sealed record CallsignUpdate(string? Callsign);

public sealed partial class GameRepository
{
    private const int CallsignCooldownDays = 7;

    public Task<PilotLoginResult> SignInGooglePlayerAsync(GoogleIdentity identity, PlayerDeviceRegistration device, CancellationToken ct)
        => SignInIdentityAsync(identity,device,false,ct);

    public Task<PilotLoginResult> SignInEmailPlayerAsync(string verifiedEmail,PlayerDeviceRegistration device,CancellationToken ct)
        => SignInIdentityAsync(new GoogleIdentity("emailotp:"+AdminAuthService.Sha256Hex(verifiedEmail),verifiedEmail,true,"Phi công SkyBattle"),device,true,ct);

    private async Task<PilotLoginResult> SignInIdentityAsync(
        GoogleIdentity identity,PlayerDeviceRegistration device,bool emailLogin,CancellationToken ct)
    {
        DateTime now = DateTime.UtcNow;
        string nowUtc = now.ToString("O");
        string expiresUtc = now.AddDays(30).ToString("O");
        string token = "pdt_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        string? playerId;
        await using (DbCommand find = conn.CreateCommand())
        {
            find.Transaction = tx;
            string updateLock = SqlWriteLock;
            find.CommandText = emailLogin
                ? $"SELECT PlayerId FROM {_db.T("player_google")}{updateLock} WHERE LOWER(Email) = @email AND EmailVerified = 1;"
                : $"SELECT PlayerId FROM {_db.T("player_google")}{updateLock} WHERE GoogleSubject = @subject OR (GoogleSubject LIKE 'emailotp:%' AND LOWER(Email) = @email AND EmailVerified = 1);";
            P(find,"@email",identity.Email.Trim().ToLowerInvariant());
            P(find, "@subject", identity.Subject);
            await using var found=await find.ExecuteReaderAsync(ct);
            playerId=await found.ReadAsync(ct)?found.GetString(0):null;
            if(await found.ReadAsync(ct)) throw new InvalidOperationException("Account identity requires review.");
        }

        bool isNew = playerId == null;
        playerId ??= "plt_" + Guid.NewGuid().ToString("N")[..16];
        await using (DbCommand player = conn.CreateCommand())
        {
            player.Transaction = tx;
            player.CommandText = isNew
                ? $@"INSERT INTO {_db.T("players")} (PlayerId, TokenHash, Callsign, CoinBalance, SelectedAircraftCode, CreatedAtUtc, UpdatedAtUtc, LastSeenAtUtc)
                    VALUES (@id, @hash, @initialCallsign, 0, 'falcon_x', @now, @now, @now);"
                : $@"UPDATE {_db.T("players")} SET TokenHash = @hash, Callsign = CASE WHEN Callsign = '' AND @initialCallsign <> '' THEN @initialCallsign ELSE Callsign END, UpdatedAtUtc = @now, LastSeenAtUtc = @now WHERE PlayerId = @id;";
            P(player, "@initialCallsign", emailLogin?"Pilot-"+playerId[^6..]:"");
            P(player, "@id", playerId);
            P(player, "@hash", AdminAuthService.Sha256Hex(NewPlayerToken()));
            P(player, "@now", nowUtc);
            await player.ExecuteNonQueryAsync(ct);
        }

        await using (DbCommand google = conn.CreateCommand())
        {
            google.Transaction = tx;
            google.CommandText = isNew
                ? $@"INSERT INTO {_db.T("player_google")}
                    (PlayerId, GoogleSubject, Email, EmailVerified, GoogleName, LastSignInAtUtc, SessionExpiresAtUtc)
                    VALUES (@id, @subject, @email, @verified, @name, @now, @expires);"
                : $@"UPDATE {_db.T("player_google")}
                    SET Email = @email, EmailVerified = @verified,
                        GoogleSubject = CASE WHEN @emailLogin = 1 THEN GoogleSubject ELSE @subject END,
                        GoogleName = CASE WHEN @emailLogin = 1 THEN GoogleName ELSE @name END,
                        LastSignInAtUtc = @now, SessionExpiresAtUtc = @expires
                    WHERE PlayerId = @id;";
            P(google, "@id", playerId);
            P(google, "@subject", identity.Subject);
            P(google,"@emailLogin",emailLogin?1:0);
            P(google, "@email", identity.Email);
            P(google, "@verified", identity.EmailVerified ? 1 : 0);
            P(google, "@name", identity.Name);
            P(google, "@now", nowUtc);
            P(google, "@expires", expiresUtc);
            await google.ExecuteNonQueryAsync(ct);
        }

        if (isNew) await EnsureFreeAircraftOwnedInternalAsync(conn, tx, playerId, nowUtc, ct);
        await RegisterDeviceSessionAsync(conn, tx, playerId, identity.Email, device, token, nowUtc, expiresUtc, ct);
        if(emailLogin)
        {
            await using var approve=conn.CreateCommand(); approve.Transaction=tx;
            approve.CommandText=$@"UPDATE {_db.T("player_devices")}
                SET Status='Approved', ReviewedAtUtc=@now, ReviewedBy='Email OTP', ReviewReason='Mailbox verified by single-use code'
                WHERE PlayerId=@pid AND DeviceCode=@code AND ProofHash=@proof AND Email=@email AND Status='Pending';";
            P(approve,"@now",nowUtc);P(approve,"@pid",playerId);P(approve,"@code",device.DeviceCode!);
            P(approve,"@proof",AdminAuthService.Sha256Hex(device.DeviceProof!));P(approve,"@email",identity.Email.ToLowerInvariant());
            await approve.ExecuteNonQueryAsync(ct);
        }
        else if (identity.EmailVerified && device.Platform is ("Windows" or "macOS" or "Linux"))
        {
            await TryAutoApproveDesktopAsync(conn, tx, playerId, identity.Email,
                AdminAuthService.Sha256Hex(token + "." + device.DeviceProof), nowUtc, ct);
        }
        var profile = await ReadSignedInPilotAsync(conn, tx, playerId, ct, token + "." + device.DeviceProof);
        await tx.CommitAsync(ct);
        return new PilotLoginResult(token, profile!);
    }

    public async Task<SignedInPilotDto?> GetSignedInPilotAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        var player = await ReadPlayerByTokenInternalAsync(conn, null, token, ct, allowUnnamed: true, allowDeviceReview: true);
        if (player == null) return null;
        string nowUtc = DateTime.UtcNow.ToString("O");
        await TouchDeviceSessionAsync(conn, null, token, nowUtc, ct);
        var profile = await ReadSignedInPilotAsync(conn, null, player.PlayerId, ct, token);
        if (profile is { Device.Status: "Pending", Device.Platform: "Windows" or "macOS" or "Linux",
                Google.EmailVerified: true, Google.AuthProvider: "Google" } &&
            (await ReadDesktopDevicePolicyAsync(conn, null, ct)).Enabled)
        {
            await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            bool approved = await TryAutoApproveDesktopAsync(conn, tx, player.PlayerId, profile.Google.Email,
                AdminAuthService.Sha256Hex(token), nowUtc, ct);
            await tx.CommitAsync(ct);
            if (approved) profile = await ReadSignedInPilotAsync(conn, null, player.PlayerId, ct, token);
        }
        return profile?.Device == null ? null : profile;
    }

    public async Task RevokeGoogleSessionAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbCommand cmd = conn.CreateCommand();
        cmd.CommandText = $@"UPDATE {_db.T("player_devices")} SET SessionHash = @replacement WHERE SessionHash = @hash;";
        P(cmd, "@replacement", AdminAuthService.Sha256Hex(NewPlayerToken()));
        P(cmd, "@hash", AdminAuthService.Sha256Hex(token));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> DeletePlayerAccountAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var player = await ReadPlayerByTokenInternalAsync(conn, tx, token, ct, allowUnnamed: true,
            lockGoogle: true, allowDeviceReview: true);
        if (player == null) return false;

        await using DbCommand audit = conn.CreateCommand();
        audit.Transaction = tx;
        audit.CommandText = $"""
            DELETE FROM {_db.T("admin_audit_logs")}
            WHERE TargetId = @playerId OR
              (TargetType = 'PlayerDevice' AND TargetId IN (
                SELECT DeviceAccessId FROM {_db.T("player_devices")} WHERE PlayerId = @playerId));
            """;
        P(audit, "@playerId", player.PlayerId);
        await audit.ExecuteNonQueryAsync(ct);

        // The public match summary can remain. Remove rows that identify this player.
        foreach (string table in new[] { "player_devices", "player_callsign_changes", "player_google",
                     "player_aircraft_ownership", "coin_transactions", "match_players", "players" })
        {
            await using DbCommand command = conn.CreateCommand();
            command.Transaction = tx;
            command.CommandText = $"DELETE FROM {_db.T(table)} WHERE PlayerId = @playerId;";
            P(command, "@playerId", player.PlayerId);
            await command.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<(int Status, string Message, SignedInPilotDto? Profile)> UpdatePilotCallsignAsync(
        string? token, string? requested, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return (401, "Hãy đăng nhập Google.", null);
        string callsign = (requested ?? "").Trim().Normalize(NormalizationForm.FormC);
        if (callsign.Length is < 3 or > 18 || !callsign.Any(char.IsLetterOrDigit) ||
            !callsign.All(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-'))
            return (400, "Tên phi công cần từ 3 đến 18 ký tự, gồm chữ, số, dấu cách, gạch ngang hoặc gạch dưới.", null);

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var player = await ReadPlayerByTokenInternalAsync(conn, tx, token, ct, allowUnnamed: true, lockGoogle: true);
        if (player == null) return (401, "Phiên đăng nhập đã hết hạn.", null);
        var profile = await ReadSignedInPilotAsync(conn, tx, player.PlayerId, ct, token);
        if (profile == null) return (401, "Hãy đăng nhập Google.", null);
        if (player.Callsign == callsign)
        {
            await tx.CommitAsync(ct);
            return (200, "Tên phi công hiện tại giữ nguyên.", profile);
        }

        DateTime now = DateTime.UtcNow;
        if (profile.Google.NextCallsignChangeAtUtc is { } next &&
            DateTime.Parse(next, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) > now)
            return (409, "Bạn có thể đổi tên phi công sau khi đủ 7 ngày kể từ lần đặt tên gần nhất.", profile);

        string nowUtc = now.ToString("O");
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            UPDATE {_db.T("player_google")} SET LastCallsignAtUtc = @now WHERE PlayerId = @pid;
            UPDATE {_db.T("players")} SET Callsign = @name, UpdatedAtUtc = @now WHERE PlayerId = @pid;
            INSERT INTO {_db.T("player_callsign_changes")} (ChangeId, PlayerId, PreviousCallsign, Callsign, ChangedAtUtc)
            VALUES (@change, @pid, @previous, @name, @now);";
        P(cmd, "@pid", player.PlayerId);
        P(cmd, "@name", callsign);
        P(cmd, "@previous", profile.NeedsCallsign ? DBNull.Value : player.Callsign);
        P(cmd, "@change", Guid.NewGuid().ToString("N"));
        P(cmd, "@now", nowUtc);
        await cmd.ExecuteNonQueryAsync(ct);
        var updated = await ReadSignedInPilotAsync(conn, tx, player.PlayerId, ct, token);
        await tx.CommitAsync(ct);
        return (200, "Đã lưu tên phi công.", updated);
    }

    private async Task<SignedInPilotDto?> ReadSignedInPilotAsync(
        DbConnection conn, DbTransaction? tx, string playerId, CancellationToken ct, string? token = null)
    {
        var player = await ReadPlayerByIdInternalAsync(conn, tx, playerId, ct);
        if (player == null) return null;
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"SELECT Email, EmailVerified, GoogleName, LastSignInAtUtc, LastCallsignAtUtc, SessionExpiresAtUtc, GoogleSubject
            FROM {_db.T("player_google")} WHERE PlayerId = @id;";
        P(cmd, "@id", playerId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        string? lastChange = reader.IsDBNull(4) ? null : reader.GetString(4);
        string? nextChange = lastChange == null ? null
            : DateTime.Parse(lastChange, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                .AddDays(CallsignCooldownDays).ToString("O");
        var google = new GoogleProfileDto(reader.GetString(0), Convert.ToBoolean(reader.GetValue(1)),
            reader.GetString(2), reader.GetString(3), lastChange, nextChange,reader.GetString(6).StartsWith("emailotp:")?"EmailOtp":"Google");
        string expiry = reader.GetString(5);
        await reader.CloseAsync();
        var device = token != null ? await ReadDeviceSessionAsync(conn, tx, AdminAuthService.Sha256Hex(token), ct) : null;
        return new SignedInPilotDto(player, google, device?.SessionExpiresAtUtc ?? expiry, device);
    }

    private async Task<IReadOnlyList<object>> ReadCallsignHistoryAsync(DbConnection conn, string playerId, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = SelectTopSql(20, $@"PreviousCallsign, Callsign, ChangedAtUtc FROM {_db.T("player_callsign_changes")}
            WHERE PlayerId = @id ORDER BY ChangedAtUtc DESC");
        P(cmd, "@id", playerId);
        var history = new List<object>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            history.Add(new { previousCallsign = reader.IsDBNull(0) ? null : reader.GetString(0),
                callsign = reader.GetString(1), changedAtUtc = reader.GetString(2) });
        return history;
    }

    private string SqlWriteLock => _db.Options.Provider == DatabaseProviderKind.SqlServer ? " WITH (UPDLOCK, HOLDLOCK)" : "";
    private static string NewPlayerToken() => "pltk_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
}
