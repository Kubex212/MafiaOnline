using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MafiaOnline.Api.Controllers;
using Testcontainers.Redis;

namespace MafiaOnline.Tests.Integration;

/// <summary>Uses its own Redis container, because the test stops it.</summary>
[Collection(IntegrationCollection.Name)]
[Trait("Category", "Integration")]
public class RedisOutageTests : IAsyncLifetime
{
    private readonly InfraFixture _infra;
    private readonly RedisContainer _redis = new RedisBuilder().WithImage("redis:7-alpine").Build();
    private ApiFactory _factory = null!;

    public RedisOutageTests(InfraFixture infra) => _infra = infra;

    public async Task InitializeAsync()
    {
        await _redis.StartAsync();
        _factory = ApiFactory.Create(_infra.PostgresConnectionString, _redis.GetConnectionString());
    }

    public async Task DisposeAsync()
    {
        _factory.Dispose();
        await _redis.DisposeAsync();
    }

    [Fact]
    public async Task Sessions_keep_working_from_postgres_when_redis_goes_down()
    {
        var player = await _factory.CreateGuestAsync("Survivor");

        await _redis.StopAsync();

        var health = await Scenario.WaitForAsync(
            async () => await ReadHealthStatusAsync(),
            status => status == "Degraded",
            TimeSpan.FromSeconds(30),
            "health to report Degraded once Redis is gone");
        Assert.Equal("Degraded", health);

        var session = await player.Client.GetFromJsonAsync<SessionResponse>("/api/auth/session");

        Assert.Equal(player.UserId, session!.UserId);
        Assert.Null(session.Token); // still recognised, so no new guest was created
    }

    private async Task<string> ReadHealthStatusAsync()
    {
        var response = await _factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // Degraded is still HTTP 200
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("status").GetString()!;
    }
}
