using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Sync;

public sealed class IdempotencyTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "idem_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Replayed_request_from_the_offline_queue_creates_one_expense_and_gets_the_same_answer()
    {
        var home = await Household.CreateAsync(api);
        var (bob, _) = await home.MemberAsync(LocationRole.Member, "bob");
        var key = Guid.NewGuid().ToString();

        async Task<HttpResponseMessage> PostAsync(HttpClient client)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/expenses")
            {
                Content = JsonContent.Create(new { amount = 120, currency = "UAH", location_id = home.Location, description = "Хліб офлайн" }),
            };
            request.Headers.Add("Idempotency-Key", key);
            return await client.SendAsync(request, Ct);
        }

        var first = await PostAsync(home.Owner);
        var again = await PostAsync(home.Owner);
        var other = await PostAsync(bob);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.True(again.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await again.Content.ReadAsStringAsync(Ct));
        Assert.False(other.Headers.Contains("Idempotent-Replayed"));
        var expenses = await home.Owner.GetFromJsonAsync<JsonElement>($"/expenses?location_id={home.Location}", Ct);
        Assert.Equal(2, expenses.EnumerateArray().Count(e => e.GetProperty("description").GetString() == "Хліб офлайн"));
    }

    public void Dispose() => api.Dispose();
}
