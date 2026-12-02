using AgriSustain.Domain.Entities;
namespace AgriSustain.Application.Interfaces;

public interface IOfftakeTerminationRepository
{
    Task<B2bcontract?> ForTerminationAsync(long userId, long id, bool farmer, CancellationToken ct);
    Task<IReadOnlyList<long>> OfftakeReviewersAsync(CancellationToken ct);
    void AddNotification(Notification notification);
}
