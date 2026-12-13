using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Interfaces;

/// <summary>
/// Cart data for UC-RC-01. Saving is the service's decision through IUnitOfWork;
/// the repository never commits.
/// </summary>
public interface IRetailCartRepository
{
    Task<Cart?> GetOwnedAsync(long userId, CancellationToken cancellationToken);

    Task<HarvestBatch?> GetOfferAsync(
        long productId,
        long batchId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<HarvestBatch>> GetOffersAsync(
        long productId,
        CancellationToken cancellationToken);

    void Add(Cart cart);

    void Remove(CartItem item);

    /// <summary>UC-RC-01 AF11: true when any of the cart item ids exists in another customer's cart.</summary>
    Task<bool> BelongsToAnotherCustomerAsync(long userId, IReadOnlyCollection<long> itemIds,
        CancellationToken cancellationToken);
}
