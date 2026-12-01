using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SkyBattle3D.Network;

/// <summary>Publishes operator telemetry and deallocates an idle Azure VM using its managed identity.</summary>
internal sealed class AzureServerOperations
{
    private const ulong IdleLimitMs = 15 * 60 * 1000;
    private static readonly HttpClient ManagementClient = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly string _statusPath;
    private readonly Func<Task>? _requestDeallocate;
    private readonly Action<string> _log;
    private readonly ulong _startedAt;
    private ulong _lastOccupiedAt;
    private ulong _nextStatusAt;
    private ulong _releaseShutdownAt;
    private Task? _deallocation;
    private Task? _statusWrite;

    internal bool ShuttingDown { get; private set; }

    internal AzureServerOperations(string statusPath, Func<Task>? requestDeallocate, Action<string> log, ulong now)
    {
        _statusPath = statusPath;
        _requestDeallocate = requestDeallocate;
        _log = log;
        _startedAt = _lastOccupiedAt = now;
    }

    internal static AzureServerOperations? FromEnvironment(Action<string> log, ulong now)
    {
        string? path = Environment.GetEnvironmentVariable("SKYBATTLE_STATUS_FILE");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string resourceId = Environment.GetEnvironmentVariable("SKYBATTLE_AZURE_VM_RESOURCE_ID")?.Trim() ?? string.Empty;
        if (resourceId.Length > 0 && !Regex.IsMatch(resourceId,
            @"\A/subscriptions/[0-9a-fA-F-]{36}/resourceGroups/[a-zA-Z0-9_.()\-]+/providers/Microsoft\.Compute/virtualMachines/[a-zA-Z0-9_.\-]+\z"))
        {
            log("[ADMIN] Azure VM resource ID is invalid. Idle auto-stop is disabled.");
            resourceId = string.Empty;
        }

        return new AzureServerOperations(path, resourceId.Length == 0 ? null : () => RequestDeallocationAsync(resourceId), log, now);
    }

    internal void NoteConnection(ulong now) => _lastOccupiedAt = now;

    internal void Step(ulong now, int players, int handshakes)
    {
        if (players > 0 || handshakes > 0)
        {
            NoteConnection(now);
        }

        if (_deallocation is { IsCompleted: true } finished)
        {
            _deallocation = null;
            if (finished.IsCompletedSuccessfully)
            {
                _log("[ADMIN] Azure accepted idle deallocation.");
                _releaseShutdownAt = now + 180_000;
            }
            else
            {
                _log($"[ADMIN] Azure idle deallocation failed ({finished.Exception?.GetBaseException().Message ?? "canceled"}). Room reopened.");
                ReopenRoom(now);
            }
        }

        if (_releaseShutdownAt != 0 && now >= _releaseShutdownAt)
        {
            _log("[ADMIN] VM is still running after the deallocation grace period. Room reopened.");
            ReopenRoom(now);
        }

        if (_requestDeallocate != null && !ShuttingDown && players == 0 && handshakes == 0 && now - _lastOccupiedAt >= IdleLimitMs)
        {
            // This runs after ENet events on the game thread. The join handler observes
            // ShuttingDown before the VM request can race with a new Hello packet.
            ShuttingDown = true;
            _log("[ADMIN] Room idle for 15 minutes. Requesting Azure VM deallocation.");
            _deallocation = _requestDeallocate();
            _nextStatusAt = 0;
        }

        if (_statusWrite is { IsCompleted: true } completedWrite)
        {
            _statusWrite = null;
            if (completedWrite.IsFaulted)
            {
                _nextStatusAt = now + 30_000;
                _log($"[ADMIN] Could not publish server status: {completedWrite.Exception?.GetBaseException().Message}");
            }
        }

        if (_statusWrite == null && now >= _nextStatusAt)
        {
            _nextStatusAt = now + 2_000;
            var status = new
            {
                observedUtc = DateTimeOffset.UtcNow,
                players,
                handshakes,
                uptimeSeconds = (now - _startedAt) / 1000,
                idleSeconds = (now - _lastOccupiedAt) / 1000,
                idleAutoStopEnabled = _requestDeallocate != null,
                shuttingDown = ShuttingDown
            };
            string path = _statusPath;
            _statusWrite = Task.Run(() =>
            {
                string temporaryPath = path + ".tmp";
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(status));
                File.Move(temporaryPath, path, overwrite: true);
            });
        }
    }

    private void ReopenRoom(ulong now)
    {
        ShuttingDown = false;
        _releaseShutdownAt = 0;
        NoteConnection(now);
    }

    private static async Task RequestDeallocationAsync(string resourceId)
    {
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Get,
            "http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=https%3A%2F%2Fmanagement.azure.com%2F");
        tokenRequest.Headers.Add("Metadata", "true");
        using HttpResponseMessage tokenResponse = await ManagementClient.SendAsync(tokenRequest).ConfigureAwait(false);
        tokenResponse.EnsureSuccessStatusCode();
        using JsonDocument credentials = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync().ConfigureAwait(false));
        string token = credentials.RootElement.GetProperty("access_token").GetString() ?? throw new InvalidOperationException("Managed identity returned no access token.");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://management.azure.com{resourceId}/deallocate?api-version=2025-04-01");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await ManagementClient.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }
}
