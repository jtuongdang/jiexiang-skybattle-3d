using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace SkyBattle3D.Network;

/// <summary>Reads the existing operator file protocol on a background task.</summary>
internal sealed class RoomControl : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _directory;
    private readonly ConcurrentQueue<PendingCommand> _incoming = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reader;
    private PendingCommand? _active;

    internal sealed record Command(string Action, string Code, int MaxPlayers, long ExpiresAt);
    private sealed record PendingCommand(Command Value, TaskCompletionSource<object> Response);

    internal RoomControl(string directory)
    {
        _directory = directory;
        var lease = new FileStream(Path.Combine(directory, "server.lock"), FileMode.OpenOrCreate,
            System.IO.FileAccess.ReadWrite, FileShare.None);
        _reader = Task.Run(() => ReadCommandsAsync(lease, _stop.Token));
    }

    // Only the main thread can apply a command to the room or aircraft.
    internal void Poll(Func<Command, object?> execute)
    {
        if (_active == null && !_incoming.TryDequeue(out _active)) return;
        var active = _active!;
        object? response = active.Value.ExpiresAt < DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? new { ok = false, message = "Lệnh đã hết hạn." }
            : execute(active.Value);
        if (response == null) return;
        _active = null;
        active.Response.TrySetResult(response);
    }

    private async Task ReadCommandsAsync(FileStream lease, CancellationToken stop)
    {
        using (lease)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        foreach (string requestPath in Directory.EnumerateFiles(_directory, "*.request.json"))
                        {
                            stop.ThrowIfCancellationRequested();
                            await ProcessFileAsync(requestPath, stop).ConfigureAwait(false);
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        GD.PrintErr($"[ROOM CONTROL] {error.Message}");
                    }
                    await Task.Delay(125, stop).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    private async Task ProcessFileAsync(string path, CancellationToken stop)
    {
        object result;
        try
        {
            var command = JsonSerializer.Deserialize<Command>(File.ReadAllText(path), JsonOptions)
                ?? throw new JsonException("Missing command");
            // Claim the request before making it visible to the main thread.
            File.Delete(path);
            var response = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            _incoming.Enqueue(new PendingCommand(command, response));
            result = await response.Task.WaitAsync(stop).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            File.Delete(path);
            result = new { ok = false, message = "Lệnh quản trị không hợp lệ." };
        }
        catch (FileNotFoundException)
        {
            // API requests and CLI requests share the control directory.
            return;
        }

        string reply = path[..^".request.json".Length] + ".response.json";
        File.WriteAllText(reply + ".tmp", JsonSerializer.Serialize(result, JsonOptions));
        File.Move(reply + ".tmp", reply, overwrite: true);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _ = _reader.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }
}
