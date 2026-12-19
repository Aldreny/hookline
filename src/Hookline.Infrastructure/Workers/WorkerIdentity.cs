using System.Security.Cryptography;
using Hookline.Application.Abstractions;

namespace Hookline.Infrastructure.Workers;

/// <summary>
/// A short id per process, used as the lease owner on claimed deliveries. It shows up in the
/// attempt log, which makes "which worker sent this" answerable.
/// </summary>
public sealed class WorkerIdentity : IWorkerIdentity
{
    public WorkerIdentity()
    {
        Span<byte> suffix = stackalloc byte[4];
        RandomNumberGenerator.Fill(suffix);
        WorkerId = $"{Environment.MachineName.ToLowerInvariant()}-{Convert.ToHexString(suffix).ToLowerInvariant()}";
    }

    public string WorkerId { get; }
}
