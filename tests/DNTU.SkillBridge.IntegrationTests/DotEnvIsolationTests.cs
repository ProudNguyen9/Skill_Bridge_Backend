using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DNTU.SkillBridge.IntegrationTests;

/// <summary>Test không được dùng database, email hay storage thật khai báo trong .env của máy dev.</summary>
[Collection(CatalogApiCollection.Name)]
public sealed class DotEnvIsolationTests(CatalogApiFactory factory)
{
    [Theory]
    [InlineData("Test")]
    [InlineData("Development")]
    public void Api_uses_the_isolated_test_database(string environment)
    {
        using var api = factory.WithWebHostBuilder(builder => builder.UseEnvironment(environment));
        using var scope = api.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var actual = new SqlConnectionStringBuilder(
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetConnectionString());
        var expected = new SqlConnectionStringBuilder(factory.ConnectionString);

        Assert.Equal(expected.DataSource, actual.DataSource);
        Assert.Equal(expected.InitialCatalog, actual.InitialCatalog);
        Assert.True(string.IsNullOrEmpty(configuration["Database:Host"]));
        Assert.True(string.IsNullOrEmpty(configuration["Email:ApiKey"]));
        Assert.True(string.IsNullOrEmpty(configuration["FILEBASE_ENDPOINT"]));
    }
}
