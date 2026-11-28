using Microsoft.EntityFrameworkCore;
using RemoteSqlite.EntityFrameworkCore;

namespace SqlTest;

public sealed class DemoContext : DbContext
{
    private readonly string _connectionString;

    public DemoContext(string connectionString)
    {
        _connectionString = connectionString;
    }

    public DbSet<Articolo> Articoli => Set<Articolo>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        // Provider custom: EF genera SQL e lo esegue tramite DbConnection/DbCommand di
        // RemoteSqlite, incluso EnsureCreated (senza cast a SqliteConnection).
        options.UseRemoteSqlite(_connectionString);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Articolo>(entity =>
        {
            entity.ToTable("Articoli");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Nome).IsRequired();
        });
    }
}
