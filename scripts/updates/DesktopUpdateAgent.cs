using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Network;
using FileAccess=System.IO.FileAccess;

namespace SkyBattle3D.Updates;

public sealed record ClientRuntimeReport(string Version,string UpdateState,string? TargetVersion,int ProgressPercent,string? ErrorCode);
public sealed record UpdateProgress(string State,string? TargetVersion,int Percent,string? ErrorCode);

public partial class DesktopUpdateAgent : Node
{
    private static DesktopUpdateAgent? _instance;
    private static UpdateProgress _progress=new("Idle",null,0,null);
    public static UpdateProgress Progress=>Volatile.Read(ref _progress);
    private string _directory="",_target="",_helper="",_platform="",_installed="",_attempt="",_failed="";
    private Task? _work;
    private CancellationTokenSource? _download;
    private readonly CancellationTokenSource _lifetime=new();
    private Process? _helperProcess;
    private string? _presence;
    private DateTimeOffset _lastReport;
    private long _retryTicks;
    private readonly object _gate=new();
    private string _lastReportKey="";
    private bool _reporting;

    public static void Ensure(SceneTree tree)
    {
        if(GodotObject.IsInstanceValid(_instance) || DisplayServer.GetName()=="headless" || BackendEconomyClient.IsBackendDisabledByCli())return;
        _instance=new DesktopUpdateAgent {Name="DesktopUpdateAgent",ProcessMode=ProcessModeEnum.Always};
        tree.Root.CallDeferred(Node.MethodName.AddChild,_instance);
    }

