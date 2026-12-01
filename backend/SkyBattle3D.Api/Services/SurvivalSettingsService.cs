using System.Text.Json;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Services;

public sealed class SurvivalSettingsService(IConfiguration configuration)
{
    private readonly string? _path = Environment.GetEnvironmentVariable(SurvivalTuning.EnvironmentKey)
        ?? configuration["Operations:SurvivalConfigFile"];

    public bool Writable => !string.IsNullOrWhiteSpace(_path);

    public async Task<SurvivalTuning> ReadAsync(CancellationToken cancellationToken)
    {
        if (!Writable) return new SurvivalTuning().WithNpcDefaults();
        try
        {
            return SurvivalTuning.Parse(await File.ReadAllTextAsync(_path!, cancellationToken));
        }
        catch (FileNotFoundException)
        {
            return new SurvivalTuning().WithNpcDefaults();
        }
    }

    public async Task WriteAsync(SurvivalTuning settings, CancellationToken cancellationToken)
    {
        if (!Writable) throw new InvalidOperationException("Survival settings file is not configured.");
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(settings, SurvivalTuning.JsonOptions), cancellationToken);
            File.Move(temporary, _path!, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
