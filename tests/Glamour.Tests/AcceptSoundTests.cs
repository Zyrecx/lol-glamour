using System.Text.Json.Nodes;
using Glamour.Core;
using Glamour.Lcu;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Glamour.Tests;

public class AcceptSoundTests
{
    private sealed class Lines : ILogger<AcceptSoundFeature>
    {
        public List<string> All { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> format) => All.Add(format(state, e));
    }

    private readonly FakeTimeProvider _time = new();
    private readonly Lines _log = new();

    private static LcuEvent Check(string state, string response) =>
        new("/lol-matchmaking/v1/ready-check", "Update", new JsonObject { ["state"] = state, ["playerResponse"] = response });

    [Fact]
    public async Task Logs_how_soon_the_ready_check_ended_after_the_accept()
    {
        var f = new AcceptSoundFeature(_time, _log);
        await f.OnEventAsync(Check("InProgress", "None"), default);
        await f.OnEventAsync(Check("InProgress", "Accepted"), default);
        _time.Advance(TimeSpan.FromMilliseconds(40));
        await f.OnEventAsync(Check("InProgress", "Accepted"), default); // a timer tick does not restart the count
        _time.Advance(TimeSpan.FromMilliseconds(30));
        await f.OnEventAsync(Check("EveryoneReady", "Accepted"), default);
        await f.OnEventAsync(new("/lol-matchmaking/v1/ready-check", "Delete", null), default);
        Assert.Equal("Ready check ended 70 ms after the accept (EveryoneReady), accept 1 since the client connected, sound loaded False", Assert.Single(_log.All));
    }

    private async Task Accepted(AcceptSoundFeature f, int endsAfterMs)
    {
        await f.OnEventAsync(Check("InProgress", "Accepted"), default);
        _time.Advance(TimeSpan.FromMilliseconds(endsAfterMs));
        await f.OnEventAsync(Check("EveryoneReady", "Accepted"), default);
    }

    [Fact]
    public async Task Sound_counts_as_loaded_only_after_an_accept_that_gave_it_time_and_until_the_next_game()
    {
        var f = new AcceptSoundFeature(_time, _log);
        await Accepted(f, 19);
        Assert.False(f.Loaded);
        await Accepted(f, 900);
        Assert.True(f.Loaded);
        await f.OnPhaseAsync("ChampSelect", default);
        await f.OnPhaseAsync("Matchmaking", default); // a dodge keeps the window
        Assert.True(f.Loaded);
        await f.OnPhaseAsync("InProgress", default);
        Assert.False(f.Loaded);
        await Accepted(f, 900);
        await f.OnResyncAsync(default);
        Assert.False(f.Loaded);
    }
}