    public override void _Ready()
    {
        _installed=BackendEconomyClient.InstalledReleaseVersion;
        _directory=ProjectSettings.GlobalizePath("user://updates");Directory.CreateDirectory(_directory);
        if(!OperatingSystem.IsWindows())File.SetUnixFileMode(_directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        _platform=OS.GetName()=="macOS"?"macOS":OS.GetName()=="Windows"?"windows-x64":"";
        try
        {
            _target=InstallRoot(OS.GetExecutablePath(),_platform);
            if(UpdateInstall.ReadMarker(_target,_platform).Version!=_installed)throw new InvalidDataException("Mixed installation versions.");
            string rid=_platform=="macOS"?(RuntimeInformation.ProcessArchitecture==Architecture.Arm64?"osx-arm64":"osx-x64"):"win-x64";
            _helper=Path.Combine(_target,_platform=="macOS"?"Contents/Resources/updater/"+rid:"updater",_platform=="macOS"?"SkyBattle3D.Updater":"SkyBattle3D.Updater.exe");
            if(!File.Exists(_helper))throw new IOException("Missing updater.");
            string probe=Path.Combine(Path.GetDirectoryName(_target)!,".skybattle-write-probe-"+Guid.NewGuid().ToString("N"));
            using(var file=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { }
            File.Delete(probe);
            string instances=Path.Combine(Path.GetDirectoryName(_target)!,".SkyBattle3D-instances");Directory.CreateDirectory(instances);
            _presence=Path.Combine(instances,System.Environment.ProcessId.ToString());
            File.WriteAllText(_presence,Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            CleanupCache();
            ReadResult();
        }
        catch(Exception error) {Set("Unavailable",null,0,error is UnauthorizedAccessException?"permissions":"unsupported");_helper="";}
        var timer=new Godot.Timer {WaitTime=10,Autostart=true};timer.Timeout+=async()=> {ReadResult();await Report();};AddChild(timer);
        _=Report();
    }

    public static string InstallRoot(string executable,string platform)
    {
        string folder=Path.GetDirectoryName(Path.GetFullPath(executable))!;
        return platform=="macOS"?Directory.GetParent(folder)!.Parent!.FullName:folder;
    }

    public static bool HandleHealthCheck(SceneTree tree)
    {
        var args=OS.GetCmdlineUserArgs();int index=Array.IndexOf(args,"--update-health-check");if(index<0)return false;
        try
        {
            if(index+2>=args.Length || args[index+1]!=BackendEconomyClient.InstalledReleaseVersion ||
                args[index+2].Length!=48 || !args[index+2].All(char.IsAsciiHexDigit))throw new InvalidDataException();
            string platform=OS.GetName()=="macOS"?"macOS":"windows-x64";
            var marker=UpdateInstall.ReadMarker(InstallRoot(OS.GetExecutablePath(),platform),platform);
            if(marker.Version!=args[index+1])throw new InvalidDataException();
            string folder=ProjectSettings.GlobalizePath("user://updates/health");Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,args[index+2]+".ok"),marker.Version);tree.Quit();
        }
        catch {tree.Quit(4);}
        return true;
    }

    public static void Observe(GameReleasePolicy policy)
    {
        var self=_instance;if(!GodotObject.IsInstanceValid(self) || !self!.IsInsideTree())return;
        self.Consider(policy);
    }

    private void Consider(GameReleasePolicy policy)
    {
        string identity=policy.LatestVersion+"|"+policy.ManifestUrl;
        if(!policy.Enabled || !policy.AutoUpdateEnabled || identity!=_attempt && _attempt.Length>0)
        {
            lock(_gate)
            {
                _download?.Cancel();
                // The helper can only apply after this game exits; cancelling it while we are alive cannot interrupt a swap.
                if(_helperProcess is {HasExited:false})_helperProcess.Kill();
            }
            if(!policy.Enabled || !policy.AutoUpdateEnabled) {if(Progress.State is "Checking" or "Downloading" or "Ready")Set("Idle",null,0,null);return;}
        }
        if(_helper.Length==0 || !UpdateTrust.IsManifestUrl(policy.ManifestUrl) || ReleaseVersion.Parse(_installed) is not { } installed ||
            ReleaseVersion.Parse(policy.LatestVersion) is not { } latest || latest.CompareTo(installed)<=0 || _failed==policy.LatestVersion ||
            _work is {IsCompleted:false} || DateTimeOffset.UtcNow.UtcTicks<Interlocked.Read(ref _retryTicks) || _attempt==identity && Progress.State=="Ready")return;
        _attempt=identity;_download?.Dispose();_download=new CancellationTokenSource();
        string root=_target,helper=_helper,directory=_directory,platform=_platform;int pid=System.Environment.ProcessId;
        long started=Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
        Set("Checking",policy.LatestVersion,0,null);
        _work=Task.Run(async()=>
        {
            try
            {
                string envelope=await ReleaseTransport.EnvelopeAsync(policy.ManifestUrl,_download.Token);
                var manifest=UpdateTrust.Verify(envelope);
                if(manifest.Version!=policy.LatestVersion)throw new CryptographicException("Release version mismatch.");
                var asset=manifest.Assets.Single(a=>a.Platform==platform);
                string package=Path.Combine(directory,"packages",manifest.Version);Directory.CreateDirectory(package);
                string archive=Path.Combine(package,"release.zip");
                Set("Downloading",manifest.Version,0,null);
                await ReleaseTransport.DownloadAsync(asset,archive,(done,total)=>Set("Downloading",manifest.Version,(int)(done*100/total),null),_download.Token);
                _download.Token.ThrowIfCancellationRequested();
                // Copy the verified, installed helper outside the folder that it will replace.
                string runner=Path.Combine(package,"runner");Directory.CreateDirectory(runner);
                string copied=Path.Combine(runner,Path.GetFileName(helper));File.Copy(helper,copied,true);
                if(!OperatingSystem.IsWindows())File.SetUnixFileMode(copied,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
                var plan=new ApplyPlan(envelope,archive,root,Path.Combine(package,"result.json"),pid,started);
                string planPath=Path.Combine(package,"plan.json");File.WriteAllText(planPath,JsonSerializer.Serialize(plan,UpdateJson.Default.ApplyPlan));
                var start=new ProcessStartInfo(copied) {UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("apply");start.ArgumentList.Add(planPath);
                lock(_gate)
                {
                    _download.Token.ThrowIfCancellationRequested();
                    _helperProcess=Process.Start(start)??throw new IOException("Updater did not start.");
                }
                Set("Ready",manifest.Version,100,null);
            }
            catch(OperationCanceledException) {Set("Idle",null,0,null);}
            catch(Exception error)
            {
                Interlocked.Exchange(ref _retryTicks,DateTimeOffset.UtcNow.AddMinutes(5).UtcTicks);
                Set("Failed",policy.LatestVersion,0,error is CryptographicException?"signature":error is HttpRequestException?"network":"download");
            }
        });
    }

    private static void Set(string state,string? version,int percent,string? error)=>Volatile.Write(ref _progress,new(state,version,percent,error));

    private void CleanupCache()
    {
        string root=Path.Combine(_directory,"packages");if(!Directory.Exists(root))return;
        foreach(string package in Directory.EnumerateDirectories(root))
        {
            try
            {
                string result=Path.Combine(package,"result.json");if(!File.Exists(result) || new FileInfo(result).Length>4096)continue;
                var value=JsonSerializer.Deserialize(File.ReadAllText(result),UpdateJson.Default.UpdateResult);
                if(value?.State!="Updated" || ReleaseVersion.Parse(value.Version) is not { } version ||
                    ReleaseVersion.Parse(_installed) is not { } installed || version.CompareTo(installed)>0)continue;
                File.Delete(Path.Combine(package,"release.zip"));File.Delete(Path.Combine(package,"plan.json"));
                string runner=Path.Combine(package,"runner");if(Directory.Exists(runner))Directory.Delete(runner,true);
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(JsonException) { }
        }
    }

    private void ReadResult()
    {
        try
        {
            string? folder=Progress.TargetVersion;
            string root=Path.Combine(_directory,"packages");
            string? result=folder!=null?Path.Combine(root,folder,"result.json"):Directory.Exists(root)
                ? Directory.EnumerateFiles(root,"result.json",SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault():null;
            if(result==null || !File.Exists(result) || new FileInfo(result).Length>4096)return;
            var value=JsonSerializer.Deserialize(File.ReadAllText(result),UpdateJson.Default.UpdateResult);
            if(value?.State=="Failed") {_failed=Path.GetFileName(Path.GetDirectoryName(result))??"";Set("Failed",_failed,0,value.ErrorCode);}
            else if(value?.State=="Updated" && value.Version==_installed)Set("Updated",value.Version,100,null);
        }
        catch(IOException) { }
        catch(JsonException) { }
    }

    private async Task Report()
    {
        if(_reporting)return;
        BackendEconomyClient.EnsureAccountLoaded();string token=BackendEconomyClient.PlayerToken;
        if(string.IsNullOrEmpty(token))return;
        var progress=Progress;string key=token+"|"+progress.State+"|"+progress.TargetVersion+"|"+progress.ErrorCode;
        if(key==_lastReportKey && DateTimeOffset.UtcNow-_lastReport<TimeSpan.FromSeconds(45))return;
        _reporting=true;
        try
        {
            await BackendEconomyClient.ReportRuntimeVersionAsync(new(_installed.Length==0?"unknown":_installed,
                progress.State,progress.TargetVersion,progress.Percent,progress.ErrorCode),_lifetime.Token);
            _lastReport=DateTimeOffset.UtcNow;_lastReportKey=key;
        }
        catch(Exception error) when(error is System.Net.Http.HttpRequestException or OperationCanceledException or JsonException) { }
        finally {_reporting=false;}
    }
    public override void _ExitTree()
    {
        _lifetime.Cancel();_download?.Cancel();_lifetime.Dispose();
        try{if(_presence!=null)File.Delete(_presence);}catch(IOException) { }catch(UnauthorizedAccessException) { }
    }
}
