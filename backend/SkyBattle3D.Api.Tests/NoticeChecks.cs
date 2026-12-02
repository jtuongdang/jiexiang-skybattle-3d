using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SkyBattle3D.Api.Data;
using SkyBattle3D.Api.Services;
using SkyBattle3D.Network;

internal static class NoticeChecks
{
    public static async Task Run()
    {
        void Check(bool ok,string label) {if(!ok)throw new Exception(label);Console.WriteLine("NOTICE QA: "+label);}
        async Task Reject(Func<Task> call,int status)
        {
            try {await call();throw new Exception("Expected rejection "+status);}
            catch(NoticeFailure failure) when(failure.Status==status) { }
        }
        string scratch=Path.Combine(Path.GetTempPath(),"skybattle-notice-qa-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var configuration=new ConfigurationBuilder().Build();
        var db=new DbConnectionFactory(new DatabaseOptions {Provider=DatabaseProviderKind.Sqlite,
            ConnectionString="Data Source="+Path.Combine(scratch,"test.db"),TablePrefix="nqa_",
            ContentRootPath=Path.GetFullPath("backend/SkyBattle3D.Api")});
        await DatabaseMigrator.InitializeAndSeedAsync(db,NullLogger.Instance);
        var repository=new GameRepository(db,new PlayerAuthSettings(configuration,new TestEnvironment()));
        var clock=new TestClock();
        var service=new GameNoticeService(repository,clock);
        var initial=await service.GetSettingsAsync(default);
        Check(initial.Revision==0 && (await service.GetStatusAsync(null,default)).OnlineAvailable,"fresh migration leaves online play available");
        DateTimeOffset now=clock.GetUtcNow();
        var maintenance=new GameNotice("scheduled",0,"Maintenance","Bảo trì thử nghiệm","Không nhận trận mới.",true,true,true,90,
            now.AddMinutes(10).ToString("O"),now.AddMinutes(20).ToString("O"));
        var future=new GameNotice("future",0,"Info","Thông báo sau","Nội dung",true,true,false,50,
            now.AddMinutes(30).ToString("O"),null);
        var saved=await service.SaveAsync(initial with {Notices=[maintenance,future]},"qa","127.0.0.1",default);
        var status=await service.GetStatusAsync("1.1.0-rc.17",default);
        Check(status.OnlineAvailable && status.Notices.Length==1,"scheduled maintenance is visible ahead without blocking early");
        clock.Advance(600);
        Check((await service.GetStatusAsync("1.1.0",default)).MaintenanceActive,"maintenance blocks exactly at start time");
        clock.Advance(600);
        Check((await service.GetStatusAsync("1.1.0",default)).OnlineAvailable,"maintenance stops exactly at end time");
        await Reject(()=>service.SaveAsync(initial,"qa","",default),409);
        Check(true,"stale admin revision cannot overwrite a published configuration");
        int revision=saved.Notices[0].Revision;
        saved=await service.SaveAsync(saved,"qa","",default);
        Check(saved.Notices[0].Revision==revision,"saving unchanged text does not retrigger the notice popup");
        saved=await service.SaveAsync(saved with {Notices=[saved.Notices[0] with {Body="Nội dung đã sửa"}]},"qa","",default);
        Check(saved.Notices[0].Revision==revision+1,"editing a notice creates a new read revision");
        var release=new GameReleasePolicy(true,"1.1.0","1.1.0-rc.18",GameNoticeLinks.ReleasesUrl,"Các thay đổi mới");
        saved=await service.SaveAsync(saved with {Release=release},"qa","",default);
        Check((await service.GetStatusAsync("1.1.0-rc.17",default)).UpdateRequired,"older installed release is blocked from online");
        status=await service.GetStatusAsync("1.1.0-rc.18",default);
        Check(!status.UpdateRequired && status.UpdateAvailable,"minimum supported release receives an optional update");
        Check((await service.GetStatusAsync("1.1.0",default)).OnlineAvailable &&
            !(await service.GetStatusAsync("1.1.0",default)).UpdateAvailable,"current release is accepted without a redundant update prompt");
        Check((await service.GetStatusAsync(null,default)).UpdateRequired,"missing client version cannot bypass the minimum policy");
        Check(ReleaseVersion.Parse("1.1.0-rc.9")!.CompareTo(ReleaseVersion.Parse("1.1.0-rc.10"))<0 &&
            ReleaseVersion.Parse("1.1.0")!.CompareTo(ReleaseVersion.Parse("1.1.0-rc.99"))>0 &&
            ReleaseVersion.Parse("1.01.0")==null && ReleaseVersion.Parse("1.1.0-rc.01")==null,
            "semantic ordering handles numeric prereleases and rejects malformed versions");
        await Reject(()=>service.SaveAsync(saved with {Release=release with {MinimumOnlineVersion="2.0.0"}},"qa","",default),400);
        await Reject(()=>service.SaveAsync(saved with {Release=release with {DownloadUrl="https://github.com.evil.invalid/download"}},"qa","",default),400);
        await Reject(()=>service.SaveAsync(saved with {Notices=[maintenance with {StartsAtUtc="2026-12-02T18:00:00"}]},"qa","",default),400);
        await Reject(()=>service.SaveAsync(saved with {Notices=[maintenance with {Kind="Info"}]},"qa","",default),400);
        Check(true,"invalid release URLs, impossible version policies and ambiguous schedules are rejected");
        var restarted=new GameNoticeService(repository,clock);
        Check((await restarted.GetSettingsAsync(default)).Revision==saved.Revision &&
            (await repository.GetAuditLogsAsync(100)).Any(a=>a.Action=="PublishGameNotices"),
            "published settings survive service restart and retain an audit record");
        var tickets=new PlayerJoinTickets();
        string ticket=tickets.Issue("session",clientVersion:"1.1.0-rc.17")!;
        Check(tickets.Redeem(ticket,null,null)?.ClientVersion=="1.1.0-rc.17","the issued client version is bound to its one-use join ticket");
        Console.WriteLine("NOTICE QA PASS — scheduling, versions, immutable read revisions, validation, persistence and tickets");
    }
}
