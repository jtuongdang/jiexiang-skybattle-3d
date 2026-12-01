using System.Text.Json;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Services;

public sealed class SurvivalMapService(IConfiguration configuration)
{
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly string? _settingsPath = Environment.GetEnvironmentVariable(SurvivalTuning.EnvironmentKey)
        ?? configuration["Operations:SurvivalConfigFile"];

    public async Task<(SurvivalMapStatus? Status, SurvivalMapOrder? Order)> ReadAsync(CancellationToken ct)
    {
        var status = await ReadFileAsync<SurvivalMapStatus>(SurvivalMapLayout.StatusName, ct);
        if (status is { } state && DateTimeOffset.UtcNow - state.ReportedAtUtc > TimeSpan.FromSeconds(8))
            status = null;
        return (status, await ReadFileAsync<SurvivalMapOrder>(SurvivalMapLayout.OrderName, ct));
    }

    public async Task<(SurvivalMapOrder? Order, string? Error)> ApplyAsync(
        string? revision, SurvivalMapRequest? request, CancellationToken ct)
    {
        await _writes.WaitAsync(ct);
        try
        {
            var (status, current) = await ReadAsync(ct);
            if (status == null || string.IsNullOrWhiteSpace(_settingsPath))
                return (null, "Worker Survival chưa gửi trạng thái bản đồ.");
            if (revision != current?.Revision)
                return (null, "Sự kiện đã thay đổi. Tải lại trạng thái rồi thử lại.");
            if (current != null && status.AppliedRevision != current.Revision)
                return (null, "Worker đang áp dụng lệnh trước.");
            if (request != null && current?.Event is { } active && active.EndsAtUtc > DateTimeOffset.UtcNow)
                return (null, "Kết thúc sự kiện đang chạy trước khi mở sự kiện mới.");

            SurvivalMapEvent? raid = request == null ? null : new(Guid.NewGuid(), new(request.X, request.Z),
                request.ScoutFlocks, DateTimeOffset.UtcNow.AddMinutes(request.DurationMinutes));
            var order = new SurvivalMapOrder(Guid.NewGuid().ToString("N"), raid);
            string path = ResolveFile(SurvivalMapLayout.OrderName)!;
            string temporary = path + "." + order.Revision + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(order, SurvivalTuning.JsonOptions), ct);
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return (order, null);
        }
        finally { _writes.Release(); }
    }

    private string? ResolveFile(string name) => string.IsNullOrWhiteSpace(_settingsPath) ? null :
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_settingsPath))!, name);

    private async Task<T?> ReadFileAsync<T>(string name, CancellationToken ct) where T : class
    {
        string? path = ResolveFile(name);
        if (path == null) return null;
        try { return await SurvivalMapLayout.ReadAsync<T>(path, ct); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
