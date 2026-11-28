using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Kinorascope.Infrastructure.Persistence;

/// <summary>Used only by <c>dotnet ef</c> to create migrations (points at a throw-away database file).</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<KinorascopeDbContext>
{
    /// <inheritdoc />
    public KinorascopeDbContext CreateDbContext(string[] args)
    {
        var path = Path.Combine(Path.GetTempPath(), "kinorascope-design-time.db3");
        var options = new DbContextOptionsBuilder<KinorascopeDbContext>()
            .UseSqlite(DependencyInjection.BuildConnectionString(path))
            .UseSnakeCaseNamingConvention()
            .Options;
        return new KinorascopeDbContext(options);
    }
}
