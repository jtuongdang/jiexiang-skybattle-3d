using System.Data;
using SkyBattle3D.Api.Services;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Data;

public sealed record ClientVersionReport(string Version,string UpdateState,string? TargetVersion,int ProgressPercent,string? ErrorCode);
public sealed record AdminClientVersion(string PlayerId,string Callsign,string? Email,string DeviceCode,string Platform,
    string Version,string? PreviousVersion,string UpdateState,string? TargetVersion,int ProgressPercent,string? ErrorCode,
    string FirstSeenAtUtc,string LastSeenAtUtc);

public sealed partial class GameRepository
{
    public async Task<bool> ReportClientVersionAsync(string? token,ClientVersionReport report,CancellationToken ct)
    {
        if(string.IsNullOrEmpty(token)) return false;
        if((report.Version!="unknown" && ReleaseVersion.Parse(report.Version)==null) ||
            (report.TargetVersion!=null && ReleaseVersion.Parse(report.TargetVersion)==null) ||
            report.UpdateState is not ("Idle" or "Checking" or "Downloading" or "Ready" or "Applying" or "Updated" or "Failed" or "Unavailable") ||
            report.ProgressPercent is <0 or >100 || report.ErrorCode is not (null or "network" or "signature" or "download" or "install" or "rollback" or "permissions" or "unsupported"))
            throw new NoticeFailure(400,"Thông tin phiên bản hoặc trạng thái cập nhật chưa hợp lệ.");
        await using var conn=await _db.OpenConnectionAsync(ct);
        await using var tx=await conn.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var player=await ReadPlayerByTokenInternalAsync(conn,tx,token,ct,allowUnnamed:true,allowDeviceReview:true);
        if(player==null) return false;
        string hash=AdminAuthService.Sha256Hex(token);
        var device=await ReadDeviceSessionAsync(conn,tx,hash,ct);
        if(device!=null && device.Status is not ("Approved" or "Pending")) return false;
        string code=device?.DeviceCode??AdminAuthService.Sha256Hex("legacy:"+hash),platform=device?.Platform??"Other";
        await using var command=conn.CreateCommand(); command.Transaction=tx;
        command.CommandText=$@"UPDATE {_db.T("client_versions")} SET PreviousVersion=CASE WHEN Version<>@version THEN Version ELSE PreviousVersion END,
            Version=@version,Platform=@platform,UpdateState=@state,TargetVersion=@target,ProgressPercent=@progress,
            ErrorCode=@error,LastSeenAtUtc=@now WHERE PlayerId=@pid AND DeviceCode=@code;";
        P(command,"@pid",player.PlayerId);P(command,"@code",code);P(command,"@platform",platform);
        P(command,"@version",report.Version);P(command,"@state",report.UpdateState);
        P(command,"@target",(object?)report.TargetVersion??DBNull.Value);P(command,"@progress",report.ProgressPercent);
        P(command,"@error",(object?)report.ErrorCode??DBNull.Value);P(command,"@now",DateTimeOffset.UtcNow.ToString("O"));
        if(await command.ExecuteNonQueryAsync(ct)==0)
        {
            command.CommandText=$@"INSERT INTO {_db.T("client_versions")}
                (PlayerId,DeviceCode,Platform,Version,UpdateState,TargetVersion,ProgressPercent,ErrorCode,FirstSeenAtUtc,LastSeenAtUtc)
                VALUES(@pid,@code,@platform,@version,@state,@target,@progress,@error,@now,@now);";
            await command.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);return true;
    }

    public async Task<IReadOnlyList<AdminClientVersion>> ListClientVersionsAsync(string? query,string? version,string? state,bool online,int page,CancellationToken ct)
    {
        await using var conn=await _db.OpenConnectionAsync(ct);await using var command=conn.CreateCommand();
        string paging=_db.Options.Provider==DatabaseProviderKind.SqlServer?"OFFSET @offset ROWS FETCH NEXT 51 ROWS ONLY":"LIMIT 51 OFFSET @offset";
        command.CommandText=$@"WITH known AS (
            SELECT PlayerId,DeviceCode,MAX(Platform) Platform,MIN(RequestedAtUtc) FirstSeenAtUtc,MAX(LastSeenAtUtc) LastSeenAtUtc
            FROM {_db.T("player_devices")} GROUP BY PlayerId,DeviceCode), clients AS (
            SELECT PlayerId,DeviceCode,Platform,Version,PreviousVersion,UpdateState,TargetVersion,ProgressPercent,ErrorCode,FirstSeenAtUtc,LastSeenAtUtc
            FROM {_db.T("client_versions")}
            UNION ALL SELECT d.PlayerId,d.DeviceCode,d.Platform,'unknown',NULL,'Unavailable',NULL,0,NULL,d.FirstSeenAtUtc,d.LastSeenAtUtc
            FROM known d WHERE NOT EXISTS(SELECT 1 FROM {_db.T("client_versions")} c WHERE c.PlayerId=d.PlayerId AND c.DeviceCode=d.DeviceCode))
            SELECT v.PlayerId,p.Callsign,g.Email,v.DeviceCode,v.Platform,v.Version,v.PreviousVersion,
            v.UpdateState,v.TargetVersion,v.ProgressPercent,v.ErrorCode,v.FirstSeenAtUtc,v.LastSeenAtUtc
            FROM clients v JOIN {_db.T("players")} p ON p.PlayerId=v.PlayerId
            LEFT JOIN {_db.T("player_google")} g ON g.PlayerId=v.PlayerId
            WHERE (@q='' OR p.Callsign LIKE @like OR g.Email LIKE @like OR v.PlayerId LIKE @like OR v.DeviceCode LIKE @like)
            AND (@version='' OR v.Version=@version) AND (@state='' OR v.UpdateState=@state)
            AND (@online=0 OR (v.Version<>'unknown' AND v.LastSeenAtUtc>@recent))
            ORDER BY v.LastSeenAtUtc DESC,v.PlayerId,v.DeviceCode {paging};";
        string search=(query??"").Trim();if(search.Length>160)search=search[..160];
        P(command,"@q",search);P(command,"@like","%"+search+"%");P(command,"@version",version??"");P(command,"@state",state??"");
        P(command,"@online",online?1:0);P(command,"@recent",DateTimeOffset.UtcNow.AddMinutes(-2).ToString("O"));
        P(command,"@offset",(Math.Clamp(page,1,100000)-1)*50);
        var entries=new List<AdminClientVersion>();await using var reader=await command.ExecuteReaderAsync(ct);
        string? Value(int i)=>reader.IsDBNull(i)?null:reader.GetString(i);
        while(await reader.ReadAsync(ct)) entries.Add(new(reader.GetString(0),reader.GetString(1),Value(2),reader.GetString(3),
            reader.GetString(4),reader.GetString(5),Value(6),reader.GetString(7),Value(8),reader.GetInt32(9),Value(10),reader.GetString(11),reader.GetString(12)));
        return entries;
    }
}
