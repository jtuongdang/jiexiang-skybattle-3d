using System.Text.Json;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Services;

public sealed class SurvivalEnergySettingsService(IConfiguration configuration)
{
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly string? _settingsPath = Environment.GetEnvironmentVariable(SurvivalTuning.EnvironmentKey)
        ?? configuration["Operations:SurvivalConfigFile"];

    private string? PathForPlan => string.IsNullOrWhiteSpace(_settingsPath) ? null :
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_settingsPath))!, SurvivalEnergyPlan.FileName);

    public bool Writable => PathForPlan != null;

    public async Task<SurvivalEnergyPlan> ReadAsync(CancellationToken ct)
    {
        if (PathForPlan is not { } path) return SurvivalEnergyPlan.Default;
        try
        {
            var plan = await SurvivalMapLayout.ReadAsync<SurvivalEnergyPlan>(path, ct);
            if (plan == null || plan.Validate() != null) throw new JsonException("Invalid Survival energy settings.");
            return plan;
        }
        catch (FileNotFoundException) { return SurvivalEnergyPlan.Default; }
    }

    public async Task<SurvivalEnergyPlan?> SaveAsync(SurvivalEnergyPlan request, CancellationToken ct)
    {
        if (PathForPlan is not { } path) throw new InvalidOperationException("Energy settings path is unavailable.");
        await _writes.WaitAsync(ct);
        try
        {
            var current = await ReadAsync(ct);
            if (current.Revision != request.Revision) return null;
            var saved = request with
            {
                Revision = Guid.NewGuid().ToString("N"),
                RecallSequence = Math.Max(current.RecallSequence, request.RecallSequence),
            };
            await WritePlanAsync(path, saved, ct);
            return saved;
        }
        finally { _writes.Release(); }
    }

    public async Task<SurvivalEnergyPlan> RecallAsync(bool? disableSpawning, CancellationToken ct)
    {
        if (PathForPlan is not { } path) throw new InvalidOperationException("Energy settings path is unavailable.");
        await _writes.WaitAsync(ct);
        try
        {
            var current = await ReadAsync(ct);
            var saved = current with
            {
                Revision = Guid.NewGuid().ToString("N"),
                RecallSequence = current.RecallSequence + 1,
                Enabled = disableSpawning == true ? false : current.Enabled,
            };
            await WritePlanAsync(path, saved, ct);
            return saved;
        }
        finally { _writes.Release(); }
    }

    private static async Task WritePlanAsync(string path, SurvivalEnergyPlan saved, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + saved.Revision + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(saved, SurvivalTuning.JsonOptions), ct);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
