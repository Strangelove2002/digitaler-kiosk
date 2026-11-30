using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data;

/// <summary>Einfache Factory, damit WPF-Oberfläche und Webserver je Vorgang einen eigenen DbContext nutzen.</summary>
public class KioskDbContextFactory : IDbContextFactory<KioskDbContext>
{
    private readonly DbContextOptions<KioskDbContext> _options;
    public KioskDbContextFactory(DbContextOptions<KioskDbContext> options) => _options = options;
    public KioskDbContext CreateDbContext() => new(_options);
}
