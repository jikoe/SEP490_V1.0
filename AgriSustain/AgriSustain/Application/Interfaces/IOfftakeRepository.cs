using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Interfaces;

public interface IOfftakeRepository
{
    Task<long?> ApprovedBuyerAsync(long userId, CancellationToken ct);
    Task<IReadOnlyList<OfftakeProduct>> CatalogAsync(string? keyword, int page, CancellationToken ct);
    Task<OfftakeProduct?> FindProductAsync(long farmerId, long productId, CancellationToken ct);
    Task<B2bcontract?> FindSubmissionAsync(long buyerId, string code, CancellationToken ct);
    Task<B2bcontract?> FindManagedAsync(long buyerId, long contractId, CancellationToken ct);
    Task<Shipment?> FindShipmentForInspectionAsync(long buyerId, long contractId, long shipmentId, CancellationToken ct);
    Task<ContractMilestone?> FindMilestoneForSettlementAsync(long buyerId, long contractId, long milestoneId, CancellationToken ct) =>
        Task.FromResult<ContractMilestone?>(null);
    Task<IReadOnlyList<AuditLog>> DeliveryProposalHistoryAsync(long contractId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AuditLog>>([]);
    void AddAudit(AuditLog log) { }
    Task<DisputeEvidence?> FindContractEvidenceAsync(long buyerUserId, long contractId, long evidenceId, CancellationToken ct);
    Task<ContractTerminationRequest?> FindTerminationRequestAsync(long buyerUserId, long contractId, CancellationToken ct) =>
        Task.FromResult<ContractTerminationRequest?>(null);
    Task<IReadOnlyList<OfftakeDiscrepancyReply>> DiscrepancyRepliesAsync(long contractId, long ticketId, CancellationToken ct);
    Task<IReadOnlyList<long>> OfftakeReviewersAsync(CancellationToken ct);
    Task<IReadOnlyList<long>> OfftakeFinanceUsersAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<long>>([]);
    Task<bool> HasCommitmentsAsync(long contractId, CancellationToken ct, bool editingRevision = false);

    /// <summary>UC-WB-07: whether the contract still has an unsettled DSP case (optionally ignoring one ticket).</summary>
    Task<bool> HasOpenDeliveryDisputeAsync(long contractId, long? exceptTicketId, CancellationToken ct) =>
        Task.FromResult(false);
    Task<long> FarmerUserIdAsync(long farmerId, CancellationToken ct);
    void AddNotification(Notification notification);
    void Add(B2bcontract contract);
    Task<OfftakeTrackingPage> TrackAsync(long userId, bool orders, OfftakeTrackingQuery query,
        CancellationToken ct);
    Task<OfftakeTrackingDetail?> DetailAsync(long userId, bool orders, long id,
        CancellationToken ct);
    Task<OfftakeTrackingDetail?> FarmerDetailAsync(long userId, long id, CancellationToken ct);
}
