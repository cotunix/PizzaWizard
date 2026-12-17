using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PizzaWizard.Data;

namespace PizzaWizard.Tests.Api;

/// <summary>Runs the real API in memory against its own throwaway SQLite file.</summary>
public sealed class PizzaWizardApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath =
        Path.Combine(Path.GetTempPath(), $"pizzawizard-tests-{Guid.NewGuid():N}.db");

    /// <summary>Lets a test line up concurrent saves. Does nothing unless armed.</summary>
    public SaveBarrier SaveBarrier { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:PizzaWizard", $"Data Source={_dbPath}");
        builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<PizzaWizardDbContext>(options => options.AddInterceptors(SaveBarrier)));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(_dbPath);
        }
        catch (IOException)
        {
            // Best effort; it's in the temp folder.
        }
    }
}
