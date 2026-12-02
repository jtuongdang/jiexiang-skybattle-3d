using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using SkyBattle3D.Api.Models;
using SkyBattle3D.Combat;
using SkyBattle3D.Api.Services;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Data;

public sealed partial class GameRepository
{
    private readonly DbConnectionFactory _db;
    private readonly PlayerAuthSettings _playerAuth;

    public GameRepository(DbConnectionFactory db, PlayerAuthSettings playerAuth)
    {
        _db = db;
        _playerAuth = playerAuth;
    }

    private static void P(DbCommand cmd, string name, object value) => DatabaseMigrator.AddParam(cmd, name, value);

    private string SelectTopSql(int limit, string columnsAndFromWhereOrder)
    {
        return _db.Options.Provider == DatabaseProviderKind.SqlServer
            ? $"SELECT TOP ({limit}) {columnsAndFromWhereOrder};"
            : $"SELECT {columnsAndFromWhereOrder} LIMIT {limit};";
    }

    // =========================================================================
    // 1. PLAYER ACCOUNTS & HANGAR STATE
    // =========================================================================

    public async Task<bool> IsValidPlayerTokenAsync(string rawToken, CancellationToken ct = default)
    {
        return await GetPlayerByTokenAsync(rawToken, ct) != null;
    }

    public async Task<PlayerProfileDto?> GetPlayerByTokenAsync(string? rawToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        return await ReadPlayerByTokenInternalAsync(conn, null, rawToken, ct);
    }

