using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SkyBattle3D.Network;

namespace SkyBattle3D.Updates;

public sealed record UpdateKey(string Id,string Spki);
public sealed record UpdateKeys(UpdateKey[] Keys);
public sealed record SignedRelease(string KeyId,string Payload,string Signature);
public sealed record ReleaseAsset(string Platform,string Url,string Sha256,long SizeBytes);
public sealed record ReleaseManifest(int SchemaVersion,string Version,string Tag,string PublishedAtUtc,ReleaseAsset[] Assets);
public sealed record InstallMarker(string Product,string Version,string Platform);
public sealed record ApplyPlan(string Envelope,string ArchivePath,string TargetPath,string StatePath,int ParentPid,long ParentStartTicks);
public sealed record UpdateResult(string State,string Version,string? ErrorCode,string? BackupPath);

[JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase,WriteIndented=true)]
[JsonSerializable(typeof(UpdateKeys))]
[JsonSerializable(typeof(SignedRelease))]
[JsonSerializable(typeof(ReleaseManifest))]
[JsonSerializable(typeof(InstallMarker))]
[JsonSerializable(typeof(ApplyPlan))]
[JsonSerializable(typeof(UpdateResult))]
public partial class UpdateJson : JsonSerializerContext { }

public static class UpdateTrust
{
    public static IReadOnlyDictionary<string,string> Keys()
    {
        using var stream=typeof(UpdateTrust).Assembly.GetManifestResourceStream("SkyBattle.UpdateTrust.json")
            ?? throw new InvalidDataException("Update trust is missing.");
        return JsonSerializer.Deserialize(stream,UpdateJson.Default.UpdateKeys)!.Keys.ToDictionary(k=>k.Id,k=>k.Spki,StringComparer.Ordinal);
    }

    public static ReleaseManifest Verify(string envelope,IReadOnlyDictionary<string,string>? keys=null)
    {
        if(envelope.Length>128*1024) throw new InvalidDataException("Manifest is too large.");
        var signed=JsonSerializer.Deserialize(envelope,UpdateJson.Default.SignedRelease)??throw new InvalidDataException("Missing signature.");
        if(string.IsNullOrEmpty(signed.KeyId) || string.IsNullOrEmpty(signed.Payload) || string.IsNullOrEmpty(signed.Signature))
            throw new InvalidDataException("Incomplete release signature.");
        if(!(keys??Keys()).TryGetValue(signed.KeyId,out var spki)) throw new CryptographicException("Unknown signing key.");
        byte[] payload=Convert.FromBase64String(signed.Payload),signature=Convert.FromBase64String(signed.Signature);
        if(payload.Length>64*1024)throw new InvalidDataException("Manifest payload is too large.");
        using var rsa=RSA.Create();rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(spki),out _);
        if(rsa.KeySize<3072 || !rsa.VerifyData(payload,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pss))
            throw new CryptographicException("Invalid release signature.");
        var manifest=JsonSerializer.Deserialize(payload,UpdateJson.Default.ReleaseManifest)??throw new InvalidDataException("Missing release.");
        Validate(manifest);return manifest;
    }

    public static bool IsManifestUrl(string? value)=>GameNoticeLinks.IsTrustedReleaseUrl(value) &&
        Uri.TryCreate(value,UriKind.Absolute,out var uri) && uri.AbsolutePath.StartsWith("/jtuongdang/jiexiang-skybattle-3d/releases/download/",StringComparison.Ordinal) &&
        uri.AbsolutePath.EndsWith(".update.json",StringComparison.Ordinal);

    public static void Validate(ReleaseManifest value)
    {
        if(value.SchemaVersion!=1 || ReleaseVersion.Parse(value.Version)==null || value.Tag!=value.Version && value.Tag!="v"+value.Version ||
            !DateTimeOffset.TryParse(value.PublishedAtUtc,out _) || value.Assets==null || value.Assets.Length is <1 or >4 ||
            value.Assets.Any(a=>a==null) || value.Assets.Select(a=>a.Platform).Distinct().Count()!=value.Assets.Length)
            throw new InvalidDataException("Invalid release manifest.");
        foreach(var asset in value.Assets)
        {
            string expected=$"{GameNoticeLinks.ReleasesUrl}/download/{value.Tag}/SkyBattle3D-{value.Version}-{asset.Platform}.zip";
            if(asset.Platform is not ("macOS" or "windows-x64") || asset.Url!=expected || asset.SizeBytes is <1 or >4294967296 ||
                asset.Sha256==null || asset.Sha256.Length!=64 || !asset.Sha256.All(c=>char.IsAsciiHexDigit(c)))
                throw new InvalidDataException("Invalid release asset.");
        }
    }
}

