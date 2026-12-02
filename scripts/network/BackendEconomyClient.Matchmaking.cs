using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SkyBattle3D.Network;

public static partial class BackendEconomyClient
{
    internal static async Task<bool> PublishRoomHeartbeatAsync(string roomId, ServerSessionMode mode, string host, int port,
        int capacity, string matchId, bool accepting, string[] pilots, string[] captains)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{ResolveApiBaseUrl()}/api/server/rooms/heartbeat");
            request.Headers.Add("X-Server-Key", ResolveServerApiKey());
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                roomId, mode = mode.ToString(), host, port, capacity, matchId, accepting, pilots, captains
            }, JsonOpts), Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }
}
