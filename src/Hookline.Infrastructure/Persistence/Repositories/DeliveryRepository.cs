using System.Data.Common;
using Hookline.Application.Abstractions;
using Hookline.Domain.Entities;
using Hookline.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Hookline.Infrastructure.Persistence.Repositories;

public sealed class DeliveryRepository : IDeliveryRepository
{
    /// <summary>
    /// One statement claims a batch: the sub-select picks the due rows, the UPDATE takes them,
    /// and RETURNING hands back exactly the rows this worker now owns. SQLite runs it under the
    /// database write lock, so two workers issuing it at the same time are serialised and the
    /// second one cannot see the rows the first one already moved to InFlight.
    ///
    /// A row whose lease expired is claimable again: that is how a delivery is recovered after
    /// a worker dies mid-send. The attempt counter is incremented here rather than on the
    /// result, so a crashed attempt still consumes one of the allowed attempts.
    /// </summary>
    private const string ClaimSql = """
        UPDATE deliveries
        SET status = 1,
            lease_owner = @owner,
            lease_expires_at = @lease_expires_at,
            attempt_count = attempt_count + 1,
            updated_at = @now
        WHERE id IN (
            SELECT id
            FROM deliveries
            WHERE (status = 0 AND next_attempt_at <= @now)
               OR (status = 1 AND lease_expires_at IS NOT NULL AND lease_expires_at <= @now)
            ORDER BY next_attempt_at
            LIMIT @limit
        )
        RETURNING id;
        """;

    private const string ReplayOneSql = """
        UPDATE deliveries
        SET status = 0,
            attempt_ceiling = attempt_count + max_attempts,
            next_attempt_at = @now,
            completed_at = NULL,
            last_error = NULL,
            last_status_code = NULL,
            lease_owner = NULL,
            lease_expires_at = NULL,
            replay_count = replay_count + 1,
            updated_at = @now
        WHERE id = @id AND status = 3;
        """;

    private const string ReplayEventSql = """
        UPDATE deliveries
        SET status = 0,
            attempt_ceiling = attempt_count + max_attempts,
            next_attempt_at = @now,
            completed_at = NULL,
            last_error = NULL,
            last_status_code = NULL,
            lease_owner = NULL,
            lease_expires_at = NULL,
            replay_count = replay_count + 1,
            updated_at = @now
        WHERE event_id = @event_id AND status = 3;
        """;

    private readonly HooklineDbContext _db;

    public DeliveryRepository(HooklineDbContext db) => _db = db;

    public async Task<IReadOnlyList<Guid>> ClaimDueAsync(
        string owner,
        int limit,
        TimeSpan lease,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var claimed = new List<Guid>();

        await _db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = _db.Database.GetDbConnection().CreateCommand();
            command.CommandText = ClaimSql;
            AddParameter(command, "@owner", owner);
            AddParameter(command, "@now", now.Ticks);
            AddParameter(command, "@lease_expires_at", now.Add(lease).Ticks);
            AddParameter(command, "@limit", limit);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                claimed.Add(Guid.Parse(reader.GetString(0)));
            }
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }

        return claimed;
    }

    public async Task<Delivery?> GetByIdAsync(Guid id, bool includeAttempts, CancellationToken cancellationToken)
    {
        var query = _db.Deliveries
            .AsNoTracking()
            .Include(d => d.Event)
            .Include(d => d.Endpoint)
            .AsQueryable();

        if (includeAttempts)
        {
            query = query.Include(d => d.Attempts);
        }

        return await query.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
    }

    public async Task<Delivery?> GetForProcessingAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Deliveries
            .Include(d => d.Event)
            .Include(d => d.Endpoint)
            .FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Delivery>> ListByEventAsync(Guid eventId, CancellationToken cancellationToken) =>
        await _db.Deliveries
            .AsNoTracking()
            .Include(d => d.Event)
            .Include(d => d.Endpoint)
            .Include(d => d.Attempts)
            .Where(d => d.EventId == eventId)
            .OrderBy(d => d.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Delivery>> ListAsync(
        DeliveryStatus? status,
        Guid? endpointId,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = _db.Deliveries
            .AsNoTracking()
            .Include(d => d.Event)
            .Include(d => d.Endpoint)
            .Include(d => d.Attempts)
            .AsQueryable();

        if (status is not null)
        {
            query = query.Where(d => d.Status == status);
        }

        if (endpointId is not null)
        {
            query = query.Where(d => d.EndpointId == endpointId);
        }

        return await query
            .OrderByDescending(d => d.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task AddAttemptAsync(DeliveryAttempt attempt, CancellationToken cancellationToken)
    {
        _db.Attempts.Add(attempt);
        await Task.CompletedTask;
    }

    public async Task<bool> ReplayAsync(Guid deliveryId, DateTime now, CancellationToken cancellationToken)
    {
        var affected = await ExecuteUpdateAsync(ReplayOneSql, cancellationToken, ("@id", deliveryId.ToString().ToUpperInvariant()), ("@now", now.Ticks));
        return affected > 0;
    }

    public async Task<int> ReplayEventAsync(Guid eventId, DateTime now, CancellationToken cancellationToken) =>
        await ExecuteUpdateAsync(ReplayEventSql, cancellationToken, ("@event_id", eventId.ToString().ToUpperInvariant()), ("@now", now.Ticks));

    public async Task<DeliveryStatusCounts> CountByStatusAsync(CancellationToken cancellationToken)
    {
        var counts = await _db.Deliveries
            .AsNoTracking()
            .GroupBy(d => d.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        int CountOf(DeliveryStatus status) => counts.FirstOrDefault(c => c.Status == status)?.Count ?? 0;

        return new DeliveryStatusCounts(
            CountOf(DeliveryStatus.Pending),
            CountOf(DeliveryStatus.InFlight),
            CountOf(DeliveryStatus.Succeeded),
            CountOf(DeliveryStatus.DeadLettered));
    }

    private async Task<int> ExecuteUpdateAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await _db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = _db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                AddParameter(command, name, value);
            }

            return await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
