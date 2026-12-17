using System.Net;
using CloudTicketAzure.IntegrationTests.Infrastructure;

namespace CloudTicketAzure.IntegrationTests.KnownDefects;

// Known defect D1: IdempotencyMiddleware resolves IIdempotencyService on every request, breaking GET /api/users when Table Storage is unreachable.
[Trait("Category", "KnownDefect")]
public sealed class DefectD1TableStorageOnReadTests
{
    private const string UnreachableTableStorageConnectionString =
        "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;" +
        "AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;" +
        "TableEndpoint=http://127.0.0.1:1/devstoreaccount1;";

    private readonly IntegrationTestFixture _fixture;

    public DefectD1TableStorageOnReadTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task GetUsers_returns_200_even_when_table_storage_is_unreachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new CloudTicketApiFactory(
            _fixture.SqlConnectionString,
            UnreachableTableStorageConnectionString,
            enableOutboxProcessor: false);

        using var client = factory.CreateClient();

        HttpResponseMessage response;
        try
        {
            response = await client.GetAsync("/api/users", ct);
        }
        catch (Exception ex)
        {
            Assert.Fail(
                $"Defect D1: GET /api/users should return 200 without contacting Table Storage, " +
                $"but middleware resolved IIdempotencyService and threw {ex.GetType().Name}: {ex.Message}");
            return;
        }

        using (response)
        {
            Assert.True(
                response.StatusCode == HttpStatusCode.OK,
                $"Defect D1: GET /api/users should return 200 without Table Storage, but returned {(int)response.StatusCode}.");
        }
    }
}
