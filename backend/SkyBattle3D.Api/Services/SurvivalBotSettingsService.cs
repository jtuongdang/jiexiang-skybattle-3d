using System.Text.Json;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Services;

public sealed class SurvivalBotSettingsService(IConfiguration configuration)
{
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly string? _settingsPath = Environment.GetEnvironmentVariable(SurvivalTuning.EnvironmentKey)
        ?? configuration["Operations:SurvivalConfigFile"];

    private string? PathForPlan => string.IsNullOrWhiteSpace(_settingsPath) ? null :
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_settingsPath))!, SurvivalBotPlan.FileName);

    public bool Writable => PathForPlan != null;

    public async Task<SurvivalBotPlan> ReadAsync(CancellationToken ct)
    {
        if (PathForPlan is not { } path) return SurvivalBotPlan.Default;
        try
        {
            var plan = await SurvivalMapLayout.ReadAsync<SurvivalBotPlan>(path, ct);
            if (plan?.Revision == null || plan.Validate() != null) throw new JsonException("Invalid Survival bot plan.");
            return plan;
        }
        catch (FileNotFoundException) { return SurvivalBotPlan.Default; }
    }

    public async Task<SurvivalBotPlan?> SaveAsync(SurvivalBotPlan request, CancellationToken ct)
    {
        if (PathForPlan is not { } path) throw new InvalidOperationException("Bot settings path is unavailable.");
        await _writes.WaitAsync(ct);
        try
        {
            if ((await ReadAsync(ct)).Revision != request.Revision) return null;
            var saved = request with { Revision = Guid.NewGuid().ToString("N") };
            string temporary = path + "." + saved.Revision + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(saved, SurvivalTuning.JsonOptions), ct);
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return saved;
        }
        finally { _writes.Release(); }
    }
}
