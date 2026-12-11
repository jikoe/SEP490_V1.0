using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.DTOs.PreOrders;

namespace AgriSustain.Application.Interfaces;

/// <summary>
/// UC-RC-09 Place and Manage Pre-Order and the product-page pre-order box of UC-MKT-02.
/// </summary>
public interface IRetailPreOrderService
{
    Task<UseCaseResult<PublicPreOrderCampaign?>> ForProductAsync(
        long productId,
        CancellationToken cancellationToken);

    Task<UseCaseResult<PublicPreOrderCampaign>> CampaignAsync(
        long campaignId,
        CancellationToken cancellationToken);

    Task<UseCaseResult<PreOrderQuoteDto>> QuoteAsync(
        PreOrderQuoteRequest request,
        CancellationToken cancellationToken);

    Task<UseCaseResult<OrderDto>> PlaceAsync(
        PlaceOrderRequest request,
        CancellationToken cancellationToken);

    Task<UseCaseResult<IReadOnlyList<MyPreOrderDto>>> MineAsync(
        CancellationToken cancellationToken);

    Task<UseCaseResult<PreOrderCancelResult>> CancelAsync(
        long orderId,
        CancelPreOrderRequest request,
        CancellationToken cancellationToken);

    Task<UseCaseResult<PreOrderCancelResult>> ReplyProposalAsync(
        long orderId,
        PreOrderProposalReplyRequest request,
        CancellationToken cancellationToken);
}
