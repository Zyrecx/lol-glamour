using System.Text.Json.Nodes;
using Glamour.Lcu;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Glamour.Core;

/// <summary>
/// The client's looping "accepted" sound plays until the client closes when the match is confirmed before that sound has loaded, which it does on the
/// first accept in a client window (INSIGHTS "Ready check"). Tracks whether it has loaded, so <see cref="AutoAcceptFeature"/> can send that first accept
/// early, before it can be the last one. Only listens.
/// </summary>
public sealed class AcceptSoundFeature(TimeProvider? time = null, ILogger<AcceptSoundFeature>? log = null) : IFeature
{
    private const string ReadyCheckPath = "/lol-matchmaking/v1/ready-check";
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _log = log ?? NullLogger<AcceptSoundFeature>.Instance;
    /// <summary>A ready check that lasts this long after the accept has loaded the sound. Live: stuck at 19 ms, loaded at 76 ms.</summary>
    private static readonly TimeSpan LoadTime = TimeSpan.FromMilliseconds(300);
    // The client may close its window for a game and open a new one after it, with nothing loaded.
    private static readonly HashSet<string> GamePhases = ["GameStart", "InProgress", "Reconnect", "WaitingForStats", "PreEndOfGame", "EndOfGame"];

    /// <summary>False until an accept in this client window surely loaded the sound. When unsure it stays false: that only costs an early accept.</summary>
    public bool Loaded { get; private set; }

    /// <summary>The first accept in this window was followed by the match so fast that the sound may be playing on. Until the next match found, which stops it, or the game.</summary>
    public bool MaybeStuck { get; private set; }

    private long? _acceptedAt;
    private int _accepts;

    public Task OnPhaseAsync(string phase, CancellationToken ct)
    {
        if (GamePhases.Contains(phase)) Loaded = false;
        if (phase == "ReadyCheck" || GamePhases.Contains(phase)) MaybeStuck = false;
        return Task.CompletedTask;
    }

    public Task OnEventAsync(LcuEvent e, CancellationToken ct)
    {
        if (e.Uri != ReadyCheckPath) return Task.CompletedTask;
        var body = e.EventType == "Delete" ? null : e.Data as JsonObject;
        var state = (string?)body?["state"];
        if (state == "InProgress")
        {
            if (_acceptedAt is null && (string?)body?["playerResponse"] == "Accepted") { _acceptedAt = _time.GetTimestamp(); _accepts++; }
            return Task.CompletedTask;
        }
        if (_acceptedAt is not { } at) return Task.CompletedTask;
        _acceptedAt = null;
        var lasted = _time.GetElapsedTime(at);
        if (lasted >= LoadTime) Loaded = true;
        else if (!Loaded && state is not null) MaybeStuck = true;
        _log.LogInformation("Ready check ended {Ms:0} ms after the accept ({State}), accept {Count} since the client connected, sound loaded {Loaded}", lasted.TotalMilliseconds, state ?? "gone", _accepts, Loaded);
        return Task.CompletedTask;
    }

    public Task OnResyncAsync(CancellationToken ct)
    {
        _acceptedAt = null;
        _accepts = 0;
        Loaded = MaybeStuck = false;
        return Task.CompletedTask;
    }

    public Task OnChampSelectAsync(ChampSelectSession session, CancellationToken ct) => Task.CompletedTask;
}
