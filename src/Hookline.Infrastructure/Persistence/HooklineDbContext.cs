using Hookline.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hookline.Infrastructure.Persistence;

/// <summary>
/// One database, four tables. Timestamps are stored as UTC ticks rather than text so range
/// queries and the claim statement are integer comparisons that an index can serve directly.
/// </summary>
public class HooklineDbContext : DbContext
{
    public HooklineDbContext(DbContextOptions<HooklineDbContext> options) : base(options)
    {
    }

    public DbSet<WebhookEndpoint> Endpoints => Set<WebhookEndpoint>();

    public DbSet<WebhookEvent> Events => Set<WebhookEvent>();

    public DbSet<Delivery> Deliveries => Set<Delivery>();

    public DbSet<DeliveryAttempt> Attempts => Set<DeliveryAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WebhookEndpoint>(builder =>
        {
            builder.ToTable("endpoints");
            builder.HasKey(e => e.Id);
            builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
            builder.Property(e => e.Name).HasColumnName("name").HasMaxLength(120).IsRequired();
            builder.Property(e => e.Url).HasColumnName("url").HasMaxLength(2048).IsRequired();
            builder.Property(e => e.EventTypes).HasColumnName("event_types").HasMaxLength(1000).IsRequired();
            builder.Property(e => e.IsActive).HasColumnName("is_active");
            builder.Property(e => e.SecretCipher).HasColumnName("secret_cipher").IsRequired();
            builder.Property(e => e.PreviousSecretCipher).HasColumnName("previous_secret_cipher");
            builder.Property(e => e.PreviousSecretExpiresAt).HasColumnName("previous_secret_expires_at").HasConversion(TicksConverter.Nullable);
            builder.Property(e => e.MaxAttempts).HasColumnName("max_attempts");
            builder.Property(e => e.RotationWindow).HasColumnName("rotation_window_ticks").HasConversion(TicksConverter.TimeSpan);
            builder.Property(e => e.CreatedAt).HasColumnName("created_at").HasConversion(TicksConverter.Required);
            builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasConversion(TicksConverter.Required);
            builder.HasIndex(e => e.IsActive);
        });

        modelBuilder.Entity<WebhookEvent>(builder =>
        {
            builder.ToTable("events");
            builder.HasKey(e => e.Id);
            builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
            builder.Property(e => e.Type).HasColumnName("type").HasMaxLength(100).IsRequired();
            builder.Property(e => e.Payload).HasColumnName("payload").IsRequired();
            builder.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(200).IsRequired();
            builder.Property(e => e.DeliveryCount).HasColumnName("delivery_count");
            builder.Property(e => e.CreatedAt).HasColumnName("created_at").HasConversion(TicksConverter.Required);
            builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasConversion(TicksConverter.Required);
            builder.HasIndex(e => e.IdempotencyKey).IsUnique();
            builder.HasIndex(e => e.CreatedAt);
        });

        modelBuilder.Entity<Delivery>(builder =>
        {
            builder.ToTable("deliveries");
            builder.HasKey(d => d.Id);
            builder.Property(d => d.Id).HasColumnName("id").ValueGeneratedNever();
            builder.Property(d => d.EventId).HasColumnName("event_id");
            builder.Property(d => d.EndpointId).HasColumnName("endpoint_id");
            builder.Property(d => d.Status).HasColumnName("status").HasConversion<int>();
            builder.Property(d => d.AttemptCount).HasColumnName("attempt_count");
            builder.Property(d => d.MaxAttempts).HasColumnName("max_attempts");
            builder.Property(d => d.AttemptCeiling).HasColumnName("attempt_ceiling");
            builder.Property(d => d.NextAttemptAt).HasColumnName("next_attempt_at").HasConversion(TicksConverter.Required);
            builder.Property(d => d.LeaseOwner).HasColumnName("lease_owner").HasMaxLength(100);
            builder.Property(d => d.LeaseExpiresAt).HasColumnName("lease_expires_at").HasConversion(TicksConverter.Nullable);
            builder.Property(d => d.LastStatusCode).HasColumnName("last_status_code");
            builder.Property(d => d.LastError).HasColumnName("last_error").HasMaxLength(1000);
            builder.Property(d => d.CompletedAt).HasColumnName("completed_at").HasConversion(TicksConverter.Nullable);
            builder.Property(d => d.ReplayCount).HasColumnName("replay_count");
            builder.Property(d => d.CreatedAt).HasColumnName("created_at").HasConversion(TicksConverter.Required);
            builder.Property(d => d.UpdatedAt).HasColumnName("updated_at").HasConversion(TicksConverter.Required);

            builder.HasOne(d => d.Event)
                .WithMany(e => e.Deliveries)
                .HasForeignKey(d => d.EventId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.HasOne(d => d.Endpoint)
                .WithMany()
                .HasForeignKey(d => d.EndpointId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasIndex(d => new { d.Status, d.NextAttemptAt }).HasDatabaseName("ix_deliveries_status_next_attempt");
            builder.HasIndex(d => d.EventId);
            builder.HasIndex(d => d.EndpointId);
        });

        modelBuilder.Entity<DeliveryAttempt>(builder =>
        {
            builder.ToTable("delivery_attempts");
            builder.HasKey(a => a.Id);
            builder.Property(a => a.Id).HasColumnName("id").ValueGeneratedNever();
            builder.Property(a => a.DeliveryId).HasColumnName("delivery_id");
            builder.Property(a => a.AttemptNumber).HasColumnName("attempt_number");
            builder.Property(a => a.StartedAt).HasColumnName("started_at").HasConversion(TicksConverter.Required);
            builder.Property(a => a.CompletedAt).HasColumnName("completed_at").HasConversion(TicksConverter.Required);
            builder.Property(a => a.StatusCode).HasColumnName("status_code");
            builder.Property(a => a.LatencyMs).HasColumnName("latency_ms");
            builder.Property(a => a.ResponseSnippet).HasColumnName("response_snippet").HasMaxLength(1024);
            builder.Property(a => a.Error).HasColumnName("error").HasMaxLength(1000);
            builder.Property(a => a.Outcome).HasColumnName("outcome").HasConversion<int>();
            builder.Property(a => a.SignatureTimestamp).HasColumnName("signature_timestamp");
            builder.Property(a => a.LeaseOwner).HasColumnName("lease_owner").HasMaxLength(100);
            builder.Property(a => a.CreatedAt).HasColumnName("created_at").HasConversion(TicksConverter.Required);
            builder.Property(a => a.UpdatedAt).HasColumnName("updated_at").HasConversion(TicksConverter.Required);

            builder.HasOne<Delivery>()
                .WithMany(d => d.Attempts)
                .HasForeignKey(a => a.DeliveryId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.HasIndex(a => new { a.DeliveryId, a.AttemptNumber }).IsUnique();
        });
    }
}
