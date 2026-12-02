using System.Data;
using System.Text.Json;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Data;

public sealed partial class GameRepository
{
    private static readonly JsonSerializerOptions NoticeJson = new(JsonSerializerDefaults.Web);

    public async Task<GameNoticeSettings> GetGameNoticesAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT Revision,NoticesJson,ReleaseJson,UpdatedBy,UpdatedAtUtc FROM {_db.T("game_notices")} WHERE ConfigKey='main';";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Game notices migration is missing.");
        return new(reader.GetInt32(0), JsonSerializer.Deserialize<GameNotice[]>(reader.GetString(1),NoticeJson)!,
            JsonSerializer.Deserialize<GameReleasePolicy>(reader.GetString(2),NoticeJson)!, reader.GetString(3),reader.GetString(4));
    }

    public async Task<bool> SaveGameNoticesAsync(GameNoticeSettings value, string actor, string ip, CancellationToken ct)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"UPDATE {_db.T("game_notices")} SET Revision=@next,NoticesJson=@notices,
            ReleaseJson=@release,UpdatedBy=@actor,UpdatedAtUtc=@now WHERE ConfigKey='main' AND Revision=@previous;";
        P(cmd,"@next",value.Revision); P(cmd,"@previous",value.Revision-1);
        P(cmd,"@notices",JsonSerializer.Serialize(value.Notices,NoticeJson));
        P(cmd,"@release",JsonSerializer.Serialize(value.Release,NoticeJson));
        P(cmd,"@actor",actor); P(cmd,"@now",value.UpdatedAtUtc);
        if (await cmd.ExecuteNonQueryAsync(ct)!=1) { await tx.RollbackAsync(ct); return false; }
        await WriteAdminAuditAsync(conn,tx,actor,"PublishGameNotices","GameNotices","main",
            "Công bố thông báo, lịch bảo trì và chính sách phiên bản",true,$"Revision {value.Revision}",
            new {value.Revision, value.Notices, value.Release},ip,ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
