using DevHub.Domain.Authentication;
using DevHub.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DevHub.Infrastructure.Persistence.Configurations;

internal sealed class DesktopSignInCodeConfiguration : IEntityTypeConfiguration<DesktopSignInCode>
{
    public void Configure(EntityTypeBuilder<DesktopSignInCode> code)
    {
        code.ToTable("DesktopSignInCodes");
        code.HasKey(value => value.CodeHash);
        code.Property(value => value.CodeHash).HasMaxLength(64).IsUnicode(false);
        code.Property(value => value.Challenge).HasMaxLength(43).IsUnicode(false).IsRequired();
        code.HasIndex(value => value.ExpiresAtUtc);
        code.HasOne<User>().WithMany().HasForeignKey(value => value.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
