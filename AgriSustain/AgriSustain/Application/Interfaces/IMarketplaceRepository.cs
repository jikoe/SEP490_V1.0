using AgriSustain.Application.DTOs.Marketplace;

namespace AgriSustain.Application.Interfaces;

public interface IMarketplaceRepository
{
    Task<MarketplacePageResponse> BrowseAsync(
        BrowseMarketplaceRequest request, CancellationToken cancellationToken);
    Task<MarketplaceFiltersResponse> GetFiltersAsync(
        long? categoryId, long? supplierId, CancellationToken cancellationToken);
    Task<ProductDetailResponse?> GetDetailAsync(
        long productId, CancellationToken cancellationToken);
}
