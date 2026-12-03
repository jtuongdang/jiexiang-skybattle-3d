using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using SkyBattle3D.Network;
using SkyBattle3D.Updates;

static string KeyId(RSA rsa)=>Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo())).ToLowerInvariant()[..24];
static void WriteResult(string path,UpdateResult result)
{
    string temporary=path+".tmp";File.WriteAllText(temporary,JsonSerializer.Serialize(result,UpdateJson.Default.UpdateResult));File.Move(temporary,path,true);
}

if(args is ["keygen",var privatePath,var trustPath])
{
    using var rsa=RSA.Create(3072);
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(privatePath))!);
    if(!OperatingSystem.IsWindows())File.SetUnixFileMode(Path.GetDirectoryName(Path.GetFullPath(privatePath))!,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
    var options=new FileStreamOptions {Mode=FileMode.CreateNew,Access=FileAccess.Write};
    if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
    using(var writer=new StreamWriter(new FileStream(privatePath,options)))writer.Write(rsa.ExportPkcs8PrivateKeyPem());
    var keys=new UpdateKeys([new(KeyId(rsa),Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()))]);
    File.WriteAllText(trustPath,JsonSerializer.Serialize(keys,UpdateJson.Default.UpdateKeys));
    Console.WriteLine("Created private release key outside source and public verification key.");return 0;
}
if(args is ["manifest",var version,var folder,var keyPath,var output,var tag])
{
    if(ReleaseVersion.Parse(version)==null)throw new InvalidDataException("Invalid version.");
    using var rsa=RSA.Create();rsa.ImportFromPem(File.ReadAllText(keyPath));
    var assets=new List<ReleaseAsset>();
    foreach(string platform in new[]{"macOS","windows-x64"})
    {
        string file=Path.Combine(folder,$"SkyBattle3D-{version}-{platform}.zip");
        using var input=File.OpenRead(file);
        assets.Add(new(platform,$"{GameNoticeLinks.ReleasesUrl}/download/{tag}/{Path.GetFileName(file)}",
            Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant(),input.Length));
    }
    var manifest=new ReleaseManifest(1,version,tag,DateTimeOffset.UtcNow.ToString("O"),assets.ToArray());UpdateTrust.Validate(manifest);
    byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(manifest,UpdateJson.Default.ReleaseManifest);
    var signed=new SignedRelease(KeyId(rsa),Convert.ToBase64String(bytes),Convert.ToBase64String(rsa.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pss)));
    string envelope=JsonSerializer.Serialize(signed,UpdateJson.Default.SignedRelease);UpdateTrust.Verify(envelope);
    File.WriteAllText(output,envelope);Console.WriteLine("Signed release manifest: "+version);return 0;
}
if(args is not ["apply",var planPath])
{
    Console.Error.WriteLine("Usage: apply PLAN | keygen PRIVATE_KEY PUBLIC_TRUST | manifest VERSION FOLDER PRIVATE_KEY OUTPUT TAG");return 2;
}

