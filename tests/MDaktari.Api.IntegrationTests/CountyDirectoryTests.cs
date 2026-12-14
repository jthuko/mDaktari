using System.Net;
using System.Net.Http.Json;
using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests(ITestOutputHelper output)
{
    // Public county codes from the First Schedule of the Constitution of Kenya.
    // This fixture is maintained independently of the application's seed data.
    private static readonly int[] ExpectedCodes =
    [
         1,  2,  3,  4,  5,  6,  7,  8,  9, 10,
        11, 12, 13, 14, 15, 16, 17, 18, 19, 20,
        21, 22, 23, 24, 25, 26, 27, 28, 29, 30,
        31, 32, 33, 34, 35, 36, 37, 38, 39, 40,
        41, 42, 43, 44, 45, 46, 47
    ];

    [Fact]
    public Task Directory_returns_every_expected_county_from_a_fresh_sql_server_database() => WithFreshDatabaseAsync(async factory =>
    {
            using var client = factory.CreateClient();
            using var response = await client.GetAsync("/api/coverage/counties");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var counties = await response.Content.ReadFromJsonAsync<CountyResponse[]>();
            Assert.NotNull(counties);
            Assert.Equal(47, counties.Length);
            Assert.Equal(ExpectedCodes, counties.Select(county => county.Code).Order().ToArray());
    });

    private async Task WithFreshDatabaseAsync(Func<WebApplicationFactory<Program>, Task> verify, Func<CoverageContext, Task>? beforeMigration = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var configuredConnection = Environment.GetEnvironmentVariable("ConnectionStrings__MDaktari");
        if (string.IsNullOrWhiteSpace(configuredConnection))
            throw new InvalidOperationException("Set ConnectionStrings__MDaktari for the local SQL Server integration test.");

        var databaseName = $"MDaktariIntegration_{Guid.NewGuid():N}";
        var connection = new SqlConnectionStringBuilder(configuredConnection)
        {
            InitialCatalog = "master",
            AttachDBFilename = "",
            Pooling = false
        };

        await using var admin = new SqlConnection(connection.ConnectionString);
        await admin.OpenAsync();

        // CREATE fails on a collision. Cleanup only starts after this test owns the database.
        await using var create = admin.CreateCommand();
        create.CommandText = $"CREATE DATABASE [{databaseName}]";
        await create.ExecuteNonQueryAsync();

        try
        {
            output.WriteLine($"Created {databaseName}.");
            connection.InitialCatalog = databaseName;
            await using var factory = new CountyApiFactory(connection.ConnectionString, configureServices);
            factory.UseKestrel(0);

            var options = new DbContextOptionsBuilder<CoverageContext>()
                .UseSqlServer(connection.ConnectionString)
                .Options;
            await using (var database = new CoverageContext(options))
            {
                if (beforeMigration is not null) await beforeMigration(database);
                await database.Database.MigrateAsync();
            }

            factory.StartServer();
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var applicationDatabase = scope.ServiceProvider.GetRequiredService<CoverageContext>();
                Assert.Equal(databaseName, applicationDatabase.Database.GetDbConnection().Database);
            }

            await verify(factory);
        }
        finally
        {
            await using var drop = admin.CreateCommand();
            drop.CommandText = $"DROP DATABASE [{databaseName}]";
            await drop.ExecuteNonQueryAsync();
            output.WriteLine($"Dropped {databaseName}.");
        }
    }

    private sealed record CountyResponse(int Code);

    private sealed class CountyApiFactory(string connectionString, Action<IServiceCollection>? configureServices) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:MDaktari", connectionString);
            if (configureServices is not null) builder.ConfigureServices(configureServices);
        }
    }
}
