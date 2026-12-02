using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkyBattle3D.Api.Models;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Data;

public sealed partial class GameRepository
{
    public const int MaxDiamondBalance = 100_000_000;
    public const int MaxSingleDiamondDelta = 1_000_000;
    public const string GenesisLedgerHash = "GENESIS";
    public const string DefaultPromoKey = "login_popup_default";

    private static readonly Regex SafeIdempotencyRegex = new("^[a-zA-Z0-9_\\-:.]{6,96}$", RegexOptions.Compiled);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PlayerDiamondLocks = new(StringComparer.Ordinal);

    private static SemaphoreSlim AcquirePlayerLock(string playerId) =>
        PlayerDiamondLocks.GetOrAdd(playerId, static _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// Length-prefixed canonical SHA-256 hash chain over every immutable field of a Diamond ledger entry.
    /// Length prefixing prevents delimiter-injection collisions across adjacent string fields.
    /// </summary>
    public static string ComputeDiamondEntryHash(
        string prevHash,
        int sequenceNo,
        string transactionId,
        string playerId,
        string idempotencyKey,
        string transactionType,
        int amountDelta,
        int balanceAfter,
        string referenceType,
        string referenceId,
        string reason,
        string actor,
        string createdAtUtc)
    {
        var sb = new StringBuilder(256);
        AppendCanonical(sb, prevHash);
        AppendCanonical(sb, sequenceNo.ToString(CultureInfo.InvariantCulture));
        AppendCanonical(sb, transactionId);
        AppendCanonical(sb, playerId);
        AppendCanonical(sb, idempotencyKey);
        AppendCanonical(sb, transactionType);
        AppendCanonical(sb, amountDelta.ToString(CultureInfo.InvariantCulture));
        AppendCanonical(sb, balanceAfter.ToString(CultureInfo.InvariantCulture));
        AppendCanonical(sb, referenceType);
        AppendCanonical(sb, referenceId);
        AppendCanonical(sb, reason);
        AppendCanonical(sb, actor);
        AppendCanonical(sb, createdAtUtc);

        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(digest);
    }

    private static void AppendCanonical(StringBuilder sb, string value)
    {
        string v = value ?? string.Empty;
        sb.Append(v.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(v).Append('|');
    }

    private static bool FixedEqualsHex(string a, string b)
    {
        byte[] ba = Encoding.ASCII.GetBytes(a ?? string.Empty);
        byte[] bb = Encoding.ASCII.GetBytes(b ?? string.Empty);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private static string SanitizePlainText(string? input, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var sb = new StringBuilder(Math.Min(input.Length, maxLen));
        foreach (char ch in input.Trim())
        {
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
            if (sb.Length >= maxLen) break;
        }
        return sb.ToString().Trim();
    }

    internal async Task<(bool Ok, string? Error, int NewBalance, string? TransactionId, string? EntryHash)> AppendDiamondLedgerEntryInternalAsync(
        DbConnection conn,
        DbTransaction tx,
        string playerId,
        int expectedCurrentBalance,
        int amountDelta,
        string scopedIdempotencyKey,
        string transactionType,
        string referenceType,
        string referenceId,
        string reason,
        string actor,
        string nowUtc,
        CancellationToken ct,
        string? selectAircraftCode = null)
    {
        if (amountDelta == 0 || Math.Abs(amountDelta) > MaxSingleDiamondDelta)
            return (false, $"Biến động Kim Cương phải khác 0 và nằm trong ±{MaxSingleDiamondDelta:N0}.", expectedCurrentBalance, null, null);

        long candidate = (long)expectedCurrentBalance + amountDelta;
        if (candidate < 0)
            return (false, $"Không đủ Kim Cương (cần {Math.Abs(amountDelta):N0}, hiện có {expectedCurrentBalance:N0}).", expectedCurrentBalance, null, null);
        if (candidate > MaxDiamondBalance)
            return (false, $"Vượt trần số dư Kim Cương cho phép ({MaxDiamondBalance:N0}).", expectedCurrentBalance, null, null);

        int newBalance = (int)candidate;

        // Read latest sequence number & EntryHash for this player
        int prevSeq = 0;
        string prevHash = GenesisLedgerHash;
        string lockHint = _db.Options.Provider == DatabaseProviderKind.SqlServer ? " WITH (UPDLOCK, HOLDLOCK)" : "";

        await using (DbCommand headCmd = conn.CreateCommand())
        {
            headCmd.Transaction = tx;
            headCmd.CommandText = _db.Options.Provider == DatabaseProviderKind.SqlServer
                ? $"SELECT TOP (1) SequenceNo, EntryHash FROM {_db.T("diamond_transactions")}{lockHint} WHERE PlayerId = @pid ORDER BY SequenceNo DESC;"
                : $"SELECT SequenceNo, EntryHash FROM {_db.T("diamond_transactions")} WHERE PlayerId = @pid ORDER BY SequenceNo DESC LIMIT 1;";
            P(headCmd, "@pid", playerId);
            await using DbDataReader r = await headCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                prevSeq = r.GetInt32(0);
                prevHash = r.GetString(1);
            }
        }

        int nextSeq = checked(prevSeq + 1);
        string txId = "dtx_" + Guid.NewGuid().ToString("N")[..16];
        string safeReason = SanitizePlainText(reason, 280);
        string entryHash = ComputeDiamondEntryHash(
            prevHash, nextSeq, txId, playerId, scopedIdempotencyKey,
            transactionType, amountDelta, newBalance, referenceType, referenceId,
            safeReason, actor, nowUtc);

        // Compare-And-Swap (CAS) atomic balance update
        await using (DbCommand upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = selectAircraftCode != null
                ? $@"UPDATE {_db.T("players")}
                     SET DiamondBalance = @newBal, SelectedAircraftCode = @sel, UpdatedAtUtc = @now
                     WHERE PlayerId = @pid AND DiamondBalance = @expectedOld AND DiamondBalance + @delta >= 0;"
                : $@"UPDATE {_db.T("players")}
                     SET DiamondBalance = @newBal, UpdatedAtUtc = @now
                     WHERE PlayerId = @pid AND DiamondBalance = @expectedOld AND DiamondBalance + @delta >= 0;";
            P(upd, "@newBal", newBalance);
            if (selectAircraftCode != null) P(upd, "@sel", selectAircraftCode);
            P(upd, "@now", nowUtc);
            P(upd, "@pid", playerId);
            P(upd, "@expectedOld", expectedCurrentBalance);
            P(upd, "@delta", amountDelta);
            int affected = await upd.ExecuteNonQueryAsync(ct);
            if (affected != 1)
            {
                return (false, "Số dư Kim Cương thay đổi đồng thời (CAS guard). Vui lòng thử lại.", expectedCurrentBalance, null, null);
            }
        }

        await using (DbCommand ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = $@"
                INSERT INTO {_db.T("diamond_transactions")} (
                    TransactionId, PlayerId, SequenceNo, IdempotencyKey, TransactionType,
                    AmountDelta, BalanceAfter, ReferenceType, ReferenceId, Reason, Actor,
                    PrevHash, EntryHash, CreatedAtUtc
                ) VALUES (
                    @txId, @pid, @seq, @idem, @type,
                    @delta, @bal, @refType, @refId, @rsn, @actor,
                    @prevHash, @entryHash, @now
                );";
            P(ins, "@txId", txId);
            P(ins, "@pid", playerId);
            P(ins, "@seq", nextSeq);
            P(ins, "@idem", scopedIdempotencyKey);
            P(ins, "@type", transactionType);
            P(ins, "@delta", amountDelta);
            P(ins, "@bal", newBalance);
            P(ins, "@refType", referenceType);
            P(ins, "@refId", referenceId);
            P(ins, "@rsn", safeReason);
            P(ins, "@actor", actor);
            P(ins, "@prevHash", prevHash);
            P(ins, "@entryHash", entryHash);
            P(ins, "@now", nowUtc);
            await ins.ExecuteNonQueryAsync(ct);
        }

        return (true, null, newBalance, txId, entryHash);
    }

    public async Task<UnlockAircraftWithDiamondsResponse> UnlockAircraftWithDiamondsAsync(
        string rawToken,
        string aircraftCode,
        string idempotencyKey,
        CancellationToken ct = default,
        int? expectedDiamondPrice = null)
    {
        string code = (aircraftCode ?? string.Empty).Trim().ToLowerInvariant();
        string idemRaw = (idempotencyKey ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(code) || !SafeIdempotencyRegex.IsMatch(idemRaw))
        {
            return new UnlockAircraftWithDiamondsResponse(
                false, false, "Thiếu mã máy bay hoặc khóa idempotencyKey không hợp lệ.", code, 0, null, null);
        }

        // Resolve player identity first so we can acquire the per-player concurrency gate
        PlayerProfileDto? peekPlayer = await GetPlayerByTokenAsync(rawToken, ct);
        if (peekPlayer == null)
        {
            return new UnlockAircraftWithDiamondsResponse(false, false, "Tài khoản không hợp lệ.", code, 0, null, null);
        }

        SemaphoreSlim gate = AcquirePlayerLock(peekPlayer.PlayerId);
        await gate.WaitAsync(ct);
        try
        {
            await using DbConnection conn = await _db.OpenConnectionAsync(ct);
            await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            PlayerProfileDto? player = await ReadPlayerByTokenInternalAsync(conn, tx, rawToken, ct, lockGoogle: true);
            if (player == null)
            {
                return new UnlockAircraftWithDiamondsResponse(false, false, "Phiên đăng nhập đã hết hạn.", code, 0, null, null);
            }

            string scopedIdemKey = $"diamond_unlock:{player.PlayerId}:{idemRaw}";

            // 1. Payload-bound idempotency check
            await using (DbCommand idemCmd = conn.CreateCommand())
            {
                idemCmd.Transaction = tx;
                idemCmd.CommandText = $@"
                    SELECT TransactionId, ReferenceId, EntryHash
                    FROM {_db.T("diamond_transactions")}
                    WHERE IdempotencyKey = @idem AND PlayerId = @pid;";
                P(idemCmd, "@idem", scopedIdemKey);
                P(idemCmd, "@pid", player.PlayerId);
                await using DbDataReader r = await idemCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    string prevTxId = r.GetString(0);
                    string prevAircraft = r.GetString(1);
                    string prevHash = r.GetString(2);
                    await r.CloseAsync();
                    if (!prevAircraft.Equals(code, StringComparison.OrdinalIgnoreCase))
                    {
                        await tx.RollbackAsync(ct);
                        return new UnlockAircraftWithDiamondsResponse(
                            false, false,
                            "Khóa idempotencyKey đã được gắn với một giao dịch máy bay khác (chống giả mạo tham số).",
                            code, player.DiamondBalance, null, null);
                    }
                    await tx.CommitAsync(ct);
                    return new UnlockAircraftWithDiamondsResponse(
                        true, true,
                        $"Giao dịch mở khóa '{prevAircraft}' đã được xử lý trước đó (không trừ Kim Cương lần hai).",
                        prevAircraft, player.DiamondBalance, prevTxId, prevHash);
                }
            }

            // 2. Verify catalog & strict Diamond-Only paywall mode
            AircraftCatalogRow? item = (await ReadCatalogInternalAsync(conn, tx, ct))
                .FirstOrDefault(x => x.AircraftCode.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                return new UnlockAircraftWithDiamondsResponse(false, false, "Mã máy bay không tồn tại.", code, player.DiamondBalance, null, null);
            }

            var owned = await GetOwnedAircraftSetInternalAsync(conn, tx, player.PlayerId, ct);
            if (owned.Contains(code))
            {
                await tx.CommitAsync(ct);
                return new UnlockAircraftWithDiamondsResponse(true, true, $"{item.DisplayName} đã thuộc sở hữu của bạn.", code, player.DiamondBalance, null, null);
            }

            if (item.AcquisitionMode != AcquisitionModes.Diamonds || item.DiamondPrice <= 0)
            {
                return new UnlockAircraftWithDiamondsResponse(
                    false, false,
                    $"{item.DisplayName} không mở bán bằng Kim Cương (chế độ hiện tại: {item.AcquisitionMode}).",
                    code, player.DiamondBalance, null, null);
            }

            int price = item.DiamondPrice;
            if (expectedDiamondPrice.HasValue && expectedDiamondPrice.Value != price)
            {
                return new UnlockAircraftWithDiamondsResponse(
                    false, false,
                    $"Giá {item.DisplayName} vừa thay đổi thành {price:N0} Kim Cương. Vui lòng kiểm tra lại trước khi xác nhận.",
                    code, player.DiamondBalance, null, null);
            }

            if (player.DiamondBalance < price)
            {
                return new UnlockAircraftWithDiamondsResponse(
                    false, false,
                    $"Chưa đủ Kim Cương để mở khóa {item.DisplayName} (cần {price:N0} 💎, hiện có {player.DiamondBalance:N0} 💎).",
                    code, player.DiamondBalance, null, null);
            }

            // 3. Atomic CAS deduction + hash-chained ledger + ownership grant
            string nowUtc = DateTime.UtcNow.ToString("O");
            var ledgerRes = await AppendDiamondLedgerEntryInternalAsync(
                conn, tx, player.PlayerId, player.DiamondBalance, -price,
                scopedIdemKey, "UnlockAircraftDiamonds", "Aircraft", code,
                $"Mở khóa độc quyền {item.DisplayName} ({price:N0} Kim Cương)",
                player.PlayerId, nowUtc, ct, selectAircraftCode: code);

            if (!ledgerRes.Ok)
            {
                await tx.RollbackAsync(ct);
                return new UnlockAircraftWithDiamondsResponse(
                    false, false, ledgerRes.Error ?? "Giao dịch Kim Cương không thành công.",
                    code, player.DiamondBalance, null, null);
            }

            await UpsertOwnershipInternalAsync(
                conn, tx, player.PlayerId, code, "DiamondUnlock", player.PlayerId,
                $"Mua độc quyền bằng {price:N0} Kim Cương", nowUtc, ct);

            await tx.CommitAsync(ct);
            return new UnlockAircraftWithDiamondsResponse(
                true, false,
                $"Đã mở khóa siêu chiến đấu cơ {item.DisplayName}! Số dư còn lại: {ledgerRes.NewBalance:N0} Kim Cương.",
                code, ledgerRes.NewBalance, ledgerRes.TransactionId, ledgerRes.EntryHash);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<(bool Ok, string Message, int NewBalance, string? TransactionId, string? EntryHash)> AdjustDiamondsAsync(
        string playerId,
        AdjustDiamondsRequest req,
        string adminUser,
        CancellationToken ct = default)
    {
        string reason = SanitizePlainText(req.Reason, 240);
        if (reason.Length < 3)
            return (false, "Vui lòng nhập lý do cấp/trừ Kim Cương tối thiểu 3 ký tự.", 0, null, null);
        if (req.Amount == 0 || Math.Abs(req.Amount) > MaxSingleDiamondDelta)
            return (false, $"Số Kim Cương phải khác 0 và nằm trong ±{MaxSingleDiamondDelta:N0}.", 0, null, null);

        string rawIdem = string.IsNullOrWhiteSpace(req.IdempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : req.IdempotencyKey.Trim();
        if (!SafeIdempotencyRegex.IsMatch(rawIdem))
            return (false, "Khóa idempotencyKey không hợp lệ.", 0, null, null);

        SemaphoreSlim gate = AcquirePlayerLock(playerId);
        await gate.WaitAsync(ct);
        try
        {
            await using DbConnection conn = await _db.OpenConnectionAsync(ct);
            await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            PlayerProfileDto? player = await ReadPlayerByIdInternalAsync(conn, tx, playerId, ct);
            if (player == null) return (false, "Không tìm thấy tài khoản người chơi.", 0, null, null);

            string scopedIdem = $"admindiamonds:{playerId}:{rawIdem}";

            await using (DbCommand idemCmd = conn.CreateCommand())
            {
                idemCmd.Transaction = tx;
                idemCmd.CommandText = $@"
                    SELECT TransactionId, AmountDelta, BalanceAfter, EntryHash
                    FROM {_db.T("diamond_transactions")}
                    WHERE IdempotencyKey = @idem AND PlayerId = @pid;";
                P(idemCmd, "@idem", scopedIdem);
                P(idemCmd, "@pid", playerId);
                await using DbDataReader r = await idemCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    string prevTx = r.GetString(0);
                    int prevDelta = r.GetInt32(1);
                    int prevBal = r.GetInt32(2);
                    string prevHash = r.GetString(3);
                    await r.CloseAsync();
                    if (prevDelta != req.Amount)
                    {
                        await tx.RollbackAsync(ct);
                        return (false, "Khóa idempotencyKey đã được dùng cho một mức Kim Cương khác.", player.DiamondBalance, null, null);
                    }
                    await tx.CommitAsync(ct);
                    return (true, $"Yêu cầu đã được xử lý trước đó ({prevTx}).", prevBal, prevTx, prevHash);
                }
            }

            string nowUtc = DateTime.UtcNow.ToString("O");
            string txType = req.Amount > 0 ? "AdminDiamondGrant" : "AdminDiamondDeduct";
            var res = await AppendDiamondLedgerEntryInternalAsync(
                conn, tx, playerId, player.DiamondBalance, req.Amount,
                scopedIdem, txType, "AdminDiamonds", playerId, reason, adminUser, nowUtc, ct);

            if (!res.Ok)
            {
                await tx.RollbackAsync(ct);
                return (false, res.Error ?? "Không thể cập nhật số dư Kim Cương.", player.DiamondBalance, null, null);
            }

            await tx.CommitAsync(ct);
            string verb = req.Amount > 0 ? "Đã cấp" : "Đã trừ";
            return (true, $"{verb} {Math.Abs(req.Amount):N0} Kim Cương cho {player.Callsign}. Số dư mới: {res.NewBalance:N0} 💎.",
                res.NewBalance, res.TransactionId, res.EntryHash);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<DiamondLedgerIntegrityDto> VerifyDiamondLedgerIntegrityAsync(string playerId, CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        PlayerProfileDto? player = await ReadPlayerByIdInternalAsync(conn, null, playerId, ct);
        if (player == null)
            return new DiamondLedgerIntegrityDto(false, 0, 0, 0, GenesisLedgerHash, "Player not found.");
        return await VerifyDiamondLedgerIntegrityInternalAsync(conn, null, playerId, player.DiamondBalance, ct);
    }

    private async Task<DiamondLedgerIntegrityDto> VerifyDiamondLedgerIntegrityInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        string playerId,
        int storedBalance,
        CancellationToken ct)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            SELECT TransactionId, PlayerId, SequenceNo, IdempotencyKey, TransactionType,
                   AmountDelta, BalanceAfter, ReferenceType, ReferenceId, Reason, Actor,
                   PrevHash, EntryHash, CreatedAtUtc
            FROM {_db.T("diamond_transactions")}
            WHERE PlayerId = @pid
            ORDER BY SequenceNo ASC;";
        P(cmd, "@pid", playerId);

        int expectedSeq = 0;
        long runningBalance = 0;
        string expectedPrev = GenesisLedgerHash;

        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            expectedSeq++;
            string txId = r.GetString(0);
            string pid = r.GetString(1);
            int seq = r.GetInt32(2);
            string idem = r.GetString(3);
            string type = r.GetString(4);
            int delta = r.GetInt32(5);
            int balAfter = r.GetInt32(6);
            string refType = r.GetString(7);
            string refId = r.GetString(8);
            string reason = r.GetString(9);
            string actor = r.GetString(10);
            string prevHash = r.GetString(11);
            string entryHash = r.GetString(12);
            string createdAt = r.GetString(13);

            if (seq != expectedSeq)
                return new DiamondLedgerIntegrityDto(false, expectedSeq, (int)runningBalance, storedBalance, expectedPrev,
                    $"Đứt gãy chuỗi SequenceNo tại #{expectedSeq} (thực tế #{seq}).");

            if (!string.Equals(prevHash, expectedPrev, StringComparison.Ordinal))
                return new DiamondLedgerIntegrityDto(false, expectedSeq, (int)runningBalance, storedBalance, expectedPrev,
                    $"Đứt gãy liên kết PrevHash tại giao dịch {txId} (#{seq}).");

            runningBalance += delta;
            if (runningBalance < 0 || runningBalance != balAfter)
                return new DiamondLedgerIntegrityDto(false, expectedSeq, (int)runningBalance, storedBalance, expectedPrev,
                    $"Sai lệch số dư lũy kế tại giao dịch {txId} (tính toán {runningBalance}, lưu {balAfter}).");

            string recomputed = ComputeDiamondEntryHash(
                prevHash, seq, txId, pid, idem, type, delta, balAfter, refType, refId, reason, actor, createdAt);
            if (!FixedEqualsHex(recomputed, entryHash))
                return new DiamondLedgerIntegrityDto(false, expectedSeq, (int)runningBalance, storedBalance, expectedPrev,
                    $"Chữ ký băm EntryHash không khớp tại giao dịch {txId} — phát hiện can thiệp dữ liệu!");

            expectedPrev = entryHash;
        }

        if (runningBalance != storedBalance)
        {
            return new DiamondLedgerIntegrityDto(false, expectedSeq, (int)runningBalance, storedBalance, expectedPrev,
                $"Số dư ví hiện tại ({storedBalance}) không khớp tổng sổ cái ({runningBalance}) — phát hiện chỉnh sửa trực tiếp ngoài sổ cái!");
        }

        return new DiamondLedgerIntegrityDto(true, expectedSeq, (int)runningBalance, storedBalance, expectedPrev, null);
    }

    private async Task<IReadOnlyList<DiamondTransactionDto>> ReadDiamondTransactionsInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        string playerId,
        int limit,
        CancellationToken ct)
    {
        var list = new List<DiamondTransactionDto>();
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = SelectTopSql(limit, $@"
            TransactionId, PlayerId, SequenceNo, IdempotencyKey, TransactionType,
            AmountDelta, BalanceAfter, ReferenceType, ReferenceId, Reason, Actor,
            PrevHash, EntryHash, CreatedAtUtc
            FROM {_db.T("diamond_transactions")}
            WHERE PlayerId = @pid
            ORDER BY SequenceNo DESC");
        P(cmd, "@pid", playerId);
        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new DiamondTransactionDto(
                r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4),
                r.GetInt32(5), r.GetInt32(6), r.GetString(7), r.GetString(8), r.GetString(9),
                r.GetString(10), r.GetString(11), r.GetString(12), r.GetString(13)));
        }
        return list;
    }

    // =========================================================================
    // MONETIZATION PROMOTIONS & DIAMOND PACKS
    // =========================================================================

    public async Task<MonetizationPromotionDto> GetMonetizationPromotionAsync(CancellationToken ct = default)
    {
        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        return await ReadMonetizationPromotionInternalAsync(conn, null, ct);
    }

    public async Task<PublicMonetizationResponse> GetPublicMonetizationAsync(CancellationToken ct = default)
    {
        var promo = await GetMonetizationPromotionAsync(ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool withinWindow = true;
        if (!string.IsNullOrWhiteSpace(promo.StartsAtUtc) &&
            DateTimeOffset.TryParse(promo.StartsAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start) &&
            now < start)
        {
            withinWindow = false;
        }
        if (!string.IsNullOrWhiteSpace(promo.EndsAtUtc) &&
            DateTimeOffset.TryParse(promo.EndsAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end) &&
            now > end)
        {
            withinWindow = false;
        }

        bool active = promo.Enabled && withinWindow;
        return new PublicMonetizationResponse(
            active,
            active ? promo : null,
            promo.Packs,
            promo.ContactInstruction);
    }

    public async Task<(bool Ok, bool Conflict, string Message, MonetizationPromotionDto? Saved)> UpdateMonetizationPromotionAsync(
        MonetizationPromotionDto req,
        string adminUser,
        CancellationToken ct = default)
    {
        string badge = SanitizePlainText(req.BadgeText, 80);
        string title = SanitizePlainText(req.Title, 140);
        string subtitle = SanitizePlainText(req.Subtitle, 400);
        string featured = SanitizePlainText(req.FeaturedAircraftCode, 40).ToLowerInvariant();
        string priceLabel = SanitizePlainText(req.PriceLabel, 40);
        string origPriceLabel = SanitizePlainText(req.OriginalPriceLabel, 40);
        string ctaLabel = SanitizePlainText(req.CtaLabel, 60);
        string contact = SanitizePlainText(req.ContactInstruction, 400);

        if (string.IsNullOrEmpty(title))
            return (false, false, "Tiêu đề Popup khuyến mãi không được để trống.", null);
        if (req.BonusDiamonds is < 0 or > 100_000)
            return (false, false, "Kim Cương tặng thêm phải từ 0 đến 100.000.", null);
        if (req.DiscountPercent is < 0 or > 95)
            return (false, false, "Phần trăm ưu đãi phải từ 0% đến 95%.", null);

        string? startsAt = null;
        string? endsAt = null;
        DateTimeOffset? parsedStart = null;
        DateTimeOffset? parsedEnd = null;
        if (!string.IsNullOrWhiteSpace(req.StartsAtUtc))
        {
            if (!DateTimeOffset.TryParse(req.StartsAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var s))
                return (false, false, "Thời điểm bắt đầu (StartsAtUtc) không đúng định dạng ISO-8601.", null);
            parsedStart = s.ToUniversalTime();
            startsAt = parsedStart.Value.ToString("O");
        }
        if (!string.IsNullOrWhiteSpace(req.EndsAtUtc))
        {
            if (!DateTimeOffset.TryParse(req.EndsAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var e))
                return (false, false, "Thời điểm kết thúc (EndsAtUtc) không đúng định dạng ISO-8601.", null);
            parsedEnd = e.ToUniversalTime();
            endsAt = parsedEnd.Value.ToString("O");
        }
        if (parsedStart.HasValue && parsedEnd.HasValue && parsedEnd.Value <= parsedStart.Value)
            return (false, false, "Thời điểm kết thúc phải lớn hơn thời điểm bắt đầu.", null);

        var packs = (req.Packs ?? Array.Empty<DiamondPackDto>()).ToList();
        if (packs.Count is < 1 or > 12)
            return (false, false, "Cần cấu hình từ 1 đến 12 gói nạp Kim Cương.", null);
        var cleanPacks = new List<DiamondPackDto>(packs.Count);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in packs)
        {
            string pid = SanitizePlainText(p.Id, 32);
            string pPrice = SanitizePlainText(p.PriceLabel, 32);
            string pTag = SanitizePlainText(p.Tag, 32);
            if (string.IsNullOrEmpty(pid) || !seenIds.Add(pid))
                return (false, false, "Mã gói nạp Kim Cương không hợp lệ hoặc bị trùng.", null);
            if (p.Diamonds is <= 0 or > 1_000_000 || p.BonusDiamonds is < 0 or > 1_000_000 || string.IsNullOrEmpty(pPrice))
                return (false, false, $"Thông số gói nạp '{pid}' không hợp lệ.", null);
            cleanPacks.Add(new DiamondPackDto(pid, p.Diamonds, p.BonusDiamonds, pPrice, pTag));
        }

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        if (!string.IsNullOrEmpty(featured))
        {
            var cat = await ReadCatalogInternalAsync(conn, tx, ct);
            if (!cat.Any(c => c.AircraftCode == featured))
                return (false, false, $"Mã máy bay tiêu điểm '{featured}' không tồn tại trong danh mục.", null);
        }

        string nowUtc = DateTime.UtcNow.ToString("O");
        string packsJson = JsonSerializer.Serialize(cleanPacks, SurvivalTuning.JsonOptions);

        await using (DbCommand upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = $@"
                UPDATE {_db.T("monetization_promotions")}
                SET Revision = Revision + 1,
                    Enabled = @en,
                    BadgeText = @badge,
                    Title = @title,
                    Subtitle = @sub,
                    FeaturedAircraftCode = @feat,
                    BonusDiamonds = @bonus,
                    DiscountPercent = @disc,
                    PriceLabel = @price,
                    OriginalPriceLabel = @orig,
                    CtaLabel = @cta,
                    ContactInstruction = @contact,
                    StartsAtUtc = @starts,
                    EndsAtUtc = @ends,
                    PacksJson = @packs,
                    UpdatedBy = @by,
                    UpdatedAtUtc = @now
                WHERE PromoKey = @key AND Revision = @rev;";
            P(upd, "@en", req.Enabled ? 1 : 0);
            P(upd, "@badge", badge);
            P(upd, "@title", title);
            P(upd, "@sub", subtitle);
            P(upd, "@feat", featured);
            P(upd, "@bonus", req.BonusDiamonds);
            P(upd, "@disc", req.DiscountPercent);
            P(upd, "@price", priceLabel);
            P(upd, "@orig", origPriceLabel);
            P(upd, "@cta", string.IsNullOrEmpty(ctaLabel) ? "NẠP KIM CƯƠNG NGAY" : ctaLabel);
            P(upd, "@contact", contact);
            P(upd, "@starts", (object?)startsAt ?? DBNull.Value);
            P(upd, "@ends", (object?)endsAt ?? DBNull.Value);
            P(upd, "@packs", packsJson);
            P(upd, "@by", adminUser);
            P(upd, "@now", nowUtc);
            P(upd, "@key", DefaultPromoKey);
            P(upd, "@rev", req.Revision);

            int affected = await upd.ExecuteNonQueryAsync(ct);
            if (affected != 1)
            {
                await tx.RollbackAsync(ct);
                return (false, true, "Cấu hình khuyến mãi đã thay đổi bởi quản trị viên khác. Vui lòng tải lại trước khi lưu.", null);
            }
        }

        var saved = await ReadMonetizationPromotionInternalAsync(conn, tx, ct);
        await tx.CommitAsync(ct);
        return (true, false, "Đã lưu cấu hình Khuyến mãi & Gói Kim Cương.", saved);
    }

    private async Task<MonetizationPromotionDto> ReadMonetizationPromotionInternalAsync(
        DbConnection conn,
        DbTransaction? tx,
        CancellationToken ct)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            SELECT PromoKey, Revision, Enabled, BadgeText, Title, Subtitle, FeaturedAircraftCode,
                   BonusDiamonds, DiscountPercent, PriceLabel, OriginalPriceLabel, CtaLabel, ContactInstruction,
                   StartsAtUtc, EndsAtUtc, PacksJson, UpdatedBy, UpdatedAtUtc
            FROM {_db.T("monetization_promotions")}
            WHERE PromoKey = @key;";
        P(cmd, "@key", DefaultPromoKey);

        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
        {
            return new MonetizationPromotionDto(
                DefaultPromoKey, 1, false, "", "GÓI NẠP ĐẦU", "", "",
                0, 0, "", "", "NẠP NGAY", "", null, null, Array.Empty<DiamondPackDto>(), "system", DateTime.UtcNow.ToString("O"));
        }

        string rawPacks = r.GetString(15);
        IReadOnlyList<DiamondPackDto> packs;
        try
        {
            packs = JsonSerializer.Deserialize<DiamondPackDto[]>(rawPacks, SurvivalTuning.JsonOptions)
                ?? Array.Empty<DiamondPackDto>();
        }
        catch (JsonException)
        {
            packs = Array.Empty<DiamondPackDto>();
        }

        return new MonetizationPromotionDto(
            r.GetString(0),
            r.GetInt32(1),
            Convert.ToInt32(r.GetValue(2)) != 0,
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetString(6),
            r.GetInt32(7),
            r.GetInt32(8),
            r.GetString(9),
            r.GetString(10),
            r.GetString(11),
            r.GetString(12),
            r.IsDBNull(13) ? null : r.GetString(13),
            r.IsDBNull(14) ? null : r.GetString(14),
            packs,
            r.GetString(16),
            r.GetString(17));
    }
}
