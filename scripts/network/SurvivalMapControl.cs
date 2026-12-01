using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace SkyBattle3D.Network;

/// <summary>Exchanges operator orders and aggregate status without doing file I/O in the simulation.</summary>
internal sealed class SurvivalMapControl(string directory) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private SurvivalMapOrder? _order;
    private SurvivalMapStatus? _status;
    private SurvivalBotPlan _bots = SurvivalBotPlan.Default;
    private bool _botsReady;
    private Task? _loop;

    internal SurvivalMapOrder? Order => Volatile.Read(ref _order);
    internal SurvivalBotPlan? Bots => Volatile.Read(ref _botsReady) ? Volatile.Read(ref _bots) : null;
    internal void Publish(SurvivalMapStatus status) => Interlocked.Exchange(ref _status, status);
    internal void Start() => _loop = Task.Run(ReadAndPublishAsync);

    private async Task ReadAndPublishAsync()
    {
        var json = SurvivalTuning.JsonOptions;
        var stop = _stop.Token;
        string orderPath = Path.Combine(directory, SurvivalMapLayout.OrderName);
        string statusPath = Path.Combine(directory, SurvivalMapLayout.StatusName);
        string botPath = Path.Combine(directory, SurvivalBotPlan.FileName);
        string staged = statusPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        (DateTime Modified, long Length)? readStamp = null;
        (DateTime Modified, long Length)? botStamp = null;
        string? orderError = null;
        string? statusError = null;
        string? botError = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var info = new FileInfo(botPath);
                    if (!info.Exists)
                    {
                        botStamp = null;
                        Volatile.Write(ref _bots, SurvivalBotPlan.Default);
                    }
                    else
                    {
                        var stamp = (info.LastWriteTimeUtc, info.Length);
                        if (stamp != botStamp)
                        {
                            var plan = await SurvivalMapLayout.ReadAsync<SurvivalBotPlan>(botPath, stop);
                            if (plan?.Revision == null || plan.Validate() != null)
                                throw new JsonException("Invalid Survival bot layers.");
                            Volatile.Write(ref _bots, plan);
                            botStamp = stamp;
                        }
                    }
                    botError = null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    if (botError != error.Message) GD.PrintErr($"[SURVIVAL BOT SETTINGS] {error.Message}");
                    botError = error.Message;
                }
                Volatile.Write(ref _botsReady, true);

                try
                {
                    var info = new FileInfo(orderPath);
                    if (!info.Exists)
                    {
                        readStamp = null;
                        Volatile.Write(ref _order, null);
                    }
                    else
                    {
                        var stamp = (info.LastWriteTimeUtc, info.Length);
                        if (stamp != readStamp)
                        {
                            var order = await SurvivalMapLayout.ReadAsync<SurvivalMapOrder>(orderPath, stop);
                            if (order == null || (order.Event is { } raid &&
                                (!new SurvivalMapRequest(raid.Focus.X, raid.Focus.Z, 1, raid.ScoutFlocks, null, raid.Convoy).IsValid() ||
                                 !raid.HasValidFlockIds())))
                                throw new JsonException("Invalid Survival map order.");
                            Volatile.Write(ref _order, order);
                            readStamp = stamp;
                        }
                    }
                    orderError = null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    if (orderError != error.Message) GD.PrintErr($"[SURVIVAL MAP ORDER] {error.Message}");
                    orderError = error.Message;
                }

                try
                {
                    if (Interlocked.Exchange(ref _status, null) is { } status)
                    {
                        await File.WriteAllTextAsync(staged, JsonSerializer.Serialize(status, json), stop);
                        File.Move(staged, statusPath, overwrite: true);
                    }
                    statusError = null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    if (statusError != error.Message) GD.PrintErr($"[SURVIVAL MAP STATUS] {error.Message}");
                    statusError = error.Message;
                }
                await Task.Delay(750, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            try { File.Delete(staged); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { GD.PrintErr($"[SURVIVAL MAP] {error.Message}"); }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_loop == null) _stop.Dispose();
        else _ = _loop.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }
}
