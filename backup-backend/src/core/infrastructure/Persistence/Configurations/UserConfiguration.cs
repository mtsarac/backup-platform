using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users", table =>
        {
            table.HasCheckConstraint("ck_users_id_nonempty", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_users_display_name_nonblank", "\"DisplayName\" ~ '[^[:space:]]'");
            table.HasCheckConstraint("ck_users_role", "\"Role\" IN (1, 2)");
        });
        builder.HasKey(user => user.Id);
        builder.Property(user => user.Id)
            .HasConversion<UserIdConverter>()
            .HasColumnType("uuid")
            .ValueGeneratedNever()
            .IsRequired();
        builder.Property(user => user.DisplayName).IsRequired();
        builder.Property(user => user.Role).HasConversion<int>().HasDefaultValue(UserRole.UserAdmin).IsRequired();
        builder.Property(user => user.IsManuallyDisabled).HasDefaultValue(false).IsRequired();
        builder.Property(user => user.IsSecurityDisabled).HasDefaultValue(false).IsRequired();
        builder.Property(user => user.IsNoMembershipDisabled).HasDefaultValue(false).IsRequired();
        builder.Property(user => user.ManualDisableReason).HasMaxLength(500);
        builder.Property(user => user.DeletionRequestedAt).HasColumnType("timestamp with time zone");
        builder.Property<uint>("xmin").IsRowVersion();
        builder.Ignore(user => user.IsDisabled);
        builder.Ignore(user => user.IsDeletionRequested);
    }
}
