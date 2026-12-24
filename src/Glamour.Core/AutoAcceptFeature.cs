using Glamour.Lcu;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Glamour.Core;

/// <summary>
/// Mode Always accepts <see cref="Delay"/> after the ready check opens; a waiting accept can be cancelled for this match
/// (<see cref="CancelPending"/>) and stops by itself when the ready check ends or is answered elsewhere (INSIGHTS "Ready check").
/// Phone leaves the decision to the phone, Off does nothing.
/// </summary>
public sealed class AutoAcceptFeature(IActionGateway gateway, GlamourSettings settings, AutomationGate? gate = null, TimeProvider? time = null,
    ILogger<AutoAcceptFeature>? log = null) : IFeature
{
    private const string ReadyCheckPath = "/lol-matchmaking/v1/ready-check";
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _log = log ?? NullLogger<AutoAcceptFeature>.Instance;
    private readonly object _lock = new();
    private CancellationTokenSource? _pending;

    /// <summary>The waiting accept (tests await it).</summary>
    public Task Idle { get; private set; } = Task.CompletedTask;

    private bool Active => gate?.Active ?? true;

    /// <summary>
    /// How long after the ready check opens Glamour accepts. Not a setting: being the last to accept before the client's accept sound has loaded leaves it
    /// playing (<see cref="AcceptSoundFeature"/>). In 40 logged matches where the others finished after me, the first was complete at 2.9 s; at 5 s it was 18 of them.
    /// </summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(2);

    public Task OnPhaseAsync(string phase, CancellationToken ct)
    {
        if (phase != "ReadyCheck") { Stop(); return Task.CompletedTask; }
        if (settings.AutoAccept != AutoAcceptMode.Always || !Active || _custom) return Task.CompletedTask;

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_lock) { _pending?.Cancel(); _pending = cts; }
        gate?.SetAcceptPending(_time.GetUtcNow() + Delay);
        _log.LogInformation("Accepting in {Delay:0.0}s unless cancelled", Delay.TotalSeconds);
        Idle = AcceptLaterAsync(cts);
        return Task.CompletedTask;
    }

    private async Task AcceptLaterAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(Delay, _time, cts.Token);
            // Settings or the switch may have changed while waiting.
            if (settings.AutoAccept == AutoAcceptMode.Always && Active) await gateway.AcceptReadyCheckAsync(cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _log.LogError(e, "Delayed accept failed"); }
        finally { Finish(cts); cts.Dispose(); } // disposed here, its only owner: a linked source stays registered on the host's lifetime token until then
    }

    /// <summary>Stops the waiting accept for this match only; the setting stays. False when nothing was waiting.</summary>
    public bool CancelPending()
    {
        lock (_lock)
            if (_pending is null) return false;
        _log.LogInformation("Delayed accept cancelled for this match");
        Stop();
        return true;
    }

    private void Stop()
    {
        CancellationTokenSource? cts;
        lock (_lock) { cts = _pending; _pending = null; }
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { } // the wait finished at this very moment
        gate?.SetAcceptPending(null);
    }

    private void Finish(CancellationTokenSource cts)
    {
        lock (_lock)
        {
            if (_pending != cts) return; // replaced or stopped already
            _pending = null;
        }
        gate?.SetAcceptPending(null);
    }

    // A custom game passes through ReadyCheck for a moment with nothing to accept (accept -> 500, LIVE glamour.log 2026-10-08 21:33:54).
    private bool _custom;

    /// <summary>Accepted or declined in the client (or from the phone): nothing left to wait for. Also notes whether the lobby is a custom game.</summary>
    public Task OnEventAsync(LcuEvent e, CancellationToken ct)
    {
        if (e.Uri == "/lol-lobby/v2/lobby") _custom = e.EventType != "Delete" && e.Data?["gameConfig"]?["isCustom"]?.GetValue<bool>() == true;
        if (e.Uri == ReadyCheckPath && (e.EventType == "Delete" || e.Data?["playerResponse"]?.GetValue<string>() is "Accepted" or "Declined")) Stop();
        return Task.CompletedTask;
    }

    public Task OnChampSelectAsync(ChampSelectSession session, CancellationToken ct) => Task.CompletedTask;
}
