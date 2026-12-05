using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal sealed class DemoRequestConfiguration : IEntityTypeConfiguration<DemoRequest>
{
    public void Configure(EntityTypeBuilder<DemoRequest> builder)
    {
        builder.ToTable("demo_requests");
        builder.HasKey(request => request.Id);
        builder.Property(request => request.Id).ValueGeneratedNever();
        builder.Property(request => request.Name).HasMaxLength(DemoRequest.MaximumName).IsRequired();
        builder.Property(request => request.Company).HasMaxLength(DemoRequest.MaximumCompany).IsRequired();
        builder.Property(request => request.Email).HasMaxLength(DemoRequest.MaximumEmail).IsRequired();
        builder.Property(request => request.Message).HasMaxLength(DemoRequest.MaximumMessage).IsRequired();
        builder.Property(request => request.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.HasIndex(request => request.CreatedAt);
    }
}

internal sealed class DemoRequestEmailOptInConfiguration : IEntityTypeConfiguration<DemoRequestEmailOptIn>
{
    public void Configure(EntityTypeBuilder<DemoRequestEmailOptIn> builder)
    {
        builder.ToTable("demo_request_email_optins");
        builder.HasKey(optIn => optIn.UserId);
        builder.Property(optIn => optIn.UserId).HasConversion<UserIdConverter>().ValueGeneratedNever();
        builder.Property(optIn => optIn.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.HasOne<User>().WithMany().HasForeignKey(optIn => optIn.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
