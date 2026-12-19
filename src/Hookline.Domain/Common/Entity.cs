namespace Hookline.Domain.Common;

/// <summary>
/// Identity and audit stamps shared by every persisted entity.
/// </summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    protected void Touch(DateTime now) => UpdatedAt = now;
}
