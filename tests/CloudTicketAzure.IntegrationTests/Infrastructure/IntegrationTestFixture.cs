using CloudTicketAzure.Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Testcontainers.Azurite;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(CloudTicketAzure.IntegrationTests.Infrastructure.IntegrationTestFixture))]

namespace CloudTicketAzure.IntegrationTests.Infrastructure;

public sealed class IntegrationTestFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _msSqlContainer;
    private readonly AzuriteContainer _azuriteContainer;
    private CloudTicketApiFactory? _factory;

    public IntegrationTestFixture()
    {
        _msSqlContainer = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .Build();

        _azuriteContainer = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:latest")
            .WithCommand("--skipApiVersionCheck", "--loose")
            .Build();
    }

    public string SqlConnectionString { get; private set; } = string.Empty;
    public string AzuriteConnectionString { get; private set; } = string.Empty;
    public CloudTicketApiFactory Factory => _factory ?? throw new InvalidOperationException("Fixture is not initialized.");
    public FakeServiceBusPublisher Publisher => Factory.Publisher;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(
            _msSqlContainer.StartAsync(),
            _azuriteContainer.StartAsync());

        var sqlBuilder = new SqlConnectionStringBuilder(_msSqlContainer.GetConnectionString())
        {
            InitialCatalog = "CloudTicketTestDb"
        };
        SqlConnectionString = sqlBuilder.ConnectionString;
        AzuriteConnectionString = _azuriteContainer.GetConnectionString();

        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(SqlConnectionString)
            .Options;

        await using (var dbContext = new ApplicationDbContext(dbOptions))
        {
            await dbContext.Database.MigrateAsync();
        }

        _factory = new CloudTicketApiFactory(SqlConnectionString, AzuriteConnectionString);
        // Trigger host initialization so OutboxProcessor is running before tests execute.
        _ = _factory.Services;
    }

    public HttpClient CreateClient()
    {
        return Factory.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _msSqlContainer.DisposeAsync();
        await _azuriteContainer.DisposeAsync();
    }
}
