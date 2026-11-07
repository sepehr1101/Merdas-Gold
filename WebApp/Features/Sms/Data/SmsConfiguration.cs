using MerdasGold.Features.Sms.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MerdasGold.Features.Sms.Data;

public sealed class SmsSettingsConfiguration : IEntityTypeConfiguration<SmsSettings>
{
    public void Configure(EntityTypeBuilder<SmsSettings> builder)
    {
        builder.ToTable("SmsSettings", t => t.HasCheckConstraint("CK_SmsSettings_SingleRow", "[Id] = 1"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ProtectedApiKey).HasMaxLength(2000);
        builder.Property(x => x.SenderLine).HasMaxLength(20);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasData(new { Id = 1, Enabled = false, OtpEnabled = true, SalesEnabled = true, ProtectedApiKey = "", SenderLine = "" });
    }
}

public sealed class SmsMessageConfiguration : IEntityTypeConfiguration<SmsMessage>
{
    public void Configure(EntityTypeBuilder<SmsMessage> builder)
    {
        builder.ToTable("SmsMessages");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EventKey).HasMaxLength(100);
        builder.HasIndex(x => x.EventKey).IsUnique();
        builder.HasIndex(x => new { x.State, x.Id });
        builder.Property(x => x.Mobile).HasMaxLength(11);
        builder.Property(x => x.Body).HasMaxLength(2000);
        builder.Property(x => x.SenderLine).HasMaxLength(20);
        builder.Property(x => x.Result).HasMaxLength(300);
    }
}
