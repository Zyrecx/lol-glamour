using System.Net;
using System.Text.Json.Nodes;
using Glamour.Core;
using Glamour.Host;
using Glamour.Lcu;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Glamour.Tests;

/// <summary>The "Accept sound stuck?" row: when it is offered, and that a mute of ours is always undone. The mixer is a fake, never the real one.</summary>
public sealed class ClientSoundTests : IDisposable
{
    private sealed class Mixer : IClientMixer
    {
        public int Sessions = 1;
        public bool Muted;
        public (int, int) SetMuted(bool muted)
        {
            if (Sessions == 0) return (0, 0);
            var changed = Muted == muted ? 0 : Sessions;
            Muted = muted;
            return (Sessions, changed);
        }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "glamour-sound-" + Guid.NewGuid().ToString("N"));
    private string Marker => Path.Combine(_dir, "client-muted");
    private readonly FakeTimeProvider _time = new();
    private readonly Mixer _mixer = new();
    private readonly AcceptSoundFeature _sound;
    private readonly ClientSoundFeature _f;

    public ClientSoundTests()
    {
        _sound = new AcceptSoundFeature(_time);
        _f = new ClientSoundFeature(_sound, _mixer, new EventHub(), Marker);
    }

    public void Dispose() { _f.Dispose(); if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private async Task Phase(string p) { await _sound.OnPhaseAsync(p, default); await _f.OnPhaseAsync(p, default); }

    private async Task Accept(int endsAfterMs)
    {
        await Phase("ReadyCheck");
        foreach (var state in new[] { "InProgress", "EveryoneReady" })
        {
            var e = new LcuEvent("/lol-matchmaking/v1/ready-check", "Update", new JsonObject { ["state"] = state, ["playerResponse"] = "Accepted" });
            await _sound.OnEventAsync(e, default);
            await _f.OnEventAsync(e, default);
            _time.Advance(TimeSpan.FromMilliseconds(endsAfterMs));
        }
        await Phase("ChampSelect");
    }

    [Fact]
    public async Task Offered_only_when_a_first_accept_ended_at_once()
    {
        await Accept(7000);
        Assert.Equal("ok", _f.State);
        await Accept(20); // the sound has loaded in this window
        Assert.Equal("ok", _f.State);
        await Phase("InProgress");
        await Accept(20);
        Assert.Equal("maybe-stuck", _f.State);
        await Phase("Matchmaking"); // a dodge: it plays on
        Assert.Equal("maybe-stuck", _f.State);
        await Phase("ReadyCheck"); // the client stops it here
        Assert.Equal("ok", _f.State);
    }

    [Theory]
    [InlineData("ReadyCheck")]
    [InlineData("WaitingForStats")]
    [InlineData("EndOfGame")]
    public async Task Mute_lasts_through_the_game_and_ends_with_it_or_with_the_next_match_found(string end)
    {
        await Accept(20);
        Assert.Null(_f.Mute());
        Assert.Equal("muted", _f.State);
        await Phase("GameStart");
        await Phase("InProgress");
        Assert.True(_mixer.Muted);
        await Phase(end);
        Assert.False(_mixer.Muted);
        Assert.False(File.Exists(Marker));
        Assert.Equal("ok", _f.State);
    }

    [Fact]
    public async Task Unmute_waits_for_the_new_client_window_and_survives_a_crash()
    {
        await Accept(20);
        _f.Mute();
        _mixer.Sessions = 0; // the window closed for the game
        await Phase("EndOfGame");
        Assert.True(File.Exists(Marker)); // still owed
        using var next = new ClientSoundFeature(new AcceptSoundFeature(_time), _mixer, new EventHub(), Marker); // Glamour started again
        _mixer.Sessions = 1;
        next.Restore();
        Assert.False(_mixer.Muted);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task A_client_the_user_muted_stays_muted()
    {
        _mixer.Muted = true;
        await Accept(20);
        Assert.Equal("League is already muted in Windows.", _f.Mute());
        await Phase("EndOfGame");
        _f.Restore();
        Assert.True(_mixer.Muted);
    }

    [Fact]
    public async Task Glamour_closing_unmutes()
    {
        await Accept(20);
        _f.Mute();
        await _f.StopAsync(default);
        Assert.False(_mixer.Muted);
    }

    [Fact]
    public async Task Api_mutes_and_unmutes_and_says_why_not()
    {
        var mixer = new Mixer();
        using var host = new TestHost(configure: s => s.AddSingleton<IClientMixer>(mixer));
        var pc = host.Client(TestHost.Loopback);
        Assert.Equal(HttpStatusCode.NoContent, (await pc.PostAsync("/api/client-sound/mute", null)).StatusCode);
        Assert.True(mixer.Muted);
        Assert.Equal(HttpStatusCode.NoContent, (await pc.PostAsync("/api/client-sound/unmute", null)).StatusCode);
        Assert.False(mixer.Muted);
        mixer.Sessions = 0;
        Assert.Equal(HttpStatusCode.Conflict, (await pc.PostAsync("/api/client-sound/mute", null)).StatusCode);
    }
}