public static class ReleaseTransport
{
    private static readonly HttpClient Http=new(new HttpClientHandler {AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.None})
        {Timeout=Timeout.InfiniteTimeSpan};
    private static bool Allowed(Uri uri)=>uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo.Length==0 &&
        uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static async Task<HttpResponseMessage> Open(Uri uri,CancellationToken ct)
    {
        for(int redirect=0;redirect<5;redirect++)
        {
            if(!Allowed(uri))throw new HttpRequestException("Untrusted release host.");
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);request.Headers.UserAgent.ParseAdd("SkyBattle3D-Updater/1");
            var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location=response.Headers.Location;response.Dispose();
                if(location==null)throw new HttpRequestException("Missing redirect.");
                uri=location.IsAbsoluteUri?location:new Uri(uri,location);continue;
            }
            try {response.EnsureSuccessStatusCode();return response;}catch{response.Dispose();throw;}
        }
        throw new HttpRequestException("Too many release redirects.");
    }

    public static async Task<string> EnvelopeAsync(string url,CancellationToken ct)
    {
        if(!UpdateTrust.IsManifestUrl(url))throw new InvalidDataException("Untrusted manifest URL.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var response=await Open(new Uri(url),deadline.Token).ConfigureAwait(false);
        await using var stream=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var output=new MemoryStream();byte[] buffer=new byte[8192];int count;
        while((count=await stream.ReadAsync(buffer,deadline.Token).ConfigureAwait(false))>0)
        {if(output.Length+count>128*1024)throw new InvalidDataException("Manifest is too large.");await output.WriteAsync(buffer.AsMemory(0,count),deadline.Token);}
        return System.Text.Encoding.UTF8.GetString(output.ToArray());
    }

    public static async Task DownloadAsync(ReleaseAsset asset,string destination,Action<long,long>? progress,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromMinutes(30));
        using var response=await Open(new Uri(asset.Url),deadline.Token).ConfigureAwait(false);
        if(response.Content.Headers.ContentLength is { } size && size!=asset.SizeBytes)throw new InvalidDataException("Wrong download size.");
        string temporary=destination+".partial";
        try
        {
            await using(var input=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false))
            await using(var output=new FileStream(temporary,FileMode.Create,FileAccess.Write,FileShare.None,128*1024,true))
            using(var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer=new byte[128*1024];long total=0;int count;
                while(true)
                {
                    using var readDeadline=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);readDeadline.CancelAfter(TimeSpan.FromSeconds(45));
                    count=await input.ReadAsync(buffer,readDeadline.Token).ConfigureAwait(false);if(count==0)break;
                    total+=count;if(total>asset.SizeBytes)throw new InvalidDataException("Download exceeds signed size.");
                    hash.AppendData(buffer,0,count);await output.WriteAsync(buffer.AsMemory(0,count),deadline.Token).ConfigureAwait(false);
                    progress?.Invoke(total,asset.SizeBytes);
                }
                if(total!=asset.SizeBytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new CryptographicException("Archive checksum mismatch.");
            }
            File.Move(temporary,destination,true);
        }
        finally {if(File.Exists(temporary))File.Delete(temporary);}
    }
}

public sealed class UpdateRollbackException(Exception inner):Exception("The failed update was rolled back.",inner) { }

public static class UpdateInstall
{
    public const string Marker="skybattle-install.json";
    public static string RootName(string platform)=>platform=="macOS"?"SkyBattle 3D.app":"SkyBattle3D";
    public static string MarkerPath(string root,string platform)=>Path.Combine(root,platform=="macOS"?"Contents/Resources/"+Marker:Marker);
    public static string Executable(string root,string platform)=>Path.Combine(root,platform=="macOS"?"Contents/MacOS/SkyBattle 3D":"SkyBattle3D.exe");

