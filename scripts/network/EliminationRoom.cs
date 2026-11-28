using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace SkyBattle3D.Network;

public enum RoomPhase : byte
{
    Closed, Waiting, Playing, Finished
}

public readonly record struct RoomStanding(int ActorId, string Callsign, bool Alive, int Kills, int Place);
public readonly record struct RoomState(RoomPhase Phase, int Capacity, float SecondsLeft, int WinnerActorId,
    RoomStanding[] Standings);

internal sealed class EliminationRoom
{
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private readonly Dictionary<int, Pilot> _pilots = new();
    private float _matchDuration;

    private sealed class Pilot(string callsign)
    {
        public string Callsign { get; } = callsign;
        public uint? EliminatedAt { get; set; }
        public int Kills { get; set; }
    }

    internal RoomPhase Phase { get; private set; }
    internal bool IsLocked { get; set; }
    internal int Capacity { get; private set; }
    internal string Code { get; private set; } = string.Empty;
    internal float SecondsLeft { get; private set; }
    internal int WinnerActorId { get; private set; } = -1;

    internal void Open(int capacity, float duration)
    {
        Code = string.Create(8, CodeAlphabet, (chars, alphabet) =>
        {
            for (int i = 0; i < chars.Length; i++) chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        });
        Capacity = capacity;
        _matchDuration = duration;
        SecondsLeft = duration;
        WinnerActorId = -1;
        IsLocked = false;
        Phase = RoomPhase.Waiting;
    }

    internal bool ContainsPilot(int actorId) => _pilots.ContainsKey(actorId);

    internal void Start(IEnumerable<(int ActorId, string Callsign)> participants)
    {
        foreach (var participant in participants) _pilots.Add(participant.ActorId, new Pilot(participant.Callsign));
        SecondsLeft = _matchDuration;
        Phase = RoomPhase.Playing;
    }

    internal bool Eliminate(int victimId, int attackerId, uint tick)
    {
        if (Phase != RoomPhase.Playing || !_pilots.TryGetValue(victimId, out Pilot? victim) || victim.EliminatedAt != null)
            return false;

        victim.EliminatedAt = tick;
        if (attackerId != victimId && _pilots.TryGetValue(attackerId, out Pilot? attacker)) attacker.Kills++;
        return true;
    }

    internal bool Step(float seconds)
    {
        if (Phase != RoomPhase.Playing) return false;
        SecondsLeft = Math.Max(0.0f, SecondsLeft - seconds);
        int alive = 0;
        int lastSurvivor = -1;
        foreach (var pilot in _pilots)
        {
            if (pilot.Value.EliminatedAt != null) continue;
            alive++;
            lastSurvivor = pilot.Key;
        }
        if (alive > 1 && SecondsLeft > 0.0f) return false;

        WinnerActorId = alive == 1 ? lastSurvivor : -1;
        Phase = RoomPhase.Finished;
        return true;
    }

    internal RoomState GetState(IEnumerable<(int ActorId, string Callsign)> connected)
    {
        RoomStanding[] standings = Phase == RoomPhase.Waiting
            ? connected.Select(p => new RoomStanding(p.ActorId, p.Callsign, false, 0, 0)).ToArray()
            : _pilots.OrderByDescending(pair => pair.Value.EliminatedAt ?? uint.MaxValue).ThenBy(pair => pair.Key)
                .Select(pair => new RoomStanding(pair.Key, pair.Value.Callsign, pair.Value.EliminatedAt == null, pair.Value.Kills,
                    1 + _pilots.Count(other => (other.Value.EliminatedAt ?? uint.MaxValue) > (pair.Value.EliminatedAt ?? uint.MaxValue))))
                .ToArray();
        return new RoomState(Phase, Capacity, SecondsLeft, WinnerActorId, standings);
    }

    internal void Close()
    {
        Phase = RoomPhase.Closed;
        IsLocked = false;
        Code = string.Empty;
        _pilots.Clear();
    }
}

internal sealed class RoomControl : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _directory;
    private readonly Func<string, string, int, object> _execute;
    private readonly FileStream _lock;
    private ulong _nextPollAt;

    internal RoomControl(string directory, Func<string, string, int, object> execute)
    {
        _directory = directory;
        _execute = execute;
        _lock = new FileStream(Path.Combine(directory, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public void Poll(ulong now)
    {
        if (now < _nextPollAt) return;
        _nextPollAt = now + 125;
        foreach (string requestPath in Directory.EnumerateFiles(_directory, "*.request.json"))
        {
            string responsePath = requestPath[..^".request.json".Length] + ".response.json";
            object response;
            try
            {
                var request = JsonSerializer.Deserialize<Request>(File.ReadAllText(requestPath), JsonOptions)
                    ?? throw new JsonException("Missing command");
                response = request.ExpiresAt < DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    ? new { ok = false, message = "Lệnh đã hết hạn." }
                    : _execute(request.Action, request.Code, request.MaxPlayers);
            }
            catch (JsonException)
            {
                response = new { ok = false, message = "Lệnh quản trị không hợp lệ." };
            }
            catch (FileNotFoundException)
            {
                // The API may remove a canceled request between enumeration and reading it.
                continue;
            }
            // Remove the request before replying so a retry cannot execute it a second time.
            File.Delete(requestPath);
            File.WriteAllText(responsePath + ".tmp", JsonSerializer.Serialize(response, JsonOptions));
            File.Move(responsePath + ".tmp", responsePath, overwrite: true);
        }
    }

    public void Dispose() => _lock.Dispose();

    private sealed record Request(string Action, string Code, int MaxPlayers, long ExpiresAt);
}
