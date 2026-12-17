using System.Net;
using System.Text.Json;
using CloudTicketAzure.IntegrationTests.Infrastructure;

namespace CloudTicketAzure.IntegrationTests.Users;

public sealed class GetUsersTests
{
    private readonly IntegrationTestFixture _fixture;

    public GetUsersTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task GetAll_returns_seeded_users()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync("/api/users", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var users = doc.RootElement.EnumerateArray()
            .Select(u => new
            {
                Id = u.GetProperty("id").GetGuid(),
                Email = u.GetProperty("email").GetString(),
                Name = u.GetProperty("name").GetString()
            })
            .ToList();

        var john = Assert.Single(users, u => u.Id == TestHelpers.JohnUserId);
        Assert.Equal(TestHelpers.JohnEmail, john.Email);
        Assert.Equal(TestHelpers.JohnName, john.Name);

        var jane = Assert.Single(users, u => u.Id == TestHelpers.JaneUserId);
        Assert.Equal(TestHelpers.JaneEmail, jane.Email);
        Assert.Equal(TestHelpers.JaneName, jane.Name);
    }
}
