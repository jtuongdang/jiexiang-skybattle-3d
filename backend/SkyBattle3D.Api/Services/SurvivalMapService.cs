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
        string? revision, SurvivalMapRequest? request, CancellationToken ct, SurvivalMapFleetRequest? fleet = null)
    {
        await _writes.WaitAsync(ct);
        try
        {
            var (status, current) = await ReadAsync(ct);
            if (status == null || string.IsNullOrWhiteSpace(_settingsPath))
                return (null, "Worker Survival chưa gửi trạng thái bản đồ.");
            if (revision != current?.Revision)
                return (null, "Bản đồ đã thay đổi. Tải lại trạng thái rồi thử lại.");
            if (current != null && status.AppliedRevision != current.Revision)
                return (null, "Worker đang áp dụng lệnh trước.");
            if ((fleet != null || request?.Convoy == SurvivalConvoyKind.HemoEc01) &&
                status.LayoutVersion < SurvivalMapLayout.CurrentVersion)
                return (null, "Worker hiện tại chưa hỗ trợ quản lý đội tàu.");
            if (fleet != null && status.Convoys?.Any(convoy => convoy.Kind == fleet.Kind) != true)
                return (null, "Worker chưa nhận loại tàu đã chọn.");
            if (request != null && status.Event is { } active && active.EndsAtUtc > DateTimeOffset.UtcNow)
                return (null, "Kết thúc sự kiện đang chạy trước khi mở sự kiện mới.");
            if (request != null && status.Convoys is { } convoys &&
                !convoys.Any(convoy => convoy.Kind == request.Convoy && convoy.Enabled))
                return (null, "Đoàn tàu đã chọn đang tắt trong worker.");
            if (request != null && request.ScoutFlocks > status.Flocks.Length)
                return (null, "Số đàn điều phối vượt số đàn đang cấu hình.");

            int[]? flockIds = null;
            if (request != null && SurvivalMapLayout.FindDispatchZone(new(request.X, request.Z))?.Id != "lighthouse")
            {
                if (status.LayoutVersion < SurvivalMapLayout.ExpandedVersion)
                    return (null, "Worker hiện tại chưa hỗ trợ tuyến ngoài khơi.");
                var ship = status.Convoys?.FirstOrDefault(convoy => convoy.Kind == request.Convoy);
                if (ship?.Position is not { } position || ship.Speed <= 0)
                    return (null, "Chờ đoàn tàu xuất hiện để tính thời gian đến điểm ngoài khơi.");

                SurvivalMapPoint focus = new(request.X, request.Z);
                var candidates = status.Flocks.OrderByDescending(flock => flock.Alive > 0)
                    .ThenBy(flock => SurvivalMapLayout.Distance(flock.Position, focus)).ThenBy(flock => flock.Id)
                    .Take(request.ScoutFlocks).ToArray();
                float travel = Math.Max(0, SurvivalMapLayout.Distance(position, focus) - SurvivalMapLayout.EventOrbit) / ship.Speed + 15;
                for (int i = 0; i < candidates.Length; i++)
                    if (candidates[i].Alive > 0)
                        travel = Math.Max(travel, SurvivalMapLayout.Distance(candidates[i].Position, SurvivalMapLayout.EventFlock(focus, i)) /
                            Math.Max(1, candidates[i].TransitSpeed));
                int minimumMinutes = (int)Math.Ceiling((travel + 60) / 60);
                if (request.DurationMinutes < minimumMinutes)
                    return (null, minimumMinutes <= 15
                        ? $"Chọn từ {minimumMinutes} phút để đoàn tàu và drone có thời gian tới điểm hội tụ."
                        : "Đoàn tàu quá xa điểm hội tụ. Chọn tuyến gần hơn.");
                flockIds = candidates.Select(flock => flock.Id).ToArray();
            }

            SurvivalMapEvent? raid = request == null ? null : new(Guid.NewGuid(), new(request.X, request.Z),
                request.ScoutFlocks, DateTimeOffset.UtcNow.AddMinutes(request.DurationMinutes), request.Convoy, flockIds);
            string nextRevision = Guid.NewGuid().ToString("N");
            var settings = current?.Fleet;
            if (fleet != null)
            {
                var activeEvent = status.Event;
                if (activeEvent != null && activeEvent.EndsAtUtc > DateTimeOffset.UtcNow &&
                    (fleet.Enabled != false || activeEvent.Convoy != fleet.Kind))
                    raid = activeEvent;
                var updated = (settings ?? []).Where(setting => setting.Kind != fleet.Kind).ToList();
                if (fleet.Enabled is { } enabled) updated.Add(new(fleet.Kind, enabled, nextRevision));
                settings = updated.ToArray();
            }
            var order = new SurvivalMapOrder(nextRevision, raid, settings, current?.SectorRadiusMeters);
            await WriteOrderAtomicAsync(order, ct);
            return (order, null);
        }
        finally { _writes.Release(); }
    }

    public async Task<(SurvivalMapOrder? Order, string? Error)> ApplySectorRadiusAsync(
        string? revision, int sectorRadiusMeters, CancellationToken ct)
    {
        if (sectorRadiusMeters < (int)SurvivalMapLayout.MinSectorRadius ||
            sectorRadiusMeters > (int)SurvivalMapLayout.MaxSectorRadius)
        {
            return (null, $"Bán kính vùng chơi phải từ {(int)SurvivalMapLayout.MinSectorRadius / 1000} km đến {(int)SurvivalMapLayout.MaxSectorRadius / 1000} km.");
        }

        await _writes.WaitAsync(ct);
        try
        {
            if (string.IsNullOrWhiteSpace(_settingsPath))
                return (null, "Chưa cấu hình đường dẫn Operations:SurvivalConfigFile.");
            var (status, current) = await ReadAsync(ct);
            if (revision != null && current != null && revision != current.Revision)
                return (null, "Bản đồ đã thay đổi. Tải lại trạng thái rồi thử lại.");

            string nextRevision = Guid.NewGuid().ToString("N");
            var activeEvent = status?.Event is { } ev && ev.EndsAtUtc > DateTimeOffset.UtcNow
                ? ev
                : current?.Event is { } curEv && curEv.EndsAtUtc > DateTimeOffset.UtcNow ? curEv : null;
            var order = new SurvivalMapOrder(nextRevision, activeEvent, current?.Fleet, sectorRadiusMeters);
            await WriteOrderAtomicAsync(order, ct);
            return (order, null);
        }
        finally { _writes.Release(); }
    }

    private async Task WriteOrderAtomicAsync(SurvivalMapOrder order, CancellationToken ct)
    {
        string path = ResolveFile(SurvivalMapLayout.OrderName)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + order.Revision + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(order, SurvivalTuning.JsonOptions), ct);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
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
