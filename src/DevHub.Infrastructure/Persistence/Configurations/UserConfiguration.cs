using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using DevHub.Domain.Users;

namespace DevHub.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");

        builder.HasKey(user => user.Id);

        builder.Property(user => user.Email)
            .HasMaxLength(320)
            .IsRequired();

        builder.Property(user => user.NormalizedEmail)
            .HasMaxLength(320)
            .IsRequired();

        builder.HasIndex(user => user.NormalizedEmail)
            .IsUnique();

        builder.Property(user => user.Username)
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(user => user.NormalizedUsername)
            .HasMaxLength(30)
            .IsRequired();

        builder.HasIndex(user => user.NormalizedUsername)
            .IsUnique();

        builder.Property(user => user.FirstName)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(user => user.LastName)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(user => user.DateOfBirth)
            .HasColumnType("date");

        builder.Property(user => user.PasswordHash)
            .HasMaxLength(512);

        builder.Property(user => user.AvatarUrl)
            .HasMaxLength(DevHub.Domain.Common.AvatarImage.MaxLength);

        builder.Property(user => user.DiscoveryDisplayName).HasMaxLength(60);
        builder.Property(user => user.DiscoveryHeadline).HasMaxLength(80);
        builder.Property(user => user.DiscoveryBio).HasMaxLength(10_000);
        builder.Property(user => user.DiscoveryAccent).HasMaxLength(12);

        builder.Ignore(user => user.HasPassword);

        builder.Property(user => user.CreatedAtUtc)
            .IsRequired();

        builder.Property(user => user.UpdatedAtUtc);
    }
}
