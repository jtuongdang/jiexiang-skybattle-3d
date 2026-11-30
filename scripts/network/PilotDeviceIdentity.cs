using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Godot;
using RandomNumberGenerator = System.Security.Cryptography.RandomNumberGenerator;

namespace SkyBattle3D.Network;

internal sealed record PilotDeviceIdentity(string DeviceCode, string DeviceProof, string Platform)
{
    private static PilotDeviceIdentity? _current;

    public static PilotDeviceIdentity GetCurrent()
    {
        if (_current != null) return _current;

        string platform = OS.GetName() switch
        {
            "Windows" => "Windows",
            "macOS" => "macOS",
            "Linux" => "Linux",
            "iOS" => "iOS",
            _ => "Other"
        };
        string installSecret = ReadOrCreateInstallSecret();
        string nativeId = OS.GetUniqueId().Trim();
        string source = nativeId.Length > 0 ? $"{platform}:os:{nativeId}" : $"{platform}:install:{installSecret}";
        string code = Hash("skybattle:device:v1:" + source);
        string proof = Hash($"skybattle:device-proof:v1:{code}:{installSecret}");
        return _current = new(code, proof, platform);
    }

    private static string ReadOrCreateInstallSecret()
    {
        string path = ProjectSettings.GlobalizePath("user://pilot-device.key");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string staged = path + "." + Guid.NewGuid().ToString("N");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = System.IO.FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try
            {
                using (var writer = new StreamWriter(new FileStream(staged, options)))
                    writer.Write(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant());
                try { File.Move(staged, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(staged); }
        }
        string secret = File.ReadAllText(path).Trim();
        if (secret.Length != 64) throw new IOException("Invalid SkyBattle device key.");
        return secret;
    }

    private static string Hash(string input)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
}
