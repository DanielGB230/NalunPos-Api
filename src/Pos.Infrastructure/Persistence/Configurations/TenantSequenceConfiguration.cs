using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pos.Infrastructure.Persistence.Sequences;

namespace Pos.Infrastructure.Persistence.Configurations;

public class TenantSequenceConfiguration : IEntityTypeConfiguration<TenantSequence>
{
    public void Configure(EntityTypeBuilder<TenantSequence> builder)
    {
        builder.ToTable("TenantSequences");

        builder.HasKey(s => new { s.TenantId, s.Name });

        builder.Property(s => s.TenantId)
            .ValueGeneratedNever();

        builder.Property(s => s.Name)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(s => s.LastValue)
            .IsRequired();

        builder.Property(s => s.RowVersion)
            .IsRowVersion()
            .HasDefaultValue(new byte[] { 0 });
    }
}
