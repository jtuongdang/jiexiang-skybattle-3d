using System;
using System.IO;
using System.Threading.Tasks;

namespace SkyBattle3D.Network;

internal sealed class MatchResultOutbox(string directory, Func<string, string, Task<bool>> submit)
{
    public void Save(string matchId, string body)
    {
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, matchId + ".json");
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temporary, options))
            {
                using var writer = new StreamWriter(file, leaveOpen: true);
                writer.Write(body);
                writer.Flush();
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public async Task FlushAsync(bool submitTwice = false)
    {
        if (!Directory.Exists(directory)) return;
        foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
        {
            string id = Path.GetFileNameWithoutExtension(path);
            string body = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            if (!await submit(id, body).ConfigureAwait(false)) continue;
            if (submitTwice && !await submit(id, body).ConfigureAwait(false)) continue;
            File.Delete(path);
        }
    }
}
