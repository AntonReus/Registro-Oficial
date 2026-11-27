using Microsoft.EntityFrameworkCore;

namespace Registration.Api.Data;

public sealed class RegistrationDbContext(DbContextOptions<RegistrationDbContext> options) : DbContext(options)
{
    public DbSet<RegistrationEntity> Registrations => Set<RegistrationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var registration = modelBuilder.Entity<RegistrationEntity>();
        registration.HasKey(item => item.Id);
        registration.Property(item => item.EventId).HasMaxLength(100).IsRequired();
        registration.Property(item => item.FullName).HasMaxLength(100).IsRequired();
        registration.Property(item => item.Email).HasMaxLength(254).IsRequired();
        registration.HasIndex(item => new { item.EventId, item.Email }).IsUnique();
    }
}
