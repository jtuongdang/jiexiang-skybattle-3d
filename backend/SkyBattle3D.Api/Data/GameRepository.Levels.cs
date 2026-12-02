using System.Data.Common;
using System.Text.Json;
using static SkyBattle3D.Api.Data.DatabaseMigrator;
using SkyBattle3D.Api.Models;

namespace SkyBattle3D.Api.Data;

public sealed partial class GameRepository
{
    public const string DefaultLevelConfigKey = "pilot_levels_default";
    public const int MinMaxLevel = 1;
    public const int MaxAllowedLevel = 200;

    private static readonly JsonSerializerOptions LevelJsonOptions = new(JsonSerializerDefaults.Web);
    private static volatile LevelProgressionConfigDto? _cachedLevelConfig;

    public static LevelProgressionConfigDto BuildDefaultLevelProgressionConfig()
    {
        const int defaultMax = 50;
        var tiers = new List<LevelTierDto>(defaultMax);
        for (int lv = 1; lv <= defaultMax; lv++)
        {
            int n = lv - 1;
            int xpReq = 40 * n * n;
            double hp = Math.Round(n * 0.6, 1);
            double shield = Math.Round(n * 0.6, 1);
            double dmg = Math.Round(n * 0.5, 1);
            double spd = Math.Round(n * 0.2, 1);
            int coins = lv == 1 ? 0 : lv * 50;
            int diamonds = (lv >= 5 && lv % 5 == 0) ? (lv / 5) * 10 : 0;
            string title = lv switch
            {
                <= 4 => "Tân Binh",
                <= 9 => "Phi Công",
                <= 19 => "Tinh Nhuệ",
                <= 29 => "Chiến Binh",
                <= 39 => "Át Chủ Bài",
                <= 49 => "Chỉ Huy",
                _ => "Huyền Thoại"
            };
            tiers.Add(new LevelTierDto(lv, xpReq, hp, shield, dmg, spd, coins, diamonds, title));
        }

        return new LevelProgressionConfigDto(
            Revision: 1,
            MaxLevel: defaultMax,
            Levels: tiers,
            UpdatedBy: "system-default",
            UpdatedAtUtc: DateTime.UtcNow.ToString("O"));
    }

    public async Task<LevelProgressionConfigDto> GetLevelProgressionConfigAsync(CancellationToken ct = default)
    {
        LevelProgressionConfigDto? cached = _cachedLevelConfig;
        if (cached != null) return cached;

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbCommand cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            SELECT Revision, MaxLevel, LevelsJson, UpdatedBy, UpdatedAtUtc
            FROM {_db.T("level_progression_config")}
            WHERE ConfigKey = @key;";
        P(cmd, "@key", DefaultLevelConfigKey);

        await using DbDataReader r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
        {
            int rev = r.GetInt32(0);
            int maxLv = Math.Clamp(r.GetInt32(1), MinMaxLevel, MaxAllowedLevel);
            string json = r.GetString(2);
            string updatedBy = r.GetString(3);
            string updatedAt = r.GetString(4);
            var levels = JsonSerializer.Deserialize<List<LevelTierDto>>(json, LevelJsonOptions);
            if (levels is { Count: > 0 })
            {
                var loaded = new LevelProgressionConfigDto(rev, maxLv, levels, updatedBy, updatedAt);
                _cachedLevelConfig = loaded;
                return loaded;
            }
        }

        var fallback = BuildDefaultLevelProgressionConfig();
        _cachedLevelConfig = fallback;
        return fallback;
    }

