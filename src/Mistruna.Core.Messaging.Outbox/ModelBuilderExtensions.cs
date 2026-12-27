using Microsoft.EntityFrameworkCore;

namespace Mistruna.Core.Messaging.Outbox;

/// <summary>Tables of the outbox and the inbox.</summary>
public static class ModelBuilderExtensions
{
    /// <summary>Adds the tables <c>OutboxMessages</c> and <c>InboxMessages</c> to the model.</summary>
    public static ModelBuilder AddMistrunaMessaging(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<OutboxMessage>(message =>
        {
            message.ToTable("OutboxMessages");
            message.HasKey(m => m.Id);
            message.Property(m => m.Id).ValueGeneratedNever();
            message.Property(m => m.Sequence).ValueGeneratedOnAdd();
            message.Property(m => m.Name).HasMaxLength(200);
            message.Property(m => m.Payload).HasColumnType("jsonb");
            message.Property(m => m.TraceParent).HasMaxLength(100);
            message.HasIndex(m => m.Sequence).HasFilter("\"SentAt\" IS NULL").HasDatabaseName("IX_OutboxMessages_Waiting");
        });

        modelBuilder.Entity<InboxMessage>(message =>
        {
            message.ToTable("InboxMessages");
            message.HasKey(m => new { m.MessageId, m.Queue });
            message.Property(m => m.Queue).HasMaxLength(200);
            message.HasIndex(m => m.HandledAt);
        });

        return modelBuilder;
    }
}
