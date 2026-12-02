using System.Globalization;
using System.Text.RegularExpressions;
using SkyBattle3D.Api.Data;
using SkyBattle3D.Network;
using SkyBattle3D.Updates;

namespace SkyBattle3D.Api.Services;

public sealed class NoticeFailure(int status,string message):Exception(message)
{
    public int Status { get; } = status;
}

public sealed class GameNoticeService(GameRepository repository,TimeProvider clock)
{
    private sealed record Cache(GameNoticeSettings Settings,DateTimeOffset Until);
    private Cache? _cache;
    private readonly SemaphoreSlim _gate = new(1,1);

    public async Task<GameNoticeSettings> GetSettingsAsync(CancellationToken ct)
    {
        var cached=Volatile.Read(ref _cache);
        if(cached!=null && clock.GetUtcNow()<cached.Until) return cached.Settings;
        await _gate.WaitAsync(ct);
        try
        {
            cached=_cache;
            if(cached!=null && clock.GetUtcNow()<cached.Until) return cached.Settings;
            var settings=await repository.GetGameNoticesAsync(ct);
            Volatile.Write(ref _cache,new(settings,clock.GetUtcNow().AddSeconds(5)));
            return settings;
        }
        finally { _gate.Release(); }
    }

    public async Task<GamePublicStatus> GetStatusAsync(string? version,CancellationToken ct) =>
        Evaluate(await GetSettingsAsync(ct),clock.GetUtcNow(),version);

    public async Task<GameNoticeSettings> SaveAsync(GameNoticeSettings request,string actor,string ip,CancellationToken ct)
    {
        var previous=await repository.GetGameNoticesAsync(ct);
        if(request.Revision!=previous.Revision) throw new NoticeFailure(409,"Có người vừa sửa cấu hình. Hãy tải lại trước khi lưu.");
        if(request.Notices==null || request.Notices.Length>20 || request.Release==null)
            throw new NoticeFailure(400,"Tối đa 20 thông báo và cần có cấu hình phiên bản.");
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var notices=new List<GameNotice>();
        foreach(var notice in request.Notices)
        {
            if(notice==null || notice.Id==null || !Regex.IsMatch(notice.Id,"^[a-zA-Z0-9_-]{1,64}$") || !ids.Add(notice.Id))
                throw new NoticeFailure(400,"Mã thông báo không hợp lệ hoặc bị trùng.");
            if(notice.Kind is not ("Info" or "Update" or "Maintenance") || notice.Priority is <0 or >100 ||
                (notice.BlockNewJoins && notice.Kind!="Maintenance"))
                throw new NoticeFailure(400,"Loại hoặc độ ưu tiên thông báo chưa đúng. Chỉ bảo trì được chặn vào trận.");
            string? start=Date(notice.StartsAtUtc),end=Date(notice.EndsAtUtc);
            if(start!=null && end!=null && DateTimeOffset.Parse(start)>=DateTimeOffset.Parse(end))
                throw new NoticeFailure(400,"Giờ kết thúc phải sau giờ bắt đầu.");
            var old=previous.Notices.FirstOrDefault(n=>n.Id==notice.Id);
            var clean=notice with {Revision=old?.Revision??0,Title=Text(notice.Title,100,false),Body=Text(notice.Body,2000,true),
                StartsAtUtc=start,EndsAtUtc=end};
            if(clean.Title.Length==0 || clean.Body.Length==0) throw new NoticeFailure(400,"Thông báo cần tiêu đề và nội dung.");
            if(old!=clean) clean=clean with {Revision=(old?.Revision??0)+1};
            notices.Add(clean);
        }
        var release=request.Release with {LatestVersion=Text(request.Release.LatestVersion,100,false),
            MinimumOnlineVersion=Text(request.Release.MinimumOnlineVersion,100,false),
            DownloadUrl=Text(request.Release.DownloadUrl,500,false),Notes=Text(request.Release.Notes,2000,true),
            ManifestUrl=Text(request.Release.ManifestUrl,500,false)};
        var latest=ReleaseVersion.Parse(release.LatestVersion);
        var minimum=ReleaseVersion.Parse(release.MinimumOnlineVersion);
        if((release.Enabled && latest==null) || (release.LatestVersion.Length>0 && latest==null) ||
            (release.MinimumOnlineVersion.Length>0 && (minimum==null || latest==null || minimum.CompareTo(latest)>0)))
            throw new NoticeFailure(400,"Phiên bản cần dạng 1.1.0 hoặc 1.1.0-rc.18; phiên bản tối thiểu không được lớn hơn bản mới nhất.");
        if(!GameNoticeLinks.IsTrustedReleaseUrl(release.DownloadUrl))
            throw new NoticeFailure(400,"Liên kết tải phải thuộc trang Releases chính thức của SkyBattle trên GitHub.");
        if(release.AutoUpdateEnabled)
        {
            if(!release.Enabled || !UpdateTrust.IsManifestUrl(release.ManifestUrl))
                throw new NoticeFailure(400,"Tự cập nhật cần bật phiên bản và có manifest đã ký trên GitHub Releases chính thức.");
            try
            {
                var manifest=UpdateTrust.Verify(await ReleaseTransport.EnvelopeAsync(release.ManifestUrl,ct));
                if(manifest.Version!=release.LatestVersion)throw new InvalidDataException("Wrong release version.");
            }
            catch(Exception error) when(error is HttpRequestException or System.Security.Cryptography.CryptographicException or
                System.Text.Json.JsonException or InvalidDataException or FormatException || error is OperationCanceledException && !ct.IsCancellationRequested)
            {throw new NoticeFailure(400,"Chưa xác minh được chữ ký hoặc manifest không đúng bản công bố. Kiểm tra file phát hành trước khi bật tự cập nhật.");}
        }
        var saved=new GameNoticeSettings(previous.Revision+1,notices.ToArray(),release,actor,clock.GetUtcNow().ToString("O"));
        if(!await repository.SaveGameNoticesAsync(saved,actor,ip,ct))
            throw new NoticeFailure(409,"Cấu hình đã đổi. Hãy tải lại, kiểm tra rồi lưu.");
        Volatile.Write(ref _cache,null);
        return saved;
    }