    public async Task<(bool Ok, string Message, LevelProgressionConfigDto? Saved)> SaveLevelProgressionConfigAsync(
        SaveLevelProgressionRequest req,
        string adminUsername,
        CancellationToken ct = default)
    {
        if (req.MaxLevel < MinMaxLevel || req.MaxLevel > MaxAllowedLevel)
            return (false, $"Cấp độ tối đa phải nằm trong khoảng {MinMaxLevel}..{MaxAllowedLevel}.", null);

        if (req.Levels == null || req.Levels.Count != req.MaxLevel)
            return (false, $"Danh sách cấp độ phải có đúng {req.MaxLevel} dòng (từ cấp 1 đến cấp {req.MaxLevel}).", null);

        var cleaned = new List<LevelTierDto>(req.MaxLevel);
        int prevXp = -1;
        for (int i = 0; i < req.MaxLevel; i++)
        {
            var row = req.Levels[i];
            int expectedLv = i + 1;
            if (row.Level != expectedLv)
                return (false, $"Dòng thứ {expectedLv} phải có Level = {expectedLv}.", null);

            int xp = expectedLv == 1 ? 0 : row.XpRequired;
            if (xp < 0 || xp > 100_000_000)
                return (false, $"XP ở cấp {expectedLv} không hợp lệ (0..100,000,000).", null);
            if (expectedLv > 1 && xp <= prevXp)
                return (false, $"XP ở cấp {expectedLv} ({xp:N0}) phải lớn hơn cấp {expectedLv - 1} ({prevXp:N0}).", null);
            prevXp = xp;

            if (double.IsNaN(row.HpBonusPct) || row.HpBonusPct < 0 || row.HpBonusPct > 500)
                return (false, $"+HP% ở cấp {expectedLv} phải trong 0..500.", null);
            if (double.IsNaN(row.ShieldBonusPct) || row.ShieldBonusPct < 0 || row.ShieldBonusPct > 500)
                return (false, $"+Giáp% ở cấp {expectedLv} phải trong 0..500.", null);
            if (double.IsNaN(row.DamageBonusPct) || row.DamageBonusPct < 0 || row.DamageBonusPct > 500)
                return (false, $"+Sát thương% ở cấp {expectedLv} phải trong 0..500.", null);
            if (double.IsNaN(row.SpeedBonusPct) || row.SpeedBonusPct < 0 || row.SpeedBonusPct > 100)
                return (false, $"+Tốc độ% ở cấp {expectedLv} phải trong 0..100.", null);
            if (row.CoinReward < 0 || row.CoinReward > 10_000_000)
                return (false, $"Thưởng Xu ở cấp {expectedLv} phải trong 0..10,000,000.", null);
            if (row.DiamondReward < 0 || row.DiamondReward > 100_000)
                return (false, $"Thưởng Kim Cương ở cấp {expectedLv} phải trong 0..100,000.", null);

            string title = SanitizePlainText(row.Title, 40);
            if (string.IsNullOrEmpty(title)) title = $"Cấp {expectedLv}";

            cleaned.Add(new LevelTierDto(
                expectedLv,
                xp,
                Math.Round(row.HpBonusPct, 1),
                Math.Round(row.ShieldBonusPct, 1),
                Math.Round(row.DamageBonusPct, 1),
                Math.Round(row.SpeedBonusPct, 1),
                row.CoinReward,
                row.DiamondReward,
                title));
        }

        string nowUtc = DateTime.UtcNow.ToString("O");
        string json = JsonSerializer.Serialize(cleaned, LevelJsonOptions);
        int nextRevision = 1;

        await using DbConnection conn = await _db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(ct);

        await using (DbCommand readRev = conn.CreateCommand())
        {
            readRev.Transaction = tx;
            readRev.CommandText = $"SELECT Revision FROM {_db.T("level_progression_config")} WHERE ConfigKey = @key;";
            P(readRev, "@key", DefaultLevelConfigKey);
            object? existing = await readRev.ExecuteScalarAsync(ct);
            if (existing != null && existing != DBNull.Value)
            {
                nextRevision = Convert.ToInt32(existing) + 1;
                await using DbCommand upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = $@"
                    UPDATE {_db.T("level_progression_config")}
                    SET Revision = @rev, MaxLevel = @maxLv, LevelsJson = @json, UpdatedBy = @by, UpdatedAtUtc = @at
                    WHERE ConfigKey = @key;";
                P(upd, "@rev", nextRevision);
                P(upd, "@maxLv", req.MaxLevel);
                P(upd, "@json", json);
                P(upd, "@by", adminUsername);
                P(upd, "@at", nowUtc);
                P(upd, "@key", DefaultLevelConfigKey);
                await upd.ExecuteNonQueryAsync(ct);
            }
            else
            {
                await using DbCommand ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = $@"
                    INSERT INTO {_db.T("level_progression_config")} (ConfigKey, Revision, MaxLevel, LevelsJson, UpdatedBy, UpdatedAtUtc)
                    VALUES (@key, @rev, @maxLv, @json, @by, @at);";
                P(ins, "@key", DefaultLevelConfigKey);
                P(ins, "@rev", nextRevision);
                P(ins, "@maxLv", req.MaxLevel);
                P(ins, "@json", json);
                P(ins, "@by", adminUsername);
                P(ins, "@at", nowUtc);
                await ins.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);

        var saved = new LevelProgressionConfigDto(nextRevision, req.MaxLevel, cleaned, adminUsername, nowUtc);
        _cachedLevelConfig = saved;
        return (true, $"Đã lưu cấu hình Cấp độ (Max Lv.{req.MaxLevel}, Rev #{nextRevision}).", saved);
    }
}
