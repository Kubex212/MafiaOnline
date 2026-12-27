namespace MafiaOnline.Tests.Integration;

/// <summary>
/// Night timers live in Redis rather than in process memory. These tests play real games over HTTP
/// (the first night starts about 8 seconds after the game is started, hence the generous timeouts).
/// </summary>
[Collection(IntegrationCollection.Name)]
[Trait("Category", "Integration")]
public class NightTimerTests
{
    private static readonly TimeSpan GameTimeout = TimeSpan.FromSeconds(45);

    private readonly InfraFixture _infra;

    public NightTimerTests(InfraFixture infra) => _infra = infra;

    [Fact]
    public async Task Night_is_resolved_by_the_redis_timer_when_nobody_acts()
    {
        using var factory = ApiFactory.Create(_infra);
        var (code, host, _) = await Scenario.CreateReadyLobbyAsync(factory, turnSeconds: 3);

        await host.StartAsync(code);

        Assert.Equal("night", await host.GetPhaseAsync(code));
        Assert.Single(await factory.PendingNightTimersAsync(code));

        var phase = await Scenario.WaitForAsync(
            () => host.GetPhaseAsync(code), Scenario.IsAfterNight, GameTimeout, "night to be resolved by its timer");

        Assert.True(Scenario.IsAfterNight(phase));
        Assert.Empty(await factory.PendingNightTimersAsync(code));
    }

    [Fact]
    public async Task Timer_is_cancelled_when_every_player_acts_before_the_deadline()
    {
        using var factory = ApiFactory.Create(_infra);
        var (code, host, players) = await Scenario.CreateReadyLobbyAsync(factory, turnSeconds: 120);

        await host.StartAsync(code);
        Assert.Single(await factory.PendingNightTimersAsync(code));

        foreach (var player in players)
            await player.SkipNightAsync(code);

        Assert.Empty(await factory.PendingNightTimersAsync(code));
        Assert.True(Scenario.IsAfterNight(await host.GetPhaseAsync(code)));
    }

    [Fact]
    public async Task Night_whose_timer_expired_while_the_app_was_down_is_resolved_after_restart()
    {
        string code;
        TestPlayer host;
        var original = ApiFactory.Create(_infra);

        try
        {
            (code, host, _) = await Scenario.CreateReadyLobbyAsync(original, turnSeconds: 3);
            await host.StartAsync(code);
            Assert.Single(await original.PendingNightTimersAsync(code));
        }
        finally
        {
            original.Dispose(); // the app goes down with the night still unresolved
        }

        await Task.Delay(TimeSpan.FromSeconds(5)); // deadline passes while nothing is running

        using var restarted = ApiFactory.Create(_infra);
        var sameHost = new TestPlayer(restarted.CreateClient(), host.Nickname, host.UserId, host.Token);
        sameHost.Client.DefaultRequestHeaders.Add("X-Session-Token", host.Token);

        var phase = await Scenario.WaitForAsync(
            () => sameHost.GetPhaseAsync(code), Scenario.IsAfterNight, GameTimeout, "overdue night to be resolved after restart");

        Assert.True(Scenario.IsAfterNight(phase));
        Assert.Empty(await restarted.PendingNightTimersAsync(code));
    }
}
