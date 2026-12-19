namespace Hookline.Application.Abstractions;

/// <summary>
/// Identifies the process that claimed a delivery, so a lease held by a worker that died can
/// be told apart from one that is still sending.
/// </summary>
public interface IWorkerIdentity
{
    string WorkerId { get; }
}
