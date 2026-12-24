using Glamour.Core;
using Glamour.Lcu;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Glamour.Host;

/// <summary>The League client's own sound in the Windows volume mixer. Never the game (another program) and never the client's settings.</summary>
public interface IClientMixer
{
    /// <summary>Mutes or unmutes every sound session of the running client: how many there are, and how many were not that way already.</summary>
    (int Found, int Changed) SetMuted(bool muted);
}

/// <summary>For tests and hosts without a client.</summary>
public sealed class NoClientMixer : IClientMixer { public (int, int) SetMuted(bool muted) => (0, 0); }

/// <summary>
/// The way out when the accept sound may be stuck (<see cref="AcceptSoundFeature.MaybeStuck"/>): mutes the client on the user's tap, until the next match
/// found or the end of the game. Windows remembers a mute for the next client window too, so a marker file stays until the client was really unmuted,
/// also across a Glamour crash.
/// </summary>
public sealed class ClientSoundFeature(AcceptSoundFeature sound, IClientMixer mixer, EventHub events, string markerPath, ILogger<ClientSoundFeature>? log = null) : BackgroundService, IFeature
{
    public const string Ok = "ok", MaybeStuck = "maybe-stuck", Muted = "muted";
    private static readonly HashSet<string> UnmuteOn = ["ReadyCheck", "WaitingForStats", "PreEndOfGame", "EndOfGame"];
    private readonly ILogger _log = log ?? NullLogger<ClientSoundFeature>.Instance;
    private readonly object _lock = new();
    private bool _muted;
    private string _published = Ok;

    public string State { get { lock (_lock) return _muted ? Muted : sound.MaybeStuck ? MaybeStuck : Ok; } }
    public object Snapshot() => new { state = State };

    /// <summary>Null when muted, else why not.</summary>
    public string? Mute()
    {
        lock (_lock)
        {
            if (_muted) return null;
            var owed = File.Exists(markerPath); // an earlier mute of ours not undone yet: what is muted now is ours, not the user's
            Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
            File.WriteAllText(markerPath, ""); // first, so a crash right after the mute is still undone
            var (found, changed) = mixer.SetMuted(true);
            if (!owed && changed == 0)
            {
                File.Delete(markerPath);
                return found == 0 ? "League is not playing any sound." : "League is already muted in Windows.";
            }
            _muted = true;
            _log.LogInformation("Client muted ({Changed} of {Found} sound sessions)", changed, found);
        }
        Publish();
        return null;
    }

    public void Unmute()
    {
        lock (_lock) { _muted = false; Restore(); }
        Publish();
    }

    /// <summary>Undoes a mute of ours; with no client sound open yet it stays owed and <see cref="ExecuteAsync"/> tries again.</summary>
    public void Restore()
    {
        lock (_lock)
        {
            if (_muted || !File.Exists(markerPath) || mixer.SetMuted(false).Found == 0) return;
            File.Delete(markerPath);
            _log.LogInformation("Client unmuted");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            do
            {
                try { Restore(); }
                catch (Exception e) { _log.LogWarning("Unmuting the client failed: {Message}", e.Message); }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Glamour closing: nobody would be left to unmute.</summary>
    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        try { Unmute(); } catch (Exception e) { _log.LogWarning("Unmuting the client failed: {Message}", e.Message); }
    }

    public Task OnPhaseAsync(string phase, CancellationToken ct)
    {
        if (UnmuteOn.Contains(phase)) EndMute();
        Publish();
        return Task.CompletedTask;
    }

    public Task OnResyncAsync(CancellationToken ct) { EndMute(); Publish(); return Task.CompletedTask; }
    public Task OnEventAsync(LcuEvent e, CancellationToken ct) { Publish(); return Task.CompletedTask; }
    public Task OnChampSelectAsync(ChampSelectSession session, CancellationToken ct) => Task.CompletedTask;

    private void EndMute()
    {
        lock (_lock) { if (!_muted) return; }
        try { Unmute(); } catch (Exception e) { _log.LogWarning("Unmuting the client failed: {Message}", e.Message); } // still owed: tried again
    }

    private void Publish()
    {
        lock (_lock)
        {
            var state = State;
            if (state == _published) return;
            _published = state;
            events.Publish("client-sound", new { state });
        }
    }
}