    private async Task<PlayerProfileDto?> ReadPlayerByTokenInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        string rawToken,
        CancellationToken ct,
        bool allowUnnamed = false,
        bool lockGoogle = false,
        bool tokenAlreadyHashed = false,
        bool allowDeviceReview = false)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        string writeLock = lockGoogle ? SqlWriteLock : "";
        cmd.CommandText = $@"
            SELECT p.PlayerId, p.Callsign, p.CoinBalance, p.SelectedAircraftCode, p.CreatedAtUtc, p.LastSeenAtUtc, p.DiamondBalance
            FROM {_db.T("players")} p
            LEFT JOIN {_db.T("player_google")} g{writeLock} ON g.PlayerId = p.PlayerId
            LEFT JOIN {_db.T("player_devices")} d ON d.PlayerId = p.PlayerId AND d.SessionHash = @th
            WHERE (p.TokenHash = @th AND g.PlayerId IS NULL AND @legacy = 1)
                OR (d.SessionExpiresAtUtc > @now AND d.Email = LOWER(g.Email) AND g.EmailVerified = 1
                    AND (d.Status = 'Approved' OR @review = 1)
                    AND (p.Callsign <> '' OR @unnamed = 1));";
        P(cmd, "@th", tokenAlreadyHashed ? rawToken : AdminAuthService.Sha256Hex(rawToken));
        P(cmd, "@now", DateTime.UtcNow.ToString("O"));
        P(cmd, "@legacy", _playerAuth.AllowLegacySessions ? 1 : 0);
        P(cmd, "@unnamed", allowUnnamed ? 1 : 0);
        P(cmd, "@review", allowDeviceReview ? 1 : 0);
        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new PlayerProfileDto(
            r.GetString(0),
            r.GetString(1),
            r.GetInt32(2),
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetInt32(6));
    }

    public async Task<PlayerSessionResponse?> CreateOrSyncPlayerSessionAsync(
        string? existingToken,
        string? requestedCallsign,
        CancellationToken ct = default)
    {
        string safeCallsign = SanitizeCallsign(requestedCallsign);
        string nowUtc = DateTime.UtcNow.ToString("O");

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        PlayerProfileDto? existing = !string.IsNullOrWhiteSpace(existingToken)
            ? await ReadPlayerByTokenInternalAsync(conn, tx, existingToken!, ct)
            : null;

        string playerId;
        string? issuedToken = null;
        int balance;
        string selectedCode;

        if (existing == null)
        {
            if (!_playerAuth.AllowLegacySessions || !string.IsNullOrWhiteSpace(existingToken)) return null;
            playerId = "plt_" + Guid.NewGuid().ToString("N")[..16];
            issuedToken = "pltk_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
            balance = 0;
            selectedCode = "falcon_x";

            await using (DbCommand ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = $@"
                    INSERT INTO {_db.T("players")} (
                        PlayerId, TokenHash, Callsign, CoinBalance, SelectedAircraftCode, CreatedAtUtc, UpdatedAtUtc, LastSeenAtUtc
                    ) VALUES (
                        @pid, @th, @cs, 0, 'falcon_x', @now, @now, @now
                    );";
                P(ins, "@pid", playerId);
                P(ins, "@th", AdminAuthService.Sha256Hex(issuedToken));
                P(ins, "@cs", safeCallsign);
                P(ins, "@now", nowUtc);
                await ins.ExecuteNonQueryAsync(ct);
            }

            // Grant starter free aircraft falcon_x
            await EnsureFreeAircraftOwnedInternalAsync(conn, tx, playerId, nowUtc, ct);
        }
        else
        {
            playerId = existing.PlayerId;
            balance = existing.CoinBalance;
            selectedCode = existing.SelectedAircraftCode;
            bool isGoogle = await ReadSignedInPilotAsync(conn, tx, playerId, ct) != null;
            string updatedCallsign = isGoogle || string.IsNullOrWhiteSpace(requestedCallsign) ? existing.Callsign : safeCallsign;

            await EnsureFreeAircraftOwnedInternalAsync(conn, tx, playerId, nowUtc, ct);
            var ownedSet = await GetOwnedAircraftSetInternalAsync(conn, tx, playerId, ct);
            if (!ownedSet.Contains(selectedCode))
            {
                selectedCode = "falcon_x";
            }

            await using DbCommand upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = $@"
                UPDATE {_db.T("players")}
                SET Callsign = @cs, SelectedAircraftCode = @sel, LastSeenAtUtc = @now, UpdatedAtUtc = @now
                WHERE PlayerId = @pid;";
            P(upd, "@cs", updatedCallsign);
            P(upd, "@sel", selectedCode);
            P(upd, "@now", nowUtc);
            P(upd, "@pid", playerId);
            await upd.ExecuteNonQueryAsync(ct);
            if (isGoogle) await TouchDeviceSessionAsync(conn, tx, existingToken!, nowUtc, ct);
            safeCallsign = updatedCallsign;
        }

        var ownedCodes = (await GetOwnedAircraftSetInternalAsync(conn, tx, playerId, ct)).OrderBy(x => x).ToArray();
        int activeVer = await GetActivePublishedVersionNumberInternalAsync(conn, tx, ct);
        await tx.CommitAsync(ct);

        return new PlayerSessionResponse(
            playerId,
            issuedToken,
            safeCallsign,
            balance,
            selectedCode,
            activeVer,
            ownedCodes,
            existing?.DiamondBalance ?? 0);
    }

    private async Task EnsureFreeAircraftOwnedInternalAsync(
        DbConnection conn,
        DbTransaction tx,
        string playerId,
        string nowUtc,
        CancellationToken ct)
    {
        var freeCodes = new List<string> { "falcon_x" };
        await using (DbCommand freeCmd = conn.CreateCommand())
        {
            freeCmd.Transaction = tx;
            freeCmd.CommandText = $"SELECT AircraftCode FROM {_db.T("aircraft_catalog")} WHERE AcquisitionMode = 'Free';";
            await using DbDataReader r = await freeCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                string code = r.GetString(0);
                if (!freeCodes.Contains(code)) freeCodes.Add(code);
            }
        }

        foreach (string code in freeCodes)
        {
            await using DbCommand check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = $"SELECT COUNT(1) FROM {_db.T("player_aircraft_ownership")} WHERE PlayerId = @pid AND AircraftCode = @code;";
            P(check, "@pid", playerId);
            P(check, "@code", code);
            if (Convert.ToInt32(await check.ExecuteScalarAsync(ct)) == 0)
            {
                await using DbCommand ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = $@"
                    INSERT INTO {_db.T("player_aircraft_ownership")} (
                        PlayerId, AircraftCode, Source, GrantedBy, Reason, AcquiredAtUtc, IsRevoked
                    ) VALUES (
                        @pid, @code, 'DefaultFree', 'system', 'Máy bay miễn phí mặc định', @now, 0
                    );";
                P(ins, "@pid", playerId);
                P(ins, "@code", code);
                P(ins, "@now", nowUtc);
                await ins.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private async Task<HashSet<string>> GetOwnedAircraftSetInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        string playerId,
        CancellationToken ct)
    {
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "falcon_x" };

        await using (DbCommand freeCmd = conn.CreateCommand())
        {
            freeCmd.Transaction = tx;
            freeCmd.CommandText = $"SELECT AircraftCode FROM {_db.T("aircraft_catalog")} WHERE AcquisitionMode = 'Free';";
            await using DbDataReader r = await freeCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) owned.Add(r.GetString(0));
        }

        await using (DbCommand ownCmd = conn.CreateCommand())
        {
            ownCmd.Transaction = tx;
            ownCmd.CommandText = $@"
                SELECT AircraftCode FROM {_db.T("player_aircraft_ownership")}
                WHERE PlayerId = @pid AND IsRevoked = 0;";
            P(ownCmd, "@pid", playerId);
            await using DbDataReader r = await ownCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) owned.Add(r.GetString(0));
        }
        return owned;
    }

    public async Task<HangarStateResponse?> GetHangarStateAsync(string rawToken, CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        PlayerProfileDto? player = await ReadPlayerByTokenInternalAsync(conn, tx, rawToken, ct);
        if (player == null) return null;

        string nowUtc = DateTime.UtcNow.ToString("O");
        await EnsureFreeAircraftOwnedInternalAsync(conn, tx, player.PlayerId, nowUtc, ct);
        HashSet<string> owned = await GetOwnedAircraftSetInternalAsync(conn, tx, player.PlayerId, ct);

        bool fallbackApplied = false;
        string? revokedPrev = null;
        if (!owned.Contains(player.SelectedAircraftCode))
        {
            revokedPrev = player.SelectedAircraftCode;
            fallbackApplied = true;
            player = player with { SelectedAircraftCode = "falcon_x" };

            await using DbCommand upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = $"UPDATE {_db.T("players")} SET SelectedAircraftCode = 'falcon_x', UpdatedAtUtc = @now WHERE PlayerId = @pid;";
            P(upd, "@now", nowUtc);
            P(upd, "@pid", player.PlayerId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        int activeVer = await GetActivePublishedVersionNumberInternalAsync(conn, tx, ct);
        var catalog = await ReadCatalogInternalAsync(conn, tx, ct);
        var statsByCode = (await ReadStatsItemsInternalAsync(conn, tx, activeVer, ct))
            .ToDictionary(s => s.AircraftCode, StringComparer.OrdinalIgnoreCase);

        await tx.CommitAsync(ct);

        var hangarAircraft = catalog
            .OrderBy(c => c.ClassId)
            .Select(c => new HangarAircraftDto(
                c.AircraftCode,
                c.ClassId,
                c.DisplayName,
                c.RoleSubtitle,
                c.AccentHex,
                c.AcquisitionMode,
                c.CoinPrice,
                owned.Contains(c.AircraftCode),
                c.SpeedRating,
                c.FirepowerRating,
                c.DefenseRating,
                c.AgilityRating,
                statsByCode[c.AircraftCode],
                c.DiamondPrice))
            .ToArray();

        return new HangarStateResponse(player, fallbackApplied, revokedPrev, activeVer, hangarAircraft);
    }

    public async Task<(bool Ok, string Message)> SelectAircraftAsync(string rawToken, string aircraftCode, CancellationToken ct = default)
    {
        string normalized = (aircraftCode ?? string.Empty).Trim().ToLowerInvariant();
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        PlayerProfileDto? player = await ReadPlayerByTokenInternalAsync(conn, tx, rawToken, ct);
        if (player == null) return (false, "Phiên người chơi không hợp lệ.");

        var owned = await GetOwnedAircraftSetInternalAsync(conn, tx, player.PlayerId, ct);
        if (!owned.Contains(normalized))
        {
            await using DbCommand fb = conn.CreateCommand();
            fb.Transaction = tx;
            fb.CommandText = $"UPDATE {_db.T("players")} SET SelectedAircraftCode = 'falcon_x', UpdatedAtUtc = @now WHERE PlayerId = @pid;";
            P(fb, "@now", DateTime.UtcNow.ToString("O"));
            P(fb, "@pid", player.PlayerId);
            await fb.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return (false, "Máy bay này chưa mở khóa hoặc đã bị thu hồi. Hangar đã chuyển về Falcon X.");
        }

        await using DbCommand upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = $"UPDATE {_db.T("players")} SET SelectedAircraftCode = @code, UpdatedAtUtc = @now WHERE PlayerId = @pid;";
        P(upd, "@code", normalized);
        P(upd, "@now", DateTime.UtcNow.ToString("O"));
        P(upd, "@pid", player.PlayerId);
        await upd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return (true, "Đã lưu lựa chọn máy bay.");
    }

    public async Task<UnlockAircraftResponse> UnlockAircraftAsync(
        string rawToken,
        string aircraftCode,
        string idempotencyKey,
        CancellationToken ct = default,
        int? expectedCoinPrice = null)
    {
        string code = (aircraftCode ?? string.Empty).Trim().ToLowerInvariant();
        string idemRaw = (idempotencyKey ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(idemRaw) || idemRaw.Length > 96)
        {
            return new UnlockAircraftResponse(false, false, "Thiếu mã máy bay hoặc khóa chống gửi trùng (idempotencyKey).", code, 0, null);
        }

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        PlayerProfileDto? player = await ReadPlayerByTokenInternalAsync(conn, tx, rawToken, ct);
        if (player == null)
        {
            return new UnlockAircraftResponse(false, false, "Tài khoản không hợp lệ.", code, 0, null);
        }

        string scopedIdemKey = $"unlock:{player.PlayerId}:{idemRaw}";

        // 1. Check idempotency key first (safe replay on network retry or double click!)
        await using (DbCommand idemCmd = conn.CreateCommand())
        {
            idemCmd.Transaction = tx;
            idemCmd.CommandText = $@"
                SELECT TransactionId, ReferenceId
                FROM {_db.T("coin_transactions")}
                WHERE IdempotencyKey = @idem AND PlayerId = @pid;";
            P(idemCmd, "@idem", scopedIdemKey);
            P(idemCmd, "@pid", player.PlayerId);
            await using DbDataReader r = await idemCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                string prevTxId = r.GetString(0);
                string prevAircraft = r.GetString(1);
                await r.CloseAsync();
                if (!prevAircraft.Equals(code, StringComparison.OrdinalIgnoreCase))
                {
                    await tx.RollbackAsync(ct);
                    return new UnlockAircraftResponse(
                        false,
                        AlreadyProcessed: false,
                        "Khóa chống gửi trùng (idempotencyKey) đã gắn với một mã máy bay khác.",
                        code,
                        player.CoinBalance,
                        null);
                }
                await tx.CommitAsync(ct);
                return new UnlockAircraftResponse(
                    true,
                    AlreadyProcessed: true,
                    $"Yêu cầu mở khóa '{prevAircraft}' đã được xử lý trước đó (không trừ xu lần hai).",
                    prevAircraft,
                    player.CoinBalance,
                    prevTxId);
            }
        }

        // 2. Inspect catalog price & acquisition mode
        AircraftCatalogRow? item = (await ReadCatalogInternalAsync(conn, tx, ct))
            .FirstOrDefault(x => x.AircraftCode.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            return new UnlockAircraftResponse(false, false, "Mã máy bay không tồn tại trong danh mục.", code, player.CoinBalance, null);
        }

        var owned = await GetOwnedAircraftSetInternalAsync(conn, tx, player.PlayerId, ct);
        if (owned.Contains(code))
        {
            await tx.CommitAsync(ct);
            return new UnlockAircraftResponse(true, true, $"{item.DisplayName} đã thuộc sở hữu của bạn.", code, player.CoinBalance, null);
        }

        if (item.AcquisitionMode == AcquisitionModes.AdminGrantOnly)
        {
            return new UnlockAircraftResponse(false, false, $"{item.DisplayName} là phiên bản đặc biệt chỉ do Quản trị viên cấp.", code, player.CoinBalance, null);
        }
        if (item.AcquisitionMode == AcquisitionModes.Diamonds)
        {
            return new UnlockAircraftResponse(false, false,
                $"{item.DisplayName} là chiến đấu cơ Độc quyền Kim Cương ({item.DiamondPrice:N0} Kim Cương), không thể mở khóa bằng Xu.",
                code, player.CoinBalance, null);
        }

        int price = item.AcquisitionMode == AcquisitionModes.Free ? 0 : item.CoinPrice;
        if (expectedCoinPrice.HasValue && expectedCoinPrice.Value != price)
        {
            return new UnlockAircraftResponse(false, false,
                $"Giá {item.DisplayName} đã đổi thành {price:N0} xu. Xem giá mới rồi xác nhận lại.",
                code, player.CoinBalance, null);
        }
        if (player.CoinBalance < price)
        {
            return new UnlockAircraftResponse(
                false,
                false,
                $"Không đủ xu để mở khóa {item.DisplayName} (cần {price} xu, hiện có {player.CoinBalance} xu).",
                code,
                player.CoinBalance,
                null);
        }

        // 3. Atomic coin deduction + ledger entry + ownership grant in ONE transaction!
        string nowUtc = DateTime.UtcNow.ToString("O");
        int newBalance = player.CoinBalance - price;
        string txId = "ctx_" + Guid.NewGuid().ToString("N")[..16];

        await using (DbCommand updBal = conn.CreateCommand())
        {
            updBal.Transaction = tx;
            updBal.CommandText = $@"
                UPDATE {_db.T("players")}
                SET CoinBalance = @bal, SelectedAircraftCode = @code, UpdatedAtUtc = @now
                WHERE PlayerId = @pid AND CoinBalance >= @price;";
            P(updBal, "@bal", newBalance);
            P(updBal, "@code", code);
            P(updBal, "@now", nowUtc);
            P(updBal, "@pid", player.PlayerId);
            P(updBal, "@price", price);
            int affected = await updBal.ExecuteNonQueryAsync(ct);
            if (affected != 1)
            {
                await tx.RollbackAsync(ct);
                return new UnlockAircraftResponse(false, false, "Số dư xu thay đổi đồng thời, vui lòng thử lại.", code, player.CoinBalance, null);
            }
        }

        await using (DbCommand insTx = conn.CreateCommand())
        {
            insTx.Transaction = tx;
            insTx.CommandText = $@"
                INSERT INTO {_db.T("coin_transactions")} (
                    TransactionId, PlayerId, IdempotencyKey, TransactionType, AmountDelta, BalanceAfter,
                    ReferenceType, ReferenceId, Reason, Actor, CreatedAtUtc
                ) VALUES (
                    @txId, @pid, @idem, 'UnlockAircraft', @delta, @balAfter,
                    'Aircraft', @code, @reason, @actor, @now
                );";
            P(insTx, "@txId", txId);
            P(insTx, "@pid", player.PlayerId);
            P(insTx, "@idem", scopedIdemKey);
            P(insTx, "@delta", -price);
            P(insTx, "@balAfter", newBalance);
            P(insTx, "@code", code);
            P(insTx, "@reason", $"Mở khóa {item.DisplayName} trong Hangar ({price} xu)");
            P(insTx, "@actor", player.PlayerId);
            P(insTx, "@now", nowUtc);
            await insTx.ExecuteNonQueryAsync(ct);
        }

        await UpsertOwnershipInternalAsync(conn, tx, player.PlayerId, code, "CoinUnlock", player.PlayerId, $"Mua bằng {price} xu", nowUtc, ct);

        await tx.CommitAsync(ct);
        return new UnlockAircraftResponse(
            true,
            false,
            $"Đã mở khóa {item.DisplayName}! Số dư còn lại: {newBalance} xu.",
            code,
            newBalance,
            txId);
    }

    private async Task UpsertOwnershipInternalAsync(
        DbConnection conn,
        DbTransaction tx,
        string playerId,
        string aircraftCode,
        string source,
        string grantedBy,
        string reason,
        string nowUtc,
        CancellationToken ct)
    {
        await using DbCommand check = conn.CreateCommand();
        check.Transaction = tx;
        check.CommandText = $"SELECT COUNT(1) FROM {_db.T("player_aircraft_ownership")} WHERE PlayerId = @pid AND AircraftCode = @code;";
        P(check, "@pid", playerId);
        P(check, "@code", aircraftCode);
        bool exists = Convert.ToInt32(await check.ExecuteScalarAsync(ct)) > 0;

        if (exists)
        {
            await using DbCommand upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = $@"
                UPDATE {_db.T("player_aircraft_ownership")}
                SET Source = @src, GrantedBy = @by, Reason = @rsn, AcquiredAtUtc = @now,
                    IsRevoked = 0, RevokedAtUtc = NULL, RevokedBy = NULL, RevokeReason = NULL
                WHERE PlayerId = @pid AND AircraftCode = @code;";
            P(upd, "@src", source);
            P(upd, "@by", grantedBy);
            P(upd, "@rsn", reason);
            P(upd, "@now", nowUtc);
            P(upd, "@pid", playerId);
            P(upd, "@code", aircraftCode);
            await upd.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using DbCommand ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = $@"
                INSERT INTO {_db.T("player_aircraft_ownership")} (
                    PlayerId, AircraftCode, Source, GrantedBy, Reason, AcquiredAtUtc, IsRevoked
                ) VALUES (
                    @pid, @code, @src, @by, @rsn, @now, 0
                );";
            P(ins, "@pid", playerId);
            P(ins, "@code", aircraftCode);
            P(ins, "@src", source);
            P(ins, "@by", grantedBy);
            P(ins, "@rsn", reason);
            P(ins, "@now", nowUtc);
            await ins.ExecuteNonQueryAsync(ct);
        }
    }

    // =========================================================================
    // 2. DEDICATED SERVER JOIN VERIFICATION & IDEMPOTENT MATCH REWARDS
    // =========================================================================

    public async Task<ServerVerifyJoinResponse> VerifyPlayerJoinAsync(
        ServerVerifyJoinRequest req,
        CancellationToken ct = default,
        string? verifiedSessionHash = null)
    {
        string requested = string.IsNullOrWhiteSpace(req.RequestedAircraftCode)
            ? "falcon_x"
            : req.RequestedAircraftCode.Trim().ToLowerInvariant();

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        int activeVer = await GetActivePublishedVersionNumberInternalAsync(conn, null, ct);
        var catalog = await ReadCatalogInternalAsync(conn, null, ct);
        var requestedRow = catalog.FirstOrDefault(c => c.AircraftCode == requested);

        if (string.IsNullOrWhiteSpace(req.PlayerToken))
        {
            return new ServerVerifyJoinResponse(
                null,
                "falcon_x",
                0,
                FallbackApplied: requested != "falcon_x",
                "Hãy đăng nhập Google và đặt tên phi công trước khi vào trận.",
                activeVer, JoinAllowed: _playerAuth.AllowLegacySessions);
        }

        PlayerProfileDto? player = verifiedSessionHash != null
            ? await ReadPlayerByTokenInternalAsync(conn, null, verifiedSessionHash, ct, tokenAlreadyHashed: true)
            : _playerAuth.AllowLegacySessions
                ? await ReadPlayerByTokenInternalAsync(conn, null, req.PlayerToken!, ct)
                : null;
        if (player == null)
        {
            return new ServerVerifyJoinResponse(
                null,
                "falcon_x",
                0,
                FallbackApplied: requested != "falcon_x",
                "Phiên đăng nhập đã hết hạn hoặc chưa đặt tên phi công.",
                activeVer, JoinAllowed: _playerAuth.AllowLegacySessions);
        }

        var owned = await GetOwnedAircraftSetInternalAsync(conn, null, player.PlayerId, ct);
        if (requestedRow == null || !owned.Contains(requested))
        {
            return new ServerVerifyJoinResponse(
                player.PlayerId,
                "falcon_x",
                0,
                FallbackApplied: true,
                $"Phi công chưa sở hữu hoặc đã bị thu hồi '{requested}' — chuyển về Falcon X.",
                activeVer, VerifiedCallsign: player.Callsign);
        }

        return new ServerVerifyJoinResponse(
            player.PlayerId,
            requestedRow.AircraftCode,
            requestedRow.ClassId,
            FallbackApplied: false,
            "Hợp lệ",
            activeVer, VerifiedCallsign: player.Callsign);
    }

    public async Task<DominationMatchResultResponse> SubmitDominationMatchResultAsync(
        DominationMatchResultRequest req,
        CancellationToken ct = default)
    {
        string matchId = (req.MatchId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(matchId))
        {
            throw new ArgumentException("MatchId is required.");
        }

        string nowUtc = DateTime.UtcNow.ToString("O");
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        EconomySettingsDto eco = await ReadEconomySettingsInternalAsync(conn, tx, ct);

        bool matchExisted;
        await using (DbCommand checkMatch = conn.CreateCommand())
        {
            checkMatch.Transaction = tx;
            checkMatch.CommandText = $"SELECT COUNT(1) FROM {_db.T("matches")} WHERE MatchId = @mid;";
            P(checkMatch, "@mid", matchId);
            matchExisted = Convert.ToInt32(await checkMatch.ExecuteScalarAsync(ct)) > 0;
        }

        if (!matchExisted)
        {
            await using DbCommand insMatch = conn.CreateCommand();
            insMatch.Transaction = tx;
            insMatch.CommandText = $@"
                INSERT INTO {_db.T("matches")} (
                    MatchId, Mode, ConfigVersion, Outcome, BlueScore, RedScore, DurationSeconds,
                    StartedAtUtc, EndedAtUtc, SubmittedAtUtc
                ) VALUES (
                    @mid, 'Domination', @ver, @out, @blue, @red, @dur, @start, @end, @now
                );";
            P(insMatch, "@mid", matchId);
            P(insMatch, "@ver", req.ConfigVersion <= 0 ? 1 : req.ConfigVersion);
            P(insMatch, "@out", req.Outcome);
            P(insMatch, "@blue", req.BlueScore);
            P(insMatch, "@red", req.RedScore);
            P(insMatch, "@dur", Math.Max(0, req.DurationSeconds));
            P(insMatch, "@start", string.IsNullOrWhiteSpace(req.StartedAtUtc) ? nowUtc : req.StartedAtUtc);
            P(insMatch, "@end", string.IsNullOrWhiteSpace(req.EndedAtUtc) ? nowUtc : req.EndedAtUtc);
            P(insMatch, "@now", nowUtc);
            await insMatch.ExecuteNonQueryAsync(ct);
        }

        var summaries = new List<PlayerMatchRewardSummary>();
        var seenPlayersInPayload = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pInput in req.Players ?? [])
        {
            PlayerProfileDto? player = null;
            if (!string.IsNullOrWhiteSpace(pInput.PlayerToken))
            {
                player = await ReadPlayerByTokenInternalAsync(conn, tx, pInput.PlayerToken!, ct);
            }
            if (player == null && !string.IsNullOrWhiteSpace(pInput.PlayerId))
            {
                player = await ReadPlayerByIdInternalAsync(conn, tx, pInput.PlayerId!, ct);
            }
            if (player == null || !seenPlayersInPayload.Add(player.PlayerId))
            {
                continue;
            }

            // Check if this player already received a match row / reward for this MatchId
            await using DbCommand chkMp = conn.CreateCommand();
            chkMp.Transaction = tx;
            chkMp.CommandText = $"SELECT CoinsAwarded FROM {_db.T("match_players")} WHERE MatchId = @mid AND PlayerId = @pid;";
            P(chkMp, "@mid", matchId);
            P(chkMp, "@pid", player.PlayerId);
            object? existingCoinsObj = await chkMp.ExecuteScalarAsync(ct);

            if (existingCoinsObj != null && existingCoinsObj != DBNull.Value)
            {
                summaries.Add(new PlayerMatchRewardSummary(
                    player.PlayerId,
                    player.Callsign,
                    Convert.ToInt32(existingCoinsObj),
                    AlreadyRewarded: true,
                    player.CoinBalance));
                continue;
            }

            bool isDraw = req.Outcome.Equals("Draw", StringComparison.OrdinalIgnoreCase);
            bool isWin = !isDraw && (
                (pInput.TeamId == 1 && req.Outcome.Equals("BlueVictory", StringComparison.OrdinalIgnoreCase)) ||
                (pInput.TeamId == 2 && req.Outcome.Equals("RedVictory", StringComparison.OrdinalIgnoreCase)));

            int baseReward = isWin ? eco.WinCoins : isDraw ? eco.DrawCoins : eco.LossCoins;
            int killBonus = Math.Max(0, pInput.Kills) * eco.PerKillCoins;
            int awarded = Math.Clamp(baseReward + killBonus, 0, eco.MaxRewardPerMatch);

            string idemKey = $"matchreward:{matchId}:{player.PlayerId}";
            string txId = "ctx_" + Guid.NewGuid().ToString("N")[..16];
            int newBal = player.CoinBalance + awarded;

            if (awarded > 0)
            {
                await using (DbCommand updP = conn.CreateCommand())
                {
                    updP.Transaction = tx;
                    updP.CommandText = $"UPDATE {_db.T("players")} SET CoinBalance = @bal, UpdatedAtUtc = @now, LastSeenAtUtc = @now WHERE PlayerId = @pid;";
                    P(updP, "@bal", newBal);
                    P(updP, "@now", nowUtc);
                    P(updP, "@pid", player.PlayerId);
                    await updP.ExecuteNonQueryAsync(ct);
                }

                await using (DbCommand insTx = conn.CreateCommand())
                {
                    insTx.Transaction = tx;
                    insTx.CommandText = $@"
                        INSERT INTO {_db.T("coin_transactions")} (
                            TransactionId, PlayerId, IdempotencyKey, TransactionType, AmountDelta, BalanceAfter,
                            ReferenceType, ReferenceId, Reason, Actor, CreatedAtUtc
                        ) VALUES (
                            @txId, @pid, @idem, 'MatchReward', @delta, @bal,
                            'DominationMatch', @mid, @reason, 'dedicated-server', @now
                        );";
                    P(insTx, "@txId", txId);
                    P(insTx, "@pid", player.PlayerId);
                    P(insTx, "@idem", idemKey);
                    P(insTx, "@delta", awarded);
                    P(insTx, "@bal", newBal);
                    P(insTx, "@mid", matchId);
                    P(insTx, "@reason", $"Thưởng trận Domination ({(isWin ? "Thắng" : isDraw ? "Hòa" : "Hoàn thành")}, {pInput.Kills} hạ gục)");
                    P(insTx, "@now", nowUtc);
                    await insTx.ExecuteNonQueryAsync(ct);
                }
            }

            await using (DbCommand insMp = conn.CreateCommand())
            {
                insMp.Transaction = tx;
                insMp.CommandText = $@"
                    INSERT INTO {_db.T("match_players")} (
                        MatchId, PlayerId, Callsign, TeamId, AircraftCode, Kills, Deaths,
                        Won, Drew, CoinsAwarded, RewardTransactionId, CreatedAtUtc
                    ) VALUES (
                        @mid, @pid, @cs, @team, @ac, @k, @d,
                        @won, @drew, @coins, @txId, @now
                    );";
                P(insMp, "@mid", matchId);
                P(insMp, "@pid", player.PlayerId);
                P(insMp, "@cs", SanitizeCallsign(pInput.Callsign));
                P(insMp, "@team", pInput.TeamId);
                P(insMp, "@ac", string.IsNullOrWhiteSpace(pInput.AircraftCode) ? "falcon_x" : pInput.AircraftCode.Trim().ToLowerInvariant());
                P(insMp, "@k", Math.Max(0, pInput.Kills));
                P(insMp, "@d", Math.Max(0, pInput.Deaths));
                P(insMp, "@won", isWin ? 1 : 0);
                P(insMp, "@drew", isDraw ? 1 : 0);
                P(insMp, "@coins", awarded);
                P(insMp, "@txId", awarded > 0 ? txId : DBNull.Value);
                P(insMp, "@now", nowUtc);
                await insMp.ExecuteNonQueryAsync(ct);
            }

            summaries.Add(new PlayerMatchRewardSummary(player.PlayerId, player.Callsign, awarded, false, newBal));
        }

        await tx.CommitAsync(ct);
        return new DominationMatchResultResponse(matchId, matchExisted, summaries);
    }

    // =========================================================================
    // 3. ADMIN ECONOMY, PLAYER INVENTORY, GRANT / REVOKE & REFUND
    // =========================================================================

    public async Task<(IReadOnlyList<AircraftCatalogRow> Catalog, EconomySettingsDto Rewards)> GetAdminEconomyAsync(CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        var cat = await ReadCatalogInternalAsync(conn, null, ct);
        var eco = await ReadEconomySettingsInternalAsync(conn, null, ct);
        return (cat, eco);
    }

    public async Task<(bool Ok, string Message)> UpdateAircraftPricingAsync(
        string aircraftCode,
        UpdateAircraftPricingRequest req,
        CancellationToken ct = default)
    {
        string code = (aircraftCode ?? string.Empty).Trim().ToLowerInvariant();
        if (!AcquisitionModes.IsValid(req.AcquisitionMode))
        {
            return (false, "Chế độ sở hữu không hợp lệ (chỉ chấp nhận Free, Coins, Diamonds hoặc AdminGrantOnly).");
        }
        if (code == "falcon_x" && (req.AcquisitionMode != AcquisitionModes.Free || req.CoinPrice != 0 || req.DiamondPrice != 0))
        {
            return (false, "Falcon X là máy bay mặc định bắt buộc ở chế độ Miễn phí (0 xu, 0 kim cương).");
        }
        if (req.CoinPrice is < 0 or > 1_000_000)
        {
            return (false, "Giá xu phải nằm trong khoảng 0..1.000.000.");
        }
        if (req.DiamondPrice is < 0 or > 1_000_000)
        {
            return (false, "Giá kim cương phải nằm trong khoảng 0..1.000.000.");
        }
        if (req.AcquisitionMode == AcquisitionModes.Diamonds && req.DiamondPrice <= 0)
        {
            return (false, "Máy bay chế độ Độc quyền Kim Cương (Diamonds) bắt buộc có giá Kim Cương > 0.");
        }
        if (req.SpeedRating is < 0 or > 100 || req.FirepowerRating is < 0 or > 100 ||
            req.DefenseRating is < 0 or > 100 || req.AgilityRating is < 0 or > 100)
        {
            return (false, "Các chỉ số hiển thị Hangar phải nằm trong khoảng 0..100.");
        }

        int finalPrice = req.AcquisitionMode == AcquisitionModes.Coins ? req.CoinPrice : 0;
        int finalDiamondPrice = req.AcquisitionMode == AcquisitionModes.Diamonds ? req.DiamondPrice : 0;
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbCommand cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            UPDATE {_db.T("aircraft_catalog")}
            SET AcquisitionMode = @acq, CoinPrice = @price, DiamondPrice = @dprice,
                SpeedRating = @spd, FirepowerRating = @fp, DefenseRating = @def, AgilityRating = @agi,
                UpdatedAtUtc = @now
            WHERE AircraftCode = @code;";
        P(cmd, "@acq", req.AcquisitionMode);
        P(cmd, "@price", finalPrice);
        P(cmd, "@dprice", finalDiamondPrice);
        P(cmd, "@spd", req.SpeedRating);
        P(cmd, "@fp", req.FirepowerRating);
        P(cmd, "@def", req.DefenseRating);
        P(cmd, "@agi", req.AgilityRating);
        P(cmd, "@now", DateTime.UtcNow.ToString("O"));
        P(cmd, "@code", code);

        int rows = await cmd.ExecuteNonQueryAsync(ct);
        return rows > 0
            ? (true, $"Đã cập nhật cấu hình giá và chỉ số hiển thị Hangar cho '{code}'.")
            : (false, $"Không tìm thấy máy bay '{code}'.");
    }

    public async Task<(bool Ok, string Message)> UpdateEconomyRewardsAsync(
        UpdateEconomyRewardsRequest req,
        string adminUser,
        CancellationToken ct = default)
    {
        if (req.WinCoins is < 0 or > 100_000 || req.DrawCoins is < 0 or > 100_000 ||
            req.LossCoins is < 0 or > 100_000 || req.PerKillCoins is < 0 or > 10_000 ||
            req.MaxRewardPerMatch is < 0 or > 500_000)
        {
            return (false, "Giá trị thưởng xu nằm ngoài giới hạn cho phép.");
        }

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbCommand cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            UPDATE {_db.T("economy_settings")}
            SET WinCoins = @w, DrawCoins = @d, LossCoins = @l, PerKillCoins = @k,
                MaxRewardPerMatch = @max, UpdatedBy = @by, UpdatedAtUtc = @now
            WHERE ConfigKey = 'domination_default';";
        P(cmd, "@w", req.WinCoins);
        P(cmd, "@d", req.DrawCoins);
        P(cmd, "@l", req.LossCoins);
        P(cmd, "@k", req.PerKillCoins);
        P(cmd, "@max", req.MaxRewardPerMatch);
        P(cmd, "@by", adminUser);
        P(cmd, "@now", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
        return (true, "Đã cập nhật mức thưởng xu trận Domination.");
    }

    public async Task<IReadOnlyList<AdminPlayerSummary>> SearchPlayersAsync(
        string? query, int limit = 50, CancellationToken ct = default, int page = 1)
    {
        int safeLimit = Math.Clamp(limit, 1, 200);
        string q = (query ?? string.Empty).Trim();
        if (q.Length > 320) q = q[..320];
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbCommand cmd = conn.CreateCommand();

        string paging = _db.Options.Provider == DatabaseProviderKind.SqlServer
            ? "OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY" : "LIMIT @take OFFSET @offset";
        string devices = _db.T("player_devices");
        const string desktop = "d.Platform IN ('Windows', 'macOS', 'Linux')";
        cmd.CommandText = $"""
            SELECT p.PlayerId, p.Callsign, p.CoinBalance, p.SelectedAircraftCode, p.CreatedAtUtc, p.LastSeenAtUtc,
                g.Email, CASE WHEN g.GoogleSubject LIKE 'emailotp:%' THEN 'EmailOtp'
                              WHEN g.GoogleSubject IS NOT NULL THEN 'Google' ELSE NULL END,
                (SELECT COUNT(*) FROM {devices} d WHERE d.PlayerId=p.PlayerId AND d.Email=LOWER(g.Email)
                    AND g.EmailVerified=1 AND {desktop} AND d.Status='Approved'),
                (SELECT COUNT(*) FROM {devices} d WHERE d.PlayerId=p.PlayerId AND d.Email=LOWER(g.Email)
                    AND {desktop} AND d.Status='Pending'),
                (SELECT COUNT(*) FROM {devices} d WHERE d.PlayerId=p.PlayerId
                    AND {desktop} AND d.Status IN ('Rejected', 'Revoked')),
                p.DiamondBalance
            FROM {_db.T("players")} p LEFT JOIN {_db.T("player_google")} g ON g.PlayerId = p.PlayerId
            WHERE @query='' OR p.Callsign LIKE @pattern OR p.PlayerId LIKE @pattern
                OR g.Email LIKE @pattern OR g.GoogleName LIKE @pattern
            ORDER BY p.LastSeenAtUtc DESC, p.PlayerId {paging};
            """;
        P(cmd, "@query", q);
        P(cmd, "@pattern", $"%{q}%");
        P(cmd, "@offset", (Math.Clamp(page, 1, 10000) - 1) * safeLimit);
        P(cmd, "@take", safeLimit + 1);

        var list = new List<AdminPlayerSummary>();
        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new AdminPlayerSummary(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3),
                r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7), Convert.ToInt32(r.GetValue(8)),
                Convert.ToInt32(r.GetValue(9)), Convert.ToInt32(r.GetValue(10)), r.GetInt32(11)));
        }
        return list;
    }

    public async Task<object?> GetPlayerDetailAsync(string playerId, CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        PlayerProfileDto? player = await ReadPlayerByIdInternalAsync(conn, null, playerId, ct);
        if (player == null) return null;

        var ownedActive = await GetOwnedAircraftSetInternalAsync(conn, null, playerId, ct);

        var ownershipRows = new List<OwnershipRecordDto>();
        await using (DbCommand ownCmd = conn.CreateCommand())
        {
            ownCmd.CommandText = $@"
                SELECT AircraftCode, Source, GrantedBy, Reason, AcquiredAtUtc, IsRevoked, RevokedAtUtc, RevokedBy, RevokeReason
                FROM {_db.T("player_aircraft_ownership")}
                WHERE PlayerId = @pid
                ORDER BY AcquiredAtUtc DESC;";
            P(ownCmd, "@pid", playerId);
            await using DbDataReader r = await ownCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                ownershipRows.Add(new OwnershipRecordDto(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.GetString(4),
                    Convert.ToInt32(r.GetValue(5)) != 0,
                    r.IsDBNull(6) ? null : r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetString(7),
                    r.IsDBNull(8) ? null : r.GetString(8)));
            }
        }

        var ledger = new List<CoinTransactionDto>();
        await using (DbCommand txCmd = conn.CreateCommand())
        {
            txCmd.CommandText = SelectTopSql(100, $@"
                TransactionId, PlayerId, IdempotencyKey, TransactionType, AmountDelta, BalanceAfter,
                ReferenceType, ReferenceId, Reason, Actor, CreatedAtUtc
                FROM {_db.T("coin_transactions")}
                WHERE PlayerId = @pid
                ORDER BY CreatedAtUtc DESC");
            P(txCmd, "@pid", playerId);
            await using DbDataReader r = await txCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                ledger.Add(new CoinTransactionDto(
                    r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                    r.GetInt32(4), r.GetInt32(5), r.GetString(6), r.GetString(7),
                    r.GetString(8), r.GetString(9), r.GetString(10)));
            }
        }

        var diamondLedger = await ReadDiamondTransactionsInternalAsync(conn, null, playerId, 100, ct);
        var diamondIntegrity = await VerifyDiamondLedgerIntegrityInternalAsync(conn, null, playerId, player.DiamondBalance, ct);

        return new
        {
            player,
            googleProfile = (await ReadSignedInPilotAsync(conn, null, playerId, ct))?.Google,
            callsignHistory = await ReadCallsignHistoryAsync(conn, playerId, ct),
            ownedAircraftCodes = ownedActive.OrderBy(x => x).ToArray(),
            ownershipHistory = ownershipRows,
            transactions = ledger,
            diamondTransactions = diamondLedger,
            diamondIntegrity
        };
    }

    public async Task<(bool Ok, string Message)> GrantAircraftAsync(
        string playerId,
        GrantAircraftRequest req,
        string adminUser,
        CancellationToken ct = default)
    {
        string code = (req.AircraftCode ?? string.Empty).Trim().ToLowerInvariant();
        string reason = (req.Reason ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(reason))
        {
            return (false, "Vui lòng nhập lý do cấp máy bay.");
        }

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        PlayerProfileDto? player = await ReadPlayerByIdInternalAsync(conn, tx, playerId, ct);
        if (player == null) return (false, "Không tìm thấy tài khoản người chơi.");

        var cat = await ReadCatalogInternalAsync(conn, tx, ct);
        var item = cat.FirstOrDefault(c => c.AircraftCode == code);
        if (item == null) return (false, $"Mã máy bay '{code}' không tồn tại.");

        string nowUtc = DateTime.UtcNow.ToString("O");
        await UpsertOwnershipInternalAsync(conn, tx, playerId, code, "AdminGrant", adminUser, reason, nowUtc, ct);
        await tx.CommitAsync(ct);
        return (true, $"Đã cấp máy bay {item.DisplayName} ({code}) cho {player.Callsign}.");
    }

    public async Task<(bool Ok, string Message, string? RefundTransactionId)> RevokeAircraftAsync(
        string playerId,
        RevokeAircraftRequest req,
        string adminUser,
        CancellationToken ct = default)
    {
        string code = (req.AircraftCode ?? string.Empty).Trim().ToLowerInvariant();
        string reason = (req.Reason ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(reason))
        {
            return (false, "Vui lòng nhập lý do thu hồi máy bay.", null);
        }
        if (code == "falcon_x")
        {
            return (false, "Không thể thu hồi máy bay mặc định Falcon X.", null);
        }

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        PlayerProfileDto? player = await ReadPlayerByIdInternalAsync(conn, tx, playerId, ct);
        if (player == null) return (false, "Không tìm thấy tài khoản người chơi.", null);

        var cat = await ReadCatalogInternalAsync(conn, tx, ct);
        var item = cat.FirstOrDefault(c => c.AircraftCode == code);
        if (item == null) return (false, $"Mã máy bay '{code}' không tồn tại.", null);

        // If aircraft is currently marked 'Free' globally, warn clearly unless switching its pricing first
        if (item.AcquisitionMode == AcquisitionModes.Free)
        {
            return (false, $"{item.DisplayName} đang ở chế độ Miễn phí toàn máy chủ. Hãy đổi cách nhận trước khi thu hồi riêng.", null);
        }

        string nowUtc = DateTime.UtcNow.ToString("O");
        await using (DbCommand revCmd = conn.CreateCommand())
        {
            revCmd.Transaction = tx;
            revCmd.CommandText = $@"
                UPDATE {_db.T("player_aircraft_ownership")}
                SET IsRevoked = 1, RevokedAtUtc = @now, RevokedBy = @by, RevokeReason = @rsn
                WHERE PlayerId = @pid AND AircraftCode = @code AND IsRevoked = 0;";
            P(revCmd, "@now", nowUtc);
            P(revCmd, "@by", adminUser);
            P(revCmd, "@rsn", reason);
            P(revCmd, "@pid", playerId);
            P(revCmd, "@code", code);
            int rows = await revCmd.ExecuteNonQueryAsync(ct);
            if (rows == 0)
            {
                await tx.RollbackAsync(ct);
                return (false, $"Phi công không sở hữu (hoặc đã bị thu hồi) máy bay {item.DisplayName}.", null);
            }
        }

        string? refundTxId = null;
        if (req.RefundCoins)
        {
            int refundAmt = req.RefundAmount ?? item.CoinPrice;
            if (refundAmt < 0 || refundAmt > 1_000_000)
            {
                await tx.RollbackAsync(ct);
                return (false, "Số xu hoàn lại không hợp lệ.", null);
            }

            if (refundAmt > 0)
            {
                int newBal = player.CoinBalance + refundAmt;
                refundTxId = "ctx_" + Guid.NewGuid().ToString("N")[..16];
                string idem = $"adminrefund:{playerId}:{code}:{Guid.NewGuid():N}";

                await using (DbCommand updP = conn.CreateCommand())
                {
                    updP.Transaction = tx;
                    updP.CommandText = $"UPDATE {_db.T("players")} SET CoinBalance = @bal, UpdatedAtUtc = @now WHERE PlayerId = @pid;";
                    P(updP, "@bal", newBal);
                    P(updP, "@now", nowUtc);
                    P(updP, "@pid", playerId);
                    await updP.ExecuteNonQueryAsync(ct);
                }

                await using (DbCommand insTx = conn.CreateCommand())
                {
                    insTx.Transaction = tx;
                    insTx.CommandText = $@"
                        INSERT INTO {_db.T("coin_transactions")} (
                            TransactionId, PlayerId, IdempotencyKey, TransactionType, AmountDelta, BalanceAfter,
                            ReferenceType, ReferenceId, Reason, Actor, CreatedAtUtc
                        ) VALUES (
                            @txId, @pid, @idem, 'AdminRefund', @delta, @bal,
                            'RevokeAircraft', @code, @rsn, @actor, @now
                        );";
                    P(insTx, "@txId", refundTxId);
                    P(insTx, "@pid", playerId);
                    P(insTx, "@idem", idem);
                    P(insTx, "@delta", refundAmt);
                    P(insTx, "@bal", newBal);
                    P(insTx, "@code", code);
                    P(insTx, "@rsn", $"Hoàn xu khi thu hồi {item.DisplayName}: {reason}");
                    P(insTx, "@actor", adminUser);
                    P(insTx, "@now", nowUtc);
                    await insTx.ExecuteNonQueryAsync(ct);
                }
            }
        }

        if (req.RefundDiamonds)
        {
            int refundDiam = req.RefundDiamondAmount ?? item.DiamondPrice;
            if (refundDiam < 0 || refundDiam > 1_000_000)
            {
                await tx.RollbackAsync(ct);
                return (false, "Số kim cương hoàn lại không hợp lệ.", null);
            }
            if (refundDiam > 0)
            {
                var dRes = await AppendDiamondLedgerEntryInternalAsync(
                    conn, tx, playerId, player.DiamondBalance, refundDiam,
                    $"adminrefund_diam:{playerId}:{code}:{Guid.NewGuid():N}",
                    "AdminDiamondRefund", "RevokeAircraft", code,
                    $"Hoàn kim cương khi thu hồi {item.DisplayName}: {reason}", adminUser, nowUtc, ct);
                if (!dRes.Ok)
                {
                    await tx.RollbackAsync(ct);
                    return (false, dRes.Error ?? "Không thể hoàn kim cương.", null);
                }
                refundTxId ??= dRes.TransactionId;
            }
        }

        await tx.CommitAsync(ct);
        string refundMsg = refundTxId != null ? $" (đã hoàn tiền qua giao dịch {refundTxId})" : "";
        return (true, $"Đã thu hồi {item.DisplayName} khỏi tài khoản {player.Callsign}{refundMsg}. Hiệu lực từ trận kế tiếp.", refundTxId);
    }

    // =========================================================================
    // 4. VERSIONED AIRCRAFT SIMULATION STATS (DRAFT & PUBLISH)
    // =========================================================================

    public async Task<(bool Ok, string Message, int NewBalance, string? TransactionId)> AdjustCoinsAsync(
        string playerId,
        AdjustCoinsRequest req,
        string adminUser,
        CancellationToken ct = default)
    {
        string reason = (req.Reason ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(reason)) return (false, "Vui lòng nhập lý do cấp/trừ xu.", 0, null);
        if (req.Amount == 0 || Math.Abs(req.Amount) > 1_000_000)
            return (false, "Số xu phải khác 0 và trong khoảng ±1.000.000.", 0, null);

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        PlayerProfileDto? player = await ReadPlayerByIdInternalAsync(conn, tx, playerId, ct);
        if (player == null) return (false, "Không tìm thấy tài khoản người chơi.", 0, null);

        int newBal = player.CoinBalance + req.Amount;
        if (newBal < 0) return (false, $"Không thể trừ quá số dư hiện có ({player.CoinBalance} xu).", player.CoinBalance, null);

        string nowUtc = DateTime.UtcNow.ToString("O");
        string txId = "ctx_" + Guid.NewGuid().ToString("N")[..16];

        await using (DbCommand upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = $"UPDATE {_db.T("players")} SET CoinBalance = @bal, UpdatedAtUtc = @now WHERE PlayerId = @pid;";
            P(upd, "@bal", newBal);
            P(upd, "@now", nowUtc);
            P(upd, "@pid", playerId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await using (DbCommand ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = $@"
                INSERT INTO {_db.T("coin_transactions")} (
                    TransactionId, PlayerId, IdempotencyKey, TransactionType, AmountDelta, BalanceAfter,
                    ReferenceType, ReferenceId, Reason, Actor, CreatedAtUtc
                ) VALUES (
                    @txId, @pid, @idem, 'AdminAdjustment', @delta, @bal,
                    'AdminCoins', @pid, @rsn, @actor, @now
                );";
            P(ins, "@txId", txId);
            P(ins, "@pid", playerId);
            P(ins, "@idem", $"admincoins:{playerId}:{Guid.NewGuid():N}");
            P(ins, "@delta", req.Amount);
            P(ins, "@bal", newBal);
            P(ins, "@rsn", reason);
            P(ins, "@actor", adminUser);
            P(ins, "@now", nowUtc);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        string verb = req.Amount > 0 ? "Đã cấp" : "Đã trừ";
        return (true, $"{verb} {Math.Abs(req.Amount)} xu cho {player.Callsign}. Số dư mới: {newBal} xu.", newBal, txId);
    }

    public async Task<StatsVersionFullDto> GetActivePublishedConfigAsync(CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        int ver = await GetActivePublishedVersionNumberInternalAsync(conn, null, ct);
        return (await GetStatsVersionInternalAsync(conn, null, ver, ct))!;
    }

    public async Task<PublishedWarshipConvoys> GetPublishedWarshipsAsync(CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbCommand cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            SELECT v.VersionNumber, v.WarshipBalanceJson, a.MaxHealth, a.MaxShield, a.MaxThrottleSpeed
            FROM {_db.T("aircraft_stats_versions")} v
            LEFT JOIN {_db.T("aircraft_stats_items")} a ON a.VersionNumber = v.VersionNumber AND a.AircraftCode = 'cvn01_colossus'
            WHERE v.IsActivePublished = 1;";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return new(1, null, null);
        int version = reader.GetInt32(0);
        var warships = ReadWarshipBalance(reader, 1);
        return warships == null || reader.IsDBNull(2) ? new(version, null, null) : warships.Resolve(version,
            new(Convert.ToSingle(reader.GetValue(2)), Convert.ToSingle(reader.GetValue(3)), Convert.ToSingle(reader.GetValue(4))));
    }

    public async Task<StatsVersionFullDto?> GetStatsVersionAsync(int version, CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        return await GetStatsVersionInternalAsync(conn, null, version, ct);
    }

    public async Task<IReadOnlyList<StatsVersionFullDto>> GetAllStatsVersionsAsync(CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        var headers = new List<(StatsVersionHeaderDto Header, WarshipBalance? Warships)>();
        await using (DbCommand cmd = conn.CreateCommand())
        {
            cmd.CommandText = $@"
                SELECT VersionNumber, Status, IsActivePublished, Title, Notes, CreatedBy, CreatedAtUtc, PublishedBy, PublishedAtUtc, WarshipBalanceJson
                FROM {_db.T("aircraft_stats_versions")}
                ORDER BY VersionNumber DESC;";
            await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var header = new StatsVersionHeaderDto(
                    r.GetInt32(0),
                    r.GetString(1),
                    Convert.ToInt32(r.GetValue(2)) != 0,
                    r.GetString(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetString(7),
                    r.IsDBNull(8) ? null : r.GetString(8));
                headers.Add((header, ReadWarshipBalance(r, 9)));
            }
        }

        var result = new List<StatsVersionFullDto>(headers.Count);
        foreach (var (h, warships) in headers)
        {
            var items = await ReadStatsItemsInternalAsync(conn, null, h.VersionNumber, ct,
                applySharedProfile: h.IsActivePublished || h.Status == "Draft");
            result.Add(new StatsVersionFullDto(h, items, warships));
        }
        return result;
    }

    public async Task<(bool Ok, string Message, StatsVersionFullDto? Draft)> SaveDraftVersionAsync(
        SaveDraftVersionRequest req,
        string adminUser,
        CancellationToken ct = default)
    {
        int expectedCount = AircraftSeedCatalog.BuildAll(DateTime.UtcNow.ToString("O")).Count;
        if (req.Items == null || req.Items.Count < 10 || req.Items.Count != expectedCount)
        {
            return (false, $"Bản nháp phải chứa đầy đủ thông số mô phỏng của cả {expectedCount} máy bay trong danh mục.", null);
        }

        var draftItems = req.Items.ToList();
        AircraftSeedCatalog.ApplyTitanclawProfile(draftItems);
        foreach (var item in draftItems)
        {
            string? err = AircraftSeedCatalog.ValidateSimulationStats(item);
            if (err != null) return (false, err, null);
        }

        string title = string.IsNullOrWhiteSpace(req.Title) ? "Bản nháp cân bằng thông số" : req.Title.Trim();
        string notes = (req.Notes ?? string.Empty).Trim();
        string nowUtc = DateTime.UtcNow.ToString("O");

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        // Reuse existing Draft version number if one exists; otherwise create max(VersionNumber) + 1
        int draftVer = 0;
        await using (DbCommand findDraft = conn.CreateCommand())
        {
            findDraft.Transaction = tx;
            findDraft.CommandText = $"SELECT VersionNumber FROM {_db.T("aircraft_stats_versions")} WHERE Status = 'Draft' ORDER BY VersionNumber DESC;";
            object? obj = await findDraft.ExecuteScalarAsync(ct);
            if (obj != null && obj != DBNull.Value) draftVer = Convert.ToInt32(obj);
        }

        int sourceVersion = draftVer != 0 ? draftVer : await GetActivePublishedVersionNumberInternalAsync(conn, tx, ct);
        var warships = req.UseLegacyWarships ? null : req.Warships;
        if (warships == null && !req.UseLegacyWarships)
        {
            await using DbCommand readWarships = conn.CreateCommand();
            readWarships.Transaction = tx;
            readWarships.CommandText = $"SELECT WarshipBalanceJson FROM {_db.T("aircraft_stats_versions")} WHERE VersionNumber = @ver;";
            P(readWarships, "@ver", sourceVersion);
            if (await readWarships.ExecuteScalarAsync(ct) is string json)
                warships = JsonSerializer.Deserialize<WarshipBalance>(json, SurvivalTuning.JsonOptions);
        }
        if (warships != null)
        {
            var carrier = draftItems.Find(item => item.AircraftCode == "cvn01_colossus" && item.ClassId == 15);
            if (carrier == null) return (false, "Bản nháp thiếu bộ thông số gốc của CVN-01 Colossus.", null);
            if (warships.Validate(new(carrier.MaxHealth, carrier.MaxShield, carrier.MaxThrottleSpeed)) is { } error)
                return (false, error, null);
        }
        object warshipJson = warships == null ? DBNull.Value : JsonSerializer.Serialize(warships, SurvivalTuning.JsonOptions);

        // An older admin client may save a draft without the laser fields.
        var savedLaser = new Dictionary<string, AircraftLaserStatsDto>();
        var savedHeavy = new Dictionary<string, HeavyAircraftTuning>();
        if (draftItems.Any(item => item.Laser == null || item.Heavy == null))
        {
            foreach (var item in await ReadStatsItemsInternalAsync(conn, tx, sourceVersion, ct))
            {
                if (item.Laser != null) savedLaser[item.AircraftCode] = item.Laser;
                if (item.Heavy != null) savedHeavy[item.AircraftCode] = item.Heavy;
            }
        }

        if (draftVer == 0)
        {
            await using (DbCommand maxCmd = conn.CreateCommand())
            {
                maxCmd.Transaction = tx;
                maxCmd.CommandText = $"SELECT COALESCE(MAX(VersionNumber), 1) FROM {_db.T("aircraft_stats_versions")};";
                draftVer = Convert.ToInt32(await maxCmd.ExecuteScalarAsync(ct)) + 1;
            }

            await using DbCommand insVer = conn.CreateCommand();
            insVer.Transaction = tx;
            insVer.CommandText = $@"
                INSERT INTO {_db.T("aircraft_stats_versions")} (
                    VersionNumber, Status, IsActivePublished, Title, Notes, CreatedBy, CreatedAtUtc, WarshipBalanceJson
                ) VALUES (
                    @ver, 'Draft', 0, @title, @notes, @by, @now, @warships
                );";
            P(insVer, "@ver", draftVer);
            P(insVer, "@title", title);
            P(insVer, "@notes", notes);
            P(insVer, "@by", adminUser);
            P(insVer, "@now", nowUtc);
            P(insVer, "@warships", warshipJson);
            await insVer.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using (DbCommand updVer = conn.CreateCommand())
            {
                updVer.Transaction = tx;
                updVer.CommandText = $@"
                    UPDATE {_db.T("aircraft_stats_versions")}
                    SET Title = @title, Notes = @notes, CreatedBy = @by, CreatedAtUtc = @now, WarshipBalanceJson = @warships
                    WHERE VersionNumber = @ver;";
                P(updVer, "@title", title);
                P(updVer, "@notes", notes);
                P(updVer, "@by", adminUser);
                P(updVer, "@now", nowUtc);
                P(updVer, "@warships", warshipJson);
                P(updVer, "@ver", draftVer);
                await updVer.ExecuteNonQueryAsync(ct);
            }

            await using DbCommand delItems = conn.CreateCommand();
            delItems.Transaction = tx;
            delItems.CommandText = $"DELETE FROM {_db.T("aircraft_stats_items")} WHERE VersionNumber = @ver;";
            P(delItems, "@ver", draftVer);
            await delItems.ExecuteNonQueryAsync(ct);
        }

        foreach (var item in draftItems.OrderBy(i => i.ClassId))
        {
            var laser = item.Laser ?? savedLaser.GetValueOrDefault(item.AircraftCode);
            await DatabaseMigrator.InsertStatsItemAsync(_db, conn, tx, draftVer, item with { Laser = laser, Heavy = item.Heavy ?? savedHeavy.GetValueOrDefault(item.AircraftCode) }, ct);
        }

        var saved = await GetStatsVersionInternalAsync(conn, tx, draftVer, ct);
        await tx.CommitAsync(ct);
        return (true, $"Đã lưu bản nháp Phiên bản v{draftVer}.", saved);
    }

    public async Task<(bool Ok, string Message, StatsVersionFullDto? Published)> PublishVersionAsync(
        int versionNumber,
        string adminUser,
        CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var target = await GetStatsVersionInternalAsync(conn, tx, versionNumber, ct);
        if (target == null)
        {
            return (false, $"Không tìm thấy phiên bản thông số v{versionNumber}.", null);
        }
        if (target.Items.Count < 10)
        {
            return (false, $"Phiên bản v{versionNumber} không đủ danh mục máy bay.", null);
        }

        string nowUtc = DateTime.UtcNow.ToString("O");

        await using (DbCommand clearActive = conn.CreateCommand())
        {
            clearActive.Transaction = tx;
            clearActive.CommandText = $@"
                UPDATE {_db.T("aircraft_stats_versions")}
                SET IsActivePublished = 0,
                    Status = CASE WHEN Status = 'Published' AND VersionNumber <> @ver THEN 'Archived' ELSE Status END
                WHERE IsActivePublished = 1 OR Status = 'Published';";
            P(clearActive, "@ver", versionNumber);
            await clearActive.ExecuteNonQueryAsync(ct);
        }

        await using (DbCommand pubCmd = conn.CreateCommand())
        {
            pubCmd.Transaction = tx;
            pubCmd.CommandText = $@"
                UPDATE {_db.T("aircraft_stats_versions")}
                SET Status = 'Published', IsActivePublished = 1, PublishedBy = @by, PublishedAtUtc = @now
                WHERE VersionNumber = @ver;";
            P(pubCmd, "@by", adminUser);
            P(pubCmd, "@now", nowUtc);
            P(pubCmd, "@ver", versionNumber);
            await pubCmd.ExecuteNonQueryAsync(ct);
        }

        var published = await GetStatsVersionInternalAsync(conn, tx, versionNumber, ct);
        await tx.CommitAsync(ct);
        return (true, $"Đã công bố chính thức Phiên bản thông số v{versionNumber} cho các trận mở mới.", published);
    }

    // =========================================================================
    // 5. MATCH HISTORY, LEADERBOARD & ADMIN AUDIT LOGS
    // =========================================================================

    public async Task<IReadOnlyList<MatchHistoryDto>> GetRecentMatchesAsync(int limit = 25, CancellationToken ct = default)
    {
        int safeLimit = Math.Clamp(limit, 1, 100);
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);

        var matches = new List<(string MatchId, string Mode, int Ver, string Outcome, int Blue, int Red, int Dur, string Start, string End)>();
        await using (DbCommand cmd = conn.CreateCommand())
        {
            cmd.CommandText = SelectTopSql(safeLimit, $@"
                MatchId, Mode, ConfigVersion, Outcome, BlueScore, RedScore, DurationSeconds, StartedAtUtc, EndedAtUtc
                FROM {_db.T("matches")}
                ORDER BY EndedAtUtc DESC");
            await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                matches.Add((
                    r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3),
                    r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetString(7), r.GetString(8)));
            }
        }

        var output = new List<MatchHistoryDto>(matches.Count);
        foreach (var m in matches)
        {
            var players = new List<MatchPlayerRowDto>();
            await using DbCommand pCmd = conn.CreateCommand();
            pCmd.CommandText = $@"
                SELECT PlayerId, Callsign, TeamId, AircraftCode, Kills, Deaths, Won, Drew, CoinsAwarded
                FROM {_db.T("match_players")}
                WHERE MatchId = @mid
                ORDER BY Kills DESC, Deaths ASC;";
            P(pCmd, "@mid", m.MatchId);
            await using DbDataReader r = await pCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                players.Add(new MatchPlayerRowDto(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetInt32(2),
                    r.GetString(3),
                    r.GetInt32(4),
                    r.GetInt32(5),
                    Convert.ToInt32(r.GetValue(6)) != 0,
                    Convert.ToInt32(r.GetValue(7)) != 0,
                    r.GetInt32(8)));
            }
            output.Add(new MatchHistoryDto(m.MatchId, m.Mode, m.Ver, m.Outcome, m.Blue, m.Red, m.Dur, m.Start, m.End, players));
        }

        return output;
    }

    public async Task<IReadOnlyList<LeaderboardEntryDto>> GetLeaderboardAsync(int limit = 50, CancellationToken ct = default)
    {
        int safeLimit = Math.Clamp(limit, 1, 200);
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbCommand cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            SELECT
                mp.PlayerId,
                COALESCE(p.Callsign, MAX(mp.Callsign)) AS PilotCallsign,
                COUNT(1) AS MatchesPlayed,
                SUM(CASE WHEN mp.Won = 1 THEN 1 ELSE 0 END) AS Wins,
                SUM(CASE WHEN mp.Drew = 1 THEN 1 ELSE 0 END) AS Draws,
                SUM(mp.Kills) AS TotalKills,
                SUM(mp.Deaths) AS TotalDeaths,
                SUM(mp.CoinsAwarded) AS TotalCoinsEarned,
                MAX(mp.CreatedAtUtc) AS LastPlayedAtUtc
            FROM {_db.T("match_players")} mp
            LEFT JOIN {_db.T("players")} p ON p.PlayerId = mp.PlayerId
            GROUP BY mp.PlayerId, p.Callsign;";

        var raw = new List<(string Pid, string Callsign, int Matches, int Wins, int Draws, int Kills, int Deaths, int Coins, string LastUtc)>();
        await using (DbDataReader r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                raw.Add((
                    r.GetString(0),
                    r.GetString(1),
                    Convert.ToInt32(r.GetValue(2)),
                    Convert.ToInt32(r.GetValue(3)),
                    Convert.ToInt32(r.GetValue(4)),
                    Convert.ToInt32(r.GetValue(5)),
                    Convert.ToInt32(r.GetValue(6)),
                    Convert.ToInt32(r.GetValue(7)),
                    r.GetString(8)));
            }
        }

        var sorted = raw
            .Select(x =>
            {
                int losses = Math.Max(0, x.Matches - x.Wins - x.Draws);
                int rating = x.Wins * 25 + x.Draws * 10 + x.Kills * 3;
                double kd = Math.Round((double)x.Kills / Math.Max(1, x.Deaths), 2);
                double winRate = Math.Round(100.0 * x.Wins / Math.Max(1, x.Matches), 1);
                return (x, losses, rating, kd, winRate);
            })
            .OrderByDescending(e => e.rating)
            .ThenByDescending(e => e.x.Wins)
            .ThenByDescending(e => e.x.Kills)
            .ThenByDescending(e => e.kd)
            .ThenBy(e => e.x.LastUtc, StringComparer.Ordinal)
            .Take(safeLimit)
            .ToArray();

        var ranked = new List<LeaderboardEntryDto>(sorted.Length);
        for (int i = 0; i < sorted.Length; i++)
        {
            var s = sorted[i];
            ranked.Add(new LeaderboardEntryDto(
                Rank: i + 1,
                PlayerId: s.x.Pid,
                Callsign: s.x.Callsign,
                MatchesPlayed: s.x.Matches,
                Wins: s.x.Wins,
                Draws: s.x.Draws,
                Losses: s.losses,
                TotalKills: s.x.Kills,
                TotalDeaths: s.x.Deaths,
                KdRatio: s.kd,
                WinRatePct: s.winRate,
                RatingPoints: s.rating,
                TotalCoinsEarned: s.x.Coins,
                LastPlayedAtUtc: s.x.LastUtc));
        }

        return ranked;
    }

    public async Task<(int TotalPlayers, int TotalMatches, long TotalCoinsCirculating, int ActiveConfigVersion)> GetDatabaseSummaryCountsAsync(CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        int players;
        long coins;
        await using (DbCommand pCmd = conn.CreateCommand())
        {
            pCmd.CommandText = $"SELECT COUNT(1), COALESCE(SUM(CoinBalance), 0) FROM {_db.T("players")};";
            await using DbDataReader r = await pCmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            players = Convert.ToInt32(r.GetValue(0));
            coins = Convert.ToInt64(r.GetValue(1));
        }

        int matches;
        await using (DbCommand mCmd = conn.CreateCommand())
        {
            mCmd.CommandText = $"SELECT COUNT(1) FROM {_db.T("matches")};";
            matches = Convert.ToInt32(await mCmd.ExecuteScalarAsync(ct));
        }

        int ver = await GetActivePublishedVersionNumberInternalAsync(conn, null, ct);
        return (players, matches, coins, ver);
    }

    public async Task RecordAuditAsync(
        string adminUsername,
        string action,
        string targetType,
        string targetId,
        string reason,
        bool success,
        string resultSummary,
        object? payload,
        string ipAddress,
        CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await WriteAdminAuditAsync(conn, null, adminUsername, action, targetType, targetId,
            reason, success, resultSummary, payload, ipAddress, ct);
    }

    private async Task WriteAdminAuditAsync(DbConnection conn, DbTransaction? tx, string adminUsername,
        string action, string targetType, string targetId, string reason, bool success,
        string resultSummary, object? payload, string ipAddress, CancellationToken ct)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            INSERT INTO {_db.T("admin_audit_logs")} (
                AuditId, AdminUsername, Action, TargetType, TargetId, Reason,
                Success, ResultSummary, PayloadJson, IpAddress, CreatedAtUtc
            ) VALUES (
                @id, @user, @act, @tt, @tid, @rsn,
                @ok, @sum, @json, @ip, @now
            );";
        P(cmd, "@id", "aud_" + Guid.NewGuid().ToString("N")[..16]);
        P(cmd, "@user", adminUsername);
        P(cmd, "@act", action);
        P(cmd, "@tt", targetType);
        P(cmd, "@tid", targetId);
        P(cmd, "@rsn", reason ?? string.Empty);
        P(cmd, "@ok", success ? 1 : 0);
        P(cmd, "@sum", resultSummary ?? string.Empty);
        P(cmd, "@json", payload == null ? "{}" : JsonSerializer.Serialize(payload));
        P(cmd, "@ip", ipAddress ?? string.Empty);
        P(cmd, "@now", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AdminAuditLogDto>> GetAuditLogsAsync(int limit = 100, CancellationToken ct = default)
    {
        int safeLimit = Math.Clamp(limit, 1, 300);
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbCommand cmd = conn.CreateCommand();
        cmd.CommandText = SelectTopSql(safeLimit, $@"
            AuditId, AdminUsername, Action, TargetType, TargetId, Reason,
            Success, ResultSummary, PayloadJson, IpAddress, CreatedAtUtc
            FROM {_db.T("admin_audit_logs")}
            ORDER BY CreatedAtUtc DESC");

        var list = new List<AdminAuditLogDto>();
        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new AdminAuditLogDto(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                Convert.ToInt32(r.GetValue(6)) != 0,
                r.GetString(7),
                r.GetString(8),
                r.GetString(9),
                r.GetString(10)));
        }
        return list;
    }

    // =========================================================================
    // INTERNAL READ HELPERS
    // =========================================================================

    private async Task<PlayerProfileDto?> ReadPlayerByIdInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        string playerId,
        CancellationToken ct)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            SELECT PlayerId, Callsign, CoinBalance, SelectedAircraftCode, CreatedAtUtc, LastSeenAtUtc, DiamondBalance
            FROM {_db.T("players")}
            WHERE PlayerId = @pid;";
        P(cmd, "@pid", playerId);
        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new PlayerProfileDto(
            r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6));
    }

    private async Task<int> GetActivePublishedVersionNumberInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        CancellationToken ct)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT COALESCE(MAX(VersionNumber), 1) FROM {_db.T("aircraft_stats_versions")} WHERE IsActivePublished = 1;";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    private static WarshipBalance? ReadWarshipBalance(DbDataReader reader, int index) => reader.IsDBNull(index) ? null :
        JsonSerializer.Deserialize<WarshipBalance>(reader.GetString(index), SurvivalTuning.JsonOptions);

    private async Task<StatsVersionFullDto?> GetStatsVersionInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        int versionNumber,
        CancellationToken ct)
    {
        StatsVersionHeaderDto? header = null;
        WarshipBalance? warships = null;
        await using (DbCommand cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $@"
                SELECT VersionNumber, Status, IsActivePublished, Title, Notes, CreatedBy, CreatedAtUtc, PublishedBy, PublishedAtUtc, WarshipBalanceJson
                FROM {_db.T("aircraft_stats_versions")}
                WHERE VersionNumber = @ver;";
            P(cmd, "@ver", versionNumber);
            await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                header = new StatsVersionHeaderDto(
                    r.GetInt32(0),
                    r.GetString(1),
                    Convert.ToInt32(r.GetValue(2)) != 0,
                    r.GetString(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetString(7),
                    r.IsDBNull(8) ? null : r.GetString(8));
                warships = ReadWarshipBalance(r, 9);
            }
        }
        if (header == null) return null;
        var items = await ReadStatsItemsInternalAsync(conn, tx, versionNumber, ct,
            applySharedProfile: header.IsActivePublished || header.Status == "Draft");
        return new StatsVersionFullDto(header, items, warships);
    }

    private async Task<IReadOnlyList<AircraftCatalogRow>> ReadCatalogInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        CancellationToken ct)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            SELECT AircraftCode, ClassId, DisplayName, RoleSubtitle, AccentHex,
                   UsesProceduralModel, AssetNote, ModelPath, HangarModelPath, ModelScale,
                   AcquisitionMode, CoinPrice, SpeedRating, FirepowerRating, DefenseRating, AgilityRating, UpdatedAtUtc, DiamondPrice
            FROM {_db.T("aircraft_catalog")}
            ORDER BY ClassId ASC;";
        var rows = new List<AircraftCatalogRow>(10);
        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new AircraftCatalogRow(
                r.GetString(0),
                r.GetInt32(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                Convert.ToInt32(r.GetValue(5)) != 0,
                r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                Convert.ToSingle(r.GetValue(9)),
                r.GetString(10),
                r.GetInt32(11),
                r.GetInt32(12),
                r.GetInt32(13),
                r.GetInt32(14),
                r.GetInt32(15),
                r.GetString(16),
                r.GetInt32(17)));
        }
        return rows;
    }

    private async Task<IReadOnlyList<AircraftSimulationStatsDto>> ReadStatsItemsInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        int versionNumber,
        CancellationToken ct,
        bool applySharedProfile = true)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            SELECT AircraftCode, ClassId, AbilityKind, AbilityName, AbilityHudShortName, AbilityDescription,
                   AbilityDurationSeconds, AbilityCooldownSeconds,
                   MaxHealth, MaxShield, GunDamage, GunFireInterval, MaxMissileCharges, MissileLockAcquireSeconds,
                   MinSpeed, MaxThrottleSpeed, BoostMaxSpeed, Acceleration, Deceleration, BoostAcceleration,
                   PitchSpeedDeg, YawSpeedDeg, RollSpeedDeg, AngularResponsiveness, RollResponsiveness, MouseTurnBankAngleDeg,
                   LaserChargeSeconds, LaserMaxDurationSeconds, LaserDamagePerSecond, LaserMaxRangeMeters, HeavyAircraftJson
            FROM {_db.T("aircraft_stats_items")}
            WHERE VersionNumber = @ver
            ORDER BY ClassId ASC;";
        P(cmd, "@ver", versionNumber);
        var items = new List<AircraftSimulationStatsDto>(10);
        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            string aircraftCode = r.GetString(0);
            items.Add(new AircraftSimulationStatsDto(
                aircraftCode,
                r.GetInt32(1),
                r.GetInt32(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                Convert.ToSingle(r.GetValue(6)),
                Convert.ToSingle(r.GetValue(7)),
                Convert.ToSingle(r.GetValue(8)),
                Convert.ToSingle(r.GetValue(9)),
                Convert.ToSingle(r.GetValue(10)),
                Convert.ToSingle(r.GetValue(11)),
                r.GetInt32(12),
                Convert.ToSingle(r.GetValue(13)),
                Convert.ToSingle(r.GetValue(14)),
                Convert.ToSingle(r.GetValue(15)),
                Convert.ToSingle(r.GetValue(16)),
                Convert.ToSingle(r.GetValue(17)),
                Convert.ToSingle(r.GetValue(18)),
                Convert.ToSingle(r.GetValue(19)),
                Convert.ToSingle(r.GetValue(20)),
                Convert.ToSingle(r.GetValue(21)),
                Convert.ToSingle(r.GetValue(22)),
                Convert.ToSingle(r.GetValue(23)),
                Convert.ToSingle(r.GetValue(24)),
                Convert.ToSingle(r.GetValue(25)),
                AircraftSeedCatalog.SupportsTrainingLaser(aircraftCode)
                    ? new AircraftLaserStatsDto(
                        Convert.ToSingle(r.GetValue(26)), Convert.ToSingle(r.GetValue(27)),
                        Convert.ToSingle(r.GetValue(28)), Convert.ToSingle(r.GetValue(29)))
                    : null,
                r.IsDBNull(30) ? HeavyAircraftTuning.DefaultFor(r.GetInt32(1))
                    : JsonSerializer.Deserialize<HeavyAircraftTuning>(r.GetString(30), HeavyAircraftTuning.JsonOptions)));
        }
        if (applySharedProfile) AircraftSeedCatalog.ApplyTitanclawProfile(items);
        return items;
    }

    private async Task<EconomySettingsDto> ReadEconomySettingsInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        CancellationToken ct)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            SELECT WinCoins, DrawCoins, LossCoins, PerKillCoins, MaxRewardPerMatch, UpdatedBy, UpdatedAtUtc
            FROM {_db.T("economy_settings")}
            WHERE ConfigKey = 'domination_default';";
        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
        {
            return new EconomySettingsDto(
                r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetString(5), r.GetString(6));
        }
        return new EconomySettingsDto(200, 120, 80, 25, 500, "default", DateTime.UtcNow.ToString("O"));
    }

    private static string SanitizeCallsign(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "FalconPilot";
        string cleaned = new string(raw.Trim().Where(c => !char.IsControl(c)).ToArray());
        if (cleaned.Length == 0) return "FalconPilot";
        return cleaned.Length > 18 ? cleaned[..18] : cleaned;
    }
}