ApplyPlan? plan=null;
bool workspaceValidated=false;
bool installationCommitted=false;
try
{
    if(new FileInfo(planPath).Length>256*1024)throw new InvalidDataException("Plan too large.");
    plan=JsonSerializer.Deserialize(File.ReadAllText(planPath),UpdateJson.Default.ApplyPlan)??throw new InvalidDataException("Missing plan.");
    string directory=Path.GetFullPath(Path.GetDirectoryName(planPath)!);
    if(Path.GetFullPath(plan.StatePath)!=Path.Combine(directory,"result.json") || Path.GetFullPath(plan.ArchivePath)!=Path.Combine(directory,"release.zip"))
        throw new InvalidDataException("Invalid update workspace.");
    workspaceValidated=true;
    string platform=OperatingSystem.IsMacOS()?"macOS":OperatingSystem.IsWindows()?"windows-x64":throw new PlatformNotSupportedException();
    var manifest=UpdateTrust.Verify(plan.Envelope);
    var asset=manifest.Assets.Single(a=>a.Platform==platform);
    string target=Path.GetFullPath(plan.TargetPath);UpdateInstall.ReadMarker(target,platform);
    string parent=Path.GetDirectoryName(target)!;
    using var installLock=new FileStream(Path.Combine(parent,".SkyBattle3D-update.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    try
    {
        using var owner=Process.GetProcessById(plan.ParentPid);
        if(owner.StartTime.ToUniversalTime().Ticks!=plan.ParentStartTicks)throw new InvalidDataException("The parent process identity changed.");
        WriteResult(plan.StatePath,new("Ready",manifest.Version,null,null));
        await owner.WaitForExitAsync();
    }
    catch(ArgumentException) { /* Parent already exited. */ }
    async Task WaitForGameInstances()
    {
        string instances=Path.Combine(parent,".SkyBattle3D-instances");if(!Directory.Exists(instances))return;
        while(true)
        {
            bool waited=false;
            foreach(string file in Directory.EnumerateFiles(instances))
            {
                if(!int.TryParse(Path.GetFileName(file),out int pid))continue;
                try
                {
                    if(new FileInfo(file).Length>100)continue;
                    using var game=Process.GetProcessById(pid);
                    if(!long.TryParse(File.ReadAllText(file),out long start) || game.StartTime.ToUniversalTime().Ticks!=start)
                    {
                        if(game.MainModule?.FileName==UpdateInstall.Executable(target,platform))throw new InvalidDataException("Unrecognized running game instance.");
                        File.Delete(file);continue;
                    }
                    await game.WaitForExitAsync();waited=true;File.Delete(file);
                }
                catch(ArgumentException) {File.Delete(file);}
                catch(FileNotFoundException) { }
            }
            if(!waited)break;
        }
    }
    await WaitForGameInstances();
    WriteResult(plan.StatePath,new("Applying",manifest.Version,null,null));
    string staging=Path.Combine(parent,".SkyBattle3D-stage-"+Guid.NewGuid().ToString("N"));
    string staged=UpdateInstall.Extract(plan.ArchivePath,manifest,asset,staging);
    await WaitForGameInstances();
    async Task<bool> Health(string executable)
    {
        string nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        string healthDirectory=Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(directory))!,"health");
        Directory.CreateDirectory(healthDirectory);string proof=Path.Combine(healthDirectory,nonce+".ok");
        var start=new ProcessStartInfo(executable) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"--headless","--","--update-health-check",manifest.Version,nonce})start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("Could not start updated game.");
        var stdout=process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try {await process.WaitForExitAsync(deadline.Token);await Task.WhenAll(stdout,stderr);}
        catch {if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();return false;}
        bool healthy=process.ExitCode==0 && File.Exists(proof) && File.ReadAllText(proof)==manifest.Version;
        if(File.Exists(proof))File.Delete(proof);return healthy;
    }
    string backup=await UpdateInstall.SwapAsync(target,staged,manifest,asset,Health,default);
    installationCommitted=true;
    WriteResult(plan.StatePath,new("Updated",manifest.Version,null,backup));
    // Keep one verified previous installation; remove only older installer-owned backup folders.
    foreach(string old in Directory.EnumerateDirectories(parent,".SkyBattle3D-backup-*"))
    {
        if(old==backup || new DirectoryInfo(old).LinkTarget!=null)continue;
        try
        {
            var marker=JsonSerializer.Deserialize(File.ReadAllText(UpdateInstall.MarkerPath(old,platform)),UpdateJson.Default.InstallMarker);
            if(marker is {Product:"SkyBattle3D"} && marker.Platform==platform && ReleaseVersion.Parse(marker.Version)!=null)
                Directory.Delete(old,true);
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        catch(JsonException) { }
    }
    if(Directory.Exists(staging))Directory.Delete(staging,true);
    return 0;
}
catch(Exception error)
{
    if(installationCommitted)
    {
        Console.Error.WriteLine("Update installed; some local cleanup remains.");return 0;
    }
    if(plan!=null && workspaceValidated)
    {
        string code=error is CryptographicException?"signature":error is UpdateRollbackException?"rollback":error is UnauthorizedAccessException?"permissions":"install";
        try{WriteResult(plan.StatePath,new("Failed","",code,null));}catch{ }
    }
    Console.Error.WriteLine("Update failed; previous installation retained. "+error.GetType().Name);return 1;
}