    private static string Text(string? text,int max,bool multiline)
    {
        text=(text??"").Trim();
        if(text.Length>max || text.Any(c=>char.IsControl(c) && !(multiline && c is '\n' or '\r' or '\t')))
            throw new NoticeFailure(400,$"Nội dung vượt {max} ký tự hoặc chứa ký tự điều khiển.");
        return text;
    }
    private static string? Date(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)) return null;
        // Require an explicit timezone; browser-local input must first be converted to ISO UTC.
        if(!Regex.IsMatch(value,@"(?:Z|[+-]\d{2}:\d{2})$",RegexOptions.IgnoreCase) ||
            !DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out var result))
            throw new NoticeFailure(400,"Thời gian phải có múi giờ và đúng định dạng ISO.");
        return result.ToUniversalTime().ToString("O");
    }

    public static GamePublicStatus Evaluate(GameNoticeSettings settings,DateTimeOffset now,string? version)
    {
        bool Started(GameNotice notice)=>notice.StartsAtUtc==null || DateTimeOffset.Parse(notice.StartsAtUtc)<=now;
        var active=settings.Notices.Where(n=>n.Enabled && (n.EndsAtUtc==null || DateTimeOffset.Parse(n.EndsAtUtc)>now) &&
            (Started(n) || (n.Kind=="Maintenance" && DateTimeOffset.Parse(n.StartsAtUtc!)<=now.AddHours(24))))
            .OrderByDescending(n=>n.BlockNewJoins && Started(n)).ThenByDescending(n=>n.Priority).ThenBy(n=>n.Id,StringComparer.Ordinal).ToArray();
        var blocking=active.FirstOrDefault(n=>n.BlockNewJoins && Started(n));
        var installed=ReleaseVersion.Parse(version);
        var latest=ReleaseVersion.Parse(settings.Release.LatestVersion);
        var minimum=ReleaseVersion.Parse(settings.Release.MinimumOnlineVersion);
        bool required=settings.Release.Enabled && minimum!=null && (installed==null || installed.CompareTo(minimum)<0);
        bool available=settings.Release.Enabled && latest!=null && (installed==null || installed.CompareTo(latest)<0);
        string? reason=blocking!=null ? $"Đang bảo trì: {blocking.Title}. {blocking.Body}" : required
            ? $"Cần cập nhật game lên {settings.Release.MinimumOnlineVersion} trở lên để chơi online." : null;
        return new(now.ToString("O"),30,active,settings.Release,available,required,blocking!=null,blocking==null && !required,reason);
    }
}
