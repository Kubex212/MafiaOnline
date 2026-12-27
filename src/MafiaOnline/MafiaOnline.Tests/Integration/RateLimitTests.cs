using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MafiaOnline.Tests.Integration;

[Collection(IntegrationCollection.Name)]
[Trait("Category", "Integration")]
public class RateLimitTests
{
    private readonly InfraFixture _infra;

    public RateLimitTests(InfraFixture infra) => _infra = infra;

    [Fact]
    public async Task Creating_a_sixth_lobby_within_a_minute_is_rejected_with_retry_after()
    {
        using var factory = ApiFactory.Create(_infra); // own host, so its rate limit counters start at zero
        var player = await factory.CreateGuestAsync("Spammer");

        for (var i = 1; i <= 5; i++)
        {
            var ok = await player.Client.PostAsJsonAsync("/api/lobbies", new { nickname = player.Nickname });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        var rejected = await player.Client.PostAsJsonAsync("/api/lobbies", new { nickname = player.Nickname });

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.True(rejected.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using var body = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.True(body.RootElement.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Health_endpoint_is_never_rate_limited()
    {
        using var factory = ApiFactory.Create(_infra);
        var client = factory.CreateClient();

        for (var i = 0; i < 400; i++) // more than the general limit of 300 per minute
        {
            var response = await client.GetAsync("/health/live");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
