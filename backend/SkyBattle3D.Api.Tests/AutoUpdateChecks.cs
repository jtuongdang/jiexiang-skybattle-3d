using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SkyBattle3D.Api.Data;
using SkyBattle3D.Api.Services;
using SkyBattle3D.Network;
using SkyBattle3D.Updates;

internal static class AutoUpdateChecks
{
    public static async Task Run()
    {
        void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("AUTO UPDATE QA: "+label);}
        async Task Reject(Func<Task> action)
        {try{await action();throw new Exception("Expected update rejection");}catch(Exception error)when(error is CryptographicException or InvalidDataException or NoticeFailure or UpdateRollbackException) {}}
        string root=Path.GetFullPath("builds/auto-update/20261202/fixtures/"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        using var key=RSA.Create(3072);var anchors=new Dictionary<string,string>{{"test",Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())}};
        string Sign(ReleaseManifest manifest)
        {
            byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(manifest,UpdateJson.Default.ReleaseManifest);
            return JsonSerializer.Serialize(new SignedRelease("test",Convert.ToBase64String(bytes),Convert.ToBase64String(key.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pss))),UpdateJson.Default.SignedRelease);
        }
        void Installation(string directory,string version)
        {
            Directory.CreateDirectory(directory);File.WriteAllText(Path.Combine(directory,"SkyBattle3D.exe"),version);
            File.WriteAllText(Path.Combine(directory,UpdateInstall.Marker),JsonSerializer.Serialize(new InstallMarker("SkyBattle3D",version,"windows-x64"),UpdateJson.Default.InstallMarker));
        }
        var next=Path.Combine(root,"next","SkyBattle3D");Installation(next,"1.1.0");
        string archive=Path.Combine(root,"release.zip");ZipFile.CreateFromDirectory(Path.GetDirectoryName(next)!,archive);
        var asset=new ReleaseAsset("windows-x64",GameNoticeLinks.ReleasesUrl+"/download/v1.1.0/SkyBattle3D-1.1.0-windows-x64.zip",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive))).ToLowerInvariant(),new FileInfo(archive).Length);
        var manifest=new ReleaseManifest(1,"1.1.0","v1.1.0",DateTimeOffset.UtcNow.ToString("O"),[asset]);
        string envelope=Sign(manifest);
        Check(UpdateTrust.Verify(envelope,anchors).Version=="1.1.0","trusted RSA-PSS signature accepts the exact release payload");
        var signed=JsonSerializer.Deserialize(envelope,UpdateJson.Default.SignedRelease)!;
        string altered=JsonSerializer.Serialize(signed with {Payload=Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{}"))},UpdateJson.Default.SignedRelease);
        await Reject(()=>Task.Run(()=>UpdateTrust.Verify(altered,anchors)));
        await Reject(()=>Task.Run(()=>UpdateTrust.Verify(envelope,new Dictionary<string,string>())));
        await Reject(()=>Task.Run(()=>UpdateTrust.Verify(Sign(manifest with {Assets=[asset with {Url="https://evil.invalid/game.zip"}]}),anchors)));
        Check(true,"changed payloads, unknown signers and unrelated download origins are rejected");
        string installed=Path.Combine(root,"install","SkyBattle3D");Installation(installed,"1.0.0");File.WriteAllText(Path.Combine(installed,"local-note.txt"),"keep");
        string stage=UpdateInstall.Extract(archive,manifest,asset,Path.Combine(root,"stage-good"));
        string backup=await UpdateInstall.SwapAsync(installed,stage,manifest,asset,exe=>Task.FromResult(File.ReadAllText(exe)=="1.1.0"),default);
        Check(File.ReadAllText(Path.Combine(installed,"SkyBattle3D.exe"))=="1.1.0" && File.ReadAllText(Path.Combine(backup,"local-note.txt"))=="keep",
            "successful swap uses the new game and retains the complete previous folder");
        string rollback=Path.Combine(root,"rollback","SkyBattle3D");Installation(rollback,"1.0.0");
        stage=UpdateInstall.Extract(archive,manifest,asset,Path.Combine(root,"stage-bad-health"));
        await Reject(()=>UpdateInstall.SwapAsync(rollback,stage,manifest,asset,_=>Task.FromResult(false),default));
        Check(File.ReadAllText(Path.Combine(rollback,"SkyBattle3D.exe"))=="1.0.0","startup failure restores the previous installation");
        string bad=Path.Combine(root,"bad.zip");File.Copy(archive,bad);using(var stream=new FileStream(bad,FileMode.Open,FileAccess.Write)){stream.Position=10;stream.WriteByte(0xff);}
        await Reject(()=>Task.Run(()=>UpdateInstall.Extract(bad,manifest,asset,Path.Combine(root,"hash-bad"))));
        foreach(string unsafeName in new[]{"SkyBattle3D/../escaped.txt","SkyBattle3D/link","SkyBattle3D/C:stream"})
        {
            string file=Path.Combine(root,Guid.NewGuid()+".zip");
            using(var zip=ZipFile.Open(file,ZipArchiveMode.Create))
            {var entry=zip.CreateEntry(unsafeName);if(unsafeName.EndsWith("link"))entry.ExternalAttributes=unchecked((int)0xa1ff0000);using var output=new StreamWriter(entry.Open());output.Write("outside");}
            var malicious=asset with {SizeBytes=new FileInfo(file).Length,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))};
            await Reject(()=>Task.Run(()=>UpdateInstall.Extract(file,manifest,malicious,Path.Combine(root,Guid.NewGuid().ToString("N")))));
        }
        Check(!File.Exists(Path.Combine(root,"escaped.txt")),"hash corruption, traversal, symlinks and alternate streams never reach the installation");
        stage=UpdateInstall.Extract(archive,manifest,asset,Path.Combine(root,"same-version"));
        await Reject(()=>UpdateInstall.SwapAsync(installed,stage,manifest,asset,_=>Task.FromResult(true),default));
        Check(true,"replayed or older releases cannot replace the current version");

        var config=new ConfigurationBuilder().Build();
        var db=new DbConnectionFactory(new DatabaseOptions {Provider=DatabaseProviderKind.Sqlite,ConnectionString="Data Source="+Path.Combine(root,"qa.db"),
            TablePrefix="upqa_",ContentRootPath=Path.GetFullPath("backend/SkyBattle3D.Api")});
        await DatabaseMigrator.InitializeAndSeedAsync(db,NullLogger.Instance);
        var repo=new GameRepository(db,new PlayerAuthSettings(config,new TestEnvironment()));
        var one=new PlayerDeviceRegistration(new string('a',64),new string('b',64),"iOS");
        var first=await repo.SignInEmailPlayerAsync("versionqa@example.invalid",one,default);string token1=first.PlayerToken+"."+one.DeviceProof;
        var two=new PlayerDeviceRegistration(new string('c',64),new string('d',64),"iOS");
        var second=await repo.SignInEmailPlayerAsync("versionqa@example.invalid",two,default);string token2=second.PlayerToken+"."+two.DeviceProof;
        var initial=await repo.ListClientVersionsAsync(null,null,null,false,1,default);
        Check(initial.Count==2 && initial.All(r=>r.Version=="unknown"),"known devices that never report are explicitly listed as unknown");
        var report=new ClientVersionReport("1.0.0","Downloading","1.1.0",50,null);
        Check(await repo.ReportClientVersionAsync(token1,report,default) && await repo.ReportClientVersionAsync(token2,report with {Version="1.1.0",UpdateState="Updated",ProgressPercent=100},default),
            "authenticated devices report separately under the same account");
        await repo.ReportClientVersionAsync(token1,report with {Version="1.1.0",UpdateState="Updated",ProgressPercent=100},default);
        var rows=await repo.ListClientVersionsAsync("versionqa@example.invalid","1.1.0",null,true,1,default);
        Check(rows.Count==2 && rows.Single(r=>r.DeviceCode==one.DeviceCode).PreviousVersion=="1.0.0" && rows.All(r=>r.PlayerId==first.Profile.Player.PlayerId),
            "account/device mapping, previous version, search and recent-report filter persist correctly");
        Check(!await repo.ReportClientVersionAsync("invented",report,default),"invalid tokens cannot create version records");
        await Reject(()=>repo.ReportClientVersionAsync(token1,report with {ProgressPercent=101},default));
        await repo.ReviewDeviceAccessAsync(second.Profile.Device!.AccessId,new("Revoked","Approved","QA"),"qa","",default);
        Check(!await repo.ReportClientVersionAsync(token2,report,default),"revoked sessions cannot update another report");
        Check(await repo.DeletePlayerAccountAsync(token1,default) && (await repo.ListClientVersionsAsync(null,null,null,false,1,default)).Count==0,
            "account deletion removes its version telemetry");
        Console.WriteLine("AUTO UPDATE QA PASS — signed metadata, hostile archives, atomic swap/rollback and authenticated device versions");
    }
}
