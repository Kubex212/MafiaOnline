using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MafiaOnline.Api.Controllers;

namespace MafiaOnline.Tests.Integration;

[Collection(IntegrationCollection.Name)]
[Trait("Category", "Integration")]
public class SessionAndHealthTests : IDisposable
{
    private readonly ApiFactory _factory;

    public SessionAndHealthTests(InfraFixture infra) => _factory = ApiFactory.Create(infra);

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Health_reports_postgres_and_redis_healthy()
    {
        var response = await _factory.CreateClient().GetAsync("/health");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", body.RootElement.GetProperty("status").GetString());

        var checks = body.RootElement.GetProperty("checks").EnumerateArray()
            .ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("status").GetString());
        Assert.Equal("Healthy", checks["postgres"]);
        Assert.Equal("Healthy", checks["redis"]);
    }

    [Fact]
    public async Task Liveness_probe_answers_without_touching_dependencies()
    {
        var response = await _factory.CreateClient().GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Guest_session_token_is_accepted_and_cached_in_redis()
    {
        var player = await _factory.CreateGuestAsync("Cached");

        // A valid token is recognised: no new session is issued.
        var again = await player.Client.GetFromJsonAsync<SessionResponse>("/api/auth/session");
        Assert.Equal(player.UserId, again!.UserId);
        Assert.Null(again.Token);

        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(player.Token))).ToLowerInvariant();
        Assert.True(await _factory.Redis.KeyExistsAsync($"mafia:session:{tokenHash}"));
    }

    [Fact]
    public async Task Unknown_token_is_not_authenticated()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Session-Token", "definitely-not-a-real-token");

        var session = await client.GetFromJsonAsync<SessionResponse>("/api/auth/session");

        Assert.NotNull(session!.Token); // treated as a new visitor and given a fresh guest session
    }
}
