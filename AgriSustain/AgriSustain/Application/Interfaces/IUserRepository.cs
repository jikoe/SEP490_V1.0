using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Interfaces;

public interface IUserRepository
{
    Task<User?> FindByUsernameOrEmailAsync(
        string identifier,
        CancellationToken cancellationToken);

    Task<User?> FindByEmailAsync(
        string email,
        CancellationToken cancellationToken);

    void AddAudit(AuditLog audit);

    /// <summary>Queues a notification (for example an account email) to be saved with the next SaveChangesAsync.</summary>
    void AddNotification(Notification notification);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