    public static InstallMarker ReadMarker(string root,string platform)
    {
        root=Path.GetFullPath(root);
        if(Path.GetFileName(root)!=RootName(platform) || new DirectoryInfo(root).LinkTarget!=null ||
            !File.Exists(Executable(root,platform)))throw new InvalidDataException("A dedicated SkyBattle installation is required.");
        for(var parent=new DirectoryInfo(root).Parent;parent!=null;parent=parent.Parent)
            if(parent.LinkTarget!=null)throw new InvalidDataException("Linked installation path is not supported.");
        var marker=JsonSerializer.Deserialize(File.ReadAllText(MarkerPath(root,platform)),UpdateJson.Default.InstallMarker);
        if(marker is not {Product:"SkyBattle3D"} || marker.Platform!=platform || ReleaseVersion.Parse(marker.Version)==null)
            throw new InvalidDataException("Installation marker does not match.");
        return marker;
    }

    public static string Extract(string archive,ReleaseManifest manifest,ReleaseAsset asset,string staging)
    {
        using var stream=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length!=asset.SizeBytes || !Convert.ToHexString(SHA256.HashData(stream)).Equals(asset.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("Archive checksum mismatch.");
        stream.Position=0;
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        if(zip.Entries.Count>30000)throw new InvalidDataException("Too many archive entries.");
        long total=0;string prefix=RootName(asset.Platform)+"/";
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(staging);
        foreach(var entry in zip.Entries)
        {
            string name=entry.FullName;
            if(name.StartsWith("__MACOSX/",StringComparison.Ordinal))continue;
            int mode=(entry.ExternalAttributes>>16)&0xffff,type=mode&0xf000;
            if(!name.StartsWith(prefix,StringComparison.Ordinal) || name.Contains('\\') || name.Contains(':') ||
                name.Split('/').Any(part=>part is "." or "..") || !names.Add(name) ||
                type is not (0 or 0x4000 or 0x8000))throw new InvalidDataException("Unsafe archive entry.");
            total=checked(total+entry.Length);if(total>12L*1024*1024*1024 || entry.Length>4L*1024*1024*1024)
                throw new InvalidDataException("Expanded update exceeds limit.");
            string destination=Path.GetFullPath(Path.Combine(staging,name));
            if(!destination.StartsWith(Path.GetFullPath(staging)+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                throw new InvalidDataException("Archive path escapes staging.");
            if(name.EndsWith('/')) {Directory.CreateDirectory(destination);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination,false);
            if(!OperatingSystem.IsWindows() && mode!=0)File.SetUnixFileMode(destination,(UnixFileMode)(mode&0x1ff));
        }
        string root=Path.Combine(staging,RootName(asset.Platform));
        if(ReadMarker(root,asset.Platform).Version!=manifest.Version)throw new InvalidDataException("Archive version does not match.");
        return root;
    }

    public static async Task<string> SwapAsync(string target,string staged,ReleaseManifest manifest,ReleaseAsset asset,
        Func<string,Task<bool>> health,CancellationToken ct)
    {
        var installed=ReadMarker(target,asset.Platform);
        if(ReleaseVersion.Parse(manifest.Version)!.CompareTo(ReleaseVersion.Parse(installed.Version))<=0)
            throw new InvalidDataException("Updates must advance the installed release.");
        if(ReadMarker(staged,asset.Platform).Version!=manifest.Version)throw new InvalidDataException("Staged version mismatch.");
        string backup=Path.Combine(Path.GetDirectoryName(target)!,".SkyBattle3D-backup-"+installed.Version+"-"+Guid.NewGuid().ToString("N"));
        ct.ThrowIfCancellationRequested();
        Directory.Move(target,backup);
        try
        {
            Directory.Move(staged,target);
            if(!await health(Executable(target,asset.Platform)).ConfigureAwait(false))throw new InvalidDataException("Updated game did not pass its startup check.");
            return backup;
        }
        catch(Exception failure)
        {
            // Keep the rejected build for diagnosis, and put the complete previous installation back.
            if(Directory.Exists(target))Directory.Move(target,Path.Combine(Path.GetDirectoryName(target)!,".SkyBattle3D-failed-"+Guid.NewGuid().ToString("N")));
            Directory.Move(backup,target);throw new UpdateRollbackException(failure);
        }
    }
}
