using System.Net.Http.Json;
using MafiaOnline.Api.Controllers;
using MafiaOnline.Api.Dtos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace MafiaOnline.Tests.Integration;

/// <summary>The real API host running against the containers from <see cref="InfraFixture"/>.</summary>
public sealed class ApiFactory : WebApplicationFactory<global::Api.Program>
{
    public const string NightTimersKey = "mafia:night-timers";

    private ApiFactory() { }

    // Program.cs reads these while it builds the service collection, which happens before any
    // WebApplicationFactory configuration callback runs, so environment variables are the only
    // reliable way in. Hosts are created one at a time, so setting process-wide values is safe.
    public static ApiFactory Create(string postgresConnectionString, string redisConnectionString)
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__MafiaDb", postgresConnectionString);
        Environment.SetEnvironmentVariable("Redis__ConnectionString", redisConnectionString);
        Environment.SetEnvironmentVariable("Discord__ClientId", "test");
        Environment.SetEnvironmentVariable("Discord__ClientSecret", "test");
        Environment.SetEnvironmentVariable("Google__ClientId", "test");
        Environment.SetEnvironmentVariable("Google__ClientSecret", "test");

        var factory = new ApiFactory();
        _ = factory.Server; // build the host now, while the environment variables above are in place
        return factory;
    }

    public static ApiFactory Create(InfraFixture infra)
        => Create(infra.PostgresConnectionString, infra.RedisConnectionString);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Not "Development": that would load the developer's user-secrets and appsettings.Development.json.
        builder.UseEnvironment("Testing");
    }

    public IDatabase Redis => Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

    /// <summary>Night timers currently scheduled for a lobby.</summary>
    public async Task<string[]> PendingNightTimersAsync(string lobbyCode)
    {
        var members = await Redis.SortedSetRangeByRankAsync(NightTimersKey);
        return members
            .Select(m => m.ToString())
            .Where(m => m.StartsWith(lobbyCode.ToUpperInvariant() + ":", StringComparison.Ordinal))
            .ToArray();
    }

    /// <summary>A guest user with its own session token.</summary>
    public async Task<TestPlayer> CreateGuestAsync(string nickname)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var session = await client.GetFromJsonAsync<SessionResponse>("/api/auth/session")
            ?? throw new InvalidOperationException("No session returned.");

        client.DefaultRequestHeaders.Add("X-Session-Token", session.Token);
        return new TestPlayer(client, nickname, session.UserId, session.Token!);
    }
}

public sealed record TestPlayer(HttpClient Client, string Nickname, Guid UserId, string Token)
{
    public async Task<LobbyResponse> CreateLobbyAsync()
        => await ReadAsync<LobbyResponse>(await Client.PostAsJsonAsync("/api/lobbies", new { nickname = Nickname }));

    public async Task<LobbyResponse> JoinAsync(string code)
        => await ReadAsync<LobbyResponse>(await Client.PostAsJsonAsync("/api/lobbies/join", new { code, nickname = Nickname }));

    public async Task<LobbyResponse> SetTurnDurationAsync(LobbyResponse lobby, int seconds)
    {
        lobby.Config.TurnDurationSeconds = seconds;
        return await ReadAsync<LobbyResponse>(
            await Client.PostAsJsonAsync($"/api/lobbies/{lobby.Code}/config", new { config = lobby.Config }));
    }

    /// <summary>Starts the game. The request returns once the first night has begun (about 8 seconds).</summary>
    public async Task StartAsync(string code)
        => (await Client.PostAsync($"/api/lobbies/{code}/start", null)).EnsureSuccessStatusCode();

    public async Task SkipNightAsync(string code)
        => (await Client.PostAsync($"/api/lobbies/{code}/night/skip", null)).EnsureSuccessStatusCode();

    public async Task<string> GetPhaseAsync(string code)
    {
        var state = await ReadAsync<ReconnectResponse>(await Client.PostAsync($"/api/lobbies/{code}/reconnect", null));
        return state.GamePhase;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>()
            ?? throw new InvalidOperationException("Empty response body.");
    }
}

public static class Scenario
{
    /// <summary>Four guests in one lobby (the minimum to start), with the host's turn timer set.</summary>
    public static async Task<(string Code, TestPlayer Host, TestPlayer[] All)> CreateReadyLobbyAsync(ApiFactory factory, int turnSeconds)
    {
        var host = await factory.CreateGuestAsync("Host");
        var lobby = await host.CreateLobbyAsync();

        var others = new List<TestPlayer>();
        foreach (var name in new[] { "Anna", "Bruno", "Clara" })
        {
            var player = await factory.CreateGuestAsync(name);
            await player.JoinAsync(lobby.Code);
            others.Add(player);
        }

        await host.SetTurnDurationAsync(lobby, turnSeconds);
        return (lobby.Code, host, new[] { host }.Concat(others).ToArray());
    }

    public static bool IsAfterNight(string phase) => phase is "day" or "gameover";

    public static async Task<T> WaitForAsync<T>(Func<Task<T>> probe, Func<T, bool> done, TimeSpan timeout, string description)
    {
        var deadline = DateTime.UtcNow + timeout;
        T last = await probe();

        while (!done(last))
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Timed out after {timeout.TotalSeconds:F0}s waiting for: {description}. Last value: {last}");

            await Task.Delay(500);
            last = await probe();
        }

        return last;
    }
}
