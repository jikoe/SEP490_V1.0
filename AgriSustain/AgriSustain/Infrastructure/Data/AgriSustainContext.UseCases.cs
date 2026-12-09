using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Data;

public partial class AgriSustainContext
{
    public DbSet<CategorySettings> CategorySettings => Set<CategorySettings>();
    public DbSet<RevokedToken> RevokedTokens => Set<RevokedToken>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<FeeType> FeeTypes => Set<FeeType>();
    public DbSet<FeePolicy> FeePolicies => Set<FeePolicy>();
    public DbSet<FeePolicyCategory> FeePolicyCategories => Set<FeePolicyCategory>();
    public DbSet<OrderItemFee> OrderItemFees => Set<OrderItemFee>();

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        // UC-FAR-05 / UC-RC-09 retail pre-order terms (20261204-retail-preorder.sql).
        modelBuilder.Entity<PreOrderCampaign>(entity =>
        {
            entity.Property(x => x.DeliveryFrom).HasColumnType("date");
            entity.Property(x => x.DeliveryTo).HasColumnType("date");
            entity.Property(x => x.MaxPerCustomer).HasColumnType("decimal(18, 3)");
            entity.Property(x => x.RescheduleReason).HasMaxLength(500);
            entity.Property(x => x.CancelReason).HasMaxLength(500);
        });
        // UC-FAR-05 harvest kept for pre-orders until released (20261206-preorder-stock-hold.sql).
        modelBuilder.Entity<HarvestBatch>().Property(x => x.PreOrderHeldQuantity).HasColumnType("decimal(18, 3)");
        // UC-FAR-05 / UC-RC-09 "deliver later" proposal (20261206-preorder-wait-proposal.sql).
        modelBuilder.Entity<PreOrderReservation>(entity =>
        {
            entity.Property(x => x.ProposedQuantity).HasColumnType("decimal(18, 3)");
            entity.Property(x => x.ProposalNote).HasMaxLength(500);
            entity.Property(x => x.ProposalDecision).HasMaxLength(20);
        });
        // UC-RC-04 retail customer cancellation (20261205-retail-order-cancel.sql).
        modelBuilder.Entity<SellerOrder>(entity =>
        {
            entity.Property(x => x.CancelRequestStatus).HasMaxLength(20);
            entity.Property(x => x.CancelRequestReason).HasMaxLength(500);
        });
        modelBuilder.Entity<B2bcontract>().Property(x => x.Status).IsConcurrencyToken();
        modelBuilder.Entity<B2bcontract>().Property(x => x.CurrentVersionNo).IsConcurrencyToken();
        modelBuilder.Entity<B2bcontract>().Property(x => x.CancellationReason).HasMaxLength(50);
        modelBuilder.Entity<ContractVersion>().Property(x => x.DepositReturnReason)
            .HasMaxLength(500).IsConcurrencyToken();
        modelBuilder.Entity<ContractVersion>().Property(x => x.VersionStatus).IsConcurrencyToken();
        modelBuilder.Entity<ContractVersion>().Property(x => x.FarmerProposedDeposit)
            .HasColumnType("decimal(18, 2)");
        modelBuilder.Entity<ContractTerminationRequest>().Property(x => x.RequestStatus)
            .IsConcurrencyToken();
        modelBuilder.Entity<ContractVersion>().Property(x => x.DepositRevisionReason).HasMaxLength(500);
        modelBuilder.Entity<ContractTerminationRequest>().Property(x => x.RequestKind).HasMaxLength(20);
        modelBuilder.Entity<ContractTerminationRequest>().Property(x => x.SettlementProposal)
            .HasMaxLength(2000);
        modelBuilder.Entity<ContractTerminationRequest>().Property(x => x.DecisionReason)
            .HasMaxLength(500);
        modelBuilder.Entity<OfftakeTerminationEvidence>(entity =>
        {
            entity.ToTable("OfftakeTerminationEvidence");
            entity.HasKey(x => x.OfftakeTerminationEvidenceId);
            entity.HasOne<ContractTerminationRequest>().WithMany()
                .HasForeignKey(x => x.ContractTerminationRequestId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<User>().WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OfftakeTerminationEvidence>().WithMany()
                .HasForeignKey(x => x.ResponseToId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<ContractTerminationReview>(entity =>
        {
            entity.ToTable("ContractTerminationReview");
            entity.HasKey(x => x.ContractTerminationRequestId);
            entity.Property(x => x.ContractTerminationRequestId).ValueGeneratedNever();
            entity.Property(x => x.Amount).HasPrecision(18, 2);
            entity.Property(x => x.AdditionalAmount).HasPrecision(18, 2);
            entity.Property(x => x.SettlementBasis).HasMaxLength(2000);
            entity.HasOne<ContractTerminationRequest>().WithOne()
                .HasForeignKey<ContractTerminationReview>(x => x.ContractTerminationRequestId)
                .OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewerUserId)
                .OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<FarmOrchard>(entity =>
        {
            entity.ToTable("FarmOrchard");
            entity.HasKey(x => x.FarmOrchardId);
            entity.Property(x => x.Name).HasMaxLength(150);
            entity.HasIndex(x => new { x.FarmerProfileId, x.Name }).IsUnique()
                .HasDatabaseName("UX_FarmOrchard_Farm_Name");
            entity.HasOne<FarmerProfile>().WithMany().HasForeignKey(x => x.FarmerProfileId)
                .OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<CropSeason>(entity =>
        {
            entity.Property(x => x.ActualYield).HasColumnType("decimal(24, 9)");
            entity.HasOne(x => x.FarmOrchard).WithMany().HasForeignKey(x => x.FarmOrchardId)
                .OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(x => new { x.FarmOrchardId, x.CycleYear }).IsUnique()
                .HasFilter("[FarmOrchardId] IS NOT NULL")
                .HasDatabaseName("UX_CropSeason_Orchard_Year");
        });
        modelBuilder.Entity<Product>()
            .HasOne(x => x.FarmCertificate).WithMany()
            .HasForeignKey(x => x.FarmCertificateId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_Product_FarmCertificate");
        modelBuilder.Entity<Product>()
            .HasIndex(x => x.FarmCertificateId, "IX_Product_FarmCertificateId");
        modelBuilder.Entity<RevokedToken>(entity =>
        {
            entity.ToTable("RevokedTokens");
            entity.HasKey(x => x.TokenId);
            entity.Property(x => x.TokenId).HasMaxLength(64).IsUnicode(false);
            entity.HasIndex(x => x.ExpiresAt);
        });
        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.ToTable("RefreshToken");
            entity.HasKey(x => x.RefreshTokenId);
            entity.Property(x => x.TokenHash).HasMaxLength(128).IsUnicode(false);
            entity.Property(x => x.ReplacedByHash).HasMaxLength(128).IsUnicode(false);
            entity.HasIndex(x => x.TokenHash, "UQ_RefreshToken_TokenHash").IsUnique();
            entity.HasIndex(x => x.UserId, "IX_RefreshToken_UserId");
            entity.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // The deployed schema links order items to batches through allocations only.
        modelBuilder.Entity<OrderItem>().Ignore(x => x.HarvestBatch);
        modelBuilder.Entity<HarvestBatch>().Ignore(x => x.OrderItems);
        modelBuilder.Entity<OrderItem>().Ignore(x => x.HarvestBatchId);
        // Legacy orders have no checkout request key.
        modelBuilder.Entity<Order>().Property(x => x.CheckoutRequestKey).IsRequired(false);
        modelBuilder.Entity<Order>()
            .HasIndex(x => new { x.BuyerUserId, x.CheckoutRequestKey }, "UQ_Order_CheckoutRequest")
            .IsUnique().HasDatabaseName("UQ_Order_CheckoutRequest")
            .HasFilter("[CheckoutRequestKey] IS NOT NULL");
        modelBuilder.Entity<CategorySettings>(entity =>
        {
            entity.ToTable("CategorySettings");
            entity.HasKey(x => x.CategoryId);
            entity.Property(x => x.CategoryId).ValueGeneratedNever();
            entity.HasOne(x => x.Category).WithOne()
                .HasForeignKey<CategorySettings>(x => x.CategoryId);
        });
        // Categories are flat (ParentCategoryId is always NULL), so this enforces global name uniqueness.
        modelBuilder.Entity<Category>().HasIndex(x => new { x.ParentCategoryId, x.CategoryName })
            .IsUnique().HasDatabaseName("UX_Category_Parent_Name").HasFilter(null);

        // Optimistic concurrency for administration, checkout and commerce writes.
        modelBuilder.Entity<User>().Property(x => x.Status).IsConcurrencyToken();
        modelBuilder.Entity<User>().Property(x => x.LockedUntil).IsConcurrencyToken();
        modelBuilder.Entity<User>().Property(x => x.FailedLoginCount).IsConcurrencyToken();
        modelBuilder.Entity<Category>().Property(x => x.CategoryName).IsConcurrencyToken();
        modelBuilder.Entity<Category>().Property(x => x.IsActive).IsConcurrencyToken();
        modelBuilder.Entity<HarvestBatch>().Property(x => x.AvailableQuantity).IsConcurrencyToken();
        modelBuilder.Entity<HarvestBatch>().Property(x => x.ReservedQuantity).IsConcurrencyToken();
        modelBuilder.Entity<Order>().Property(x => x.OrderStatus).IsConcurrencyToken();
        modelBuilder.Entity<SellerOrder>().Property(x => x.Status).IsConcurrencyToken();
        modelBuilder.Entity<Product>().Property(x => x.ApprovalStatus).IsConcurrencyToken();
        modelBuilder.Entity<Product>().Property(x => x.IsPublished).IsConcurrencyToken();
        modelBuilder.Entity<Cart>().Property(x => x.UpdatedAt).IsConcurrencyToken();
        modelBuilder.Entity<DisputeEvidenceRequest>()
            .Property(x => x.RequestStatus)
            .IsConcurrencyToken();
        modelBuilder.Entity<DisputeTicket>().Property(x => x.TicketStatus).IsConcurrencyToken();
        // UC-WB-07: at most one delivery dispute (DSP) per shipment; see 20261205-offtake-delivery-dispute.sql.
        modelBuilder.Entity<DisputeTicket>()
            .HasIndex(x => x.ShipmentId, "UX_DisputeTicket_DeliveryShipment")
            .IsUnique()
            .HasFilter("[ShipmentId] IS NOT NULL AND [DisputeReason] = N'ContractDeliveryDiscrepancy'");
        modelBuilder.Entity<DisputeEvidenceRequest>().Property(x => x.RequestStatus)
            .IsConcurrencyToken();
        modelBuilder.Entity<RefundTransaction>().Property(x => x.RefundStatus).IsConcurrencyToken();
        modelBuilder.Entity<RefundTransaction>().Property(x => x.RefundMethod)
            .HasMaxLength(50)
            .IsUnicode(false);
        ConfigurePlatformFees(modelBuilder);
        // UC-RC-02 Step 5: Goship pickup address of the farm (Database/20261107_farmer_pickup_address.sql).
        modelBuilder.Entity<FarmerProfile>(entity =>
        {
            entity.Property(x => x.PickupProvinceCode).HasMaxLength(20).IsUnicode(false);
            entity.Property(x => x.PickupDistrictCode).HasMaxLength(20).IsUnicode(false);
            entity.Property(x => x.PickupWardCode).HasMaxLength(20).IsUnicode(false);
            entity.Property(x => x.PickupAddressText).HasMaxLength(300);
            entity.Ignore(x => x.HasPickupAddress);
        });
    }

    // UC-FIN-05 tables (Database/Update_FIN05_PlatformFees.sql).
    private static void ConfigurePlatformFees(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FeeType>(entity =>
        {
            entity.ToTable("FeeType");
            entity.HasKey(x => x.FeeTypeId);
            entity.HasIndex(x => x.FeeCode, "UQ_FeeType_FeeCode").IsUnique();
            entity.Property(x => x.FeeCode).HasMaxLength(30).IsUnicode(false);
            entity.Property(x => x.FeeName).HasMaxLength(100);
            entity.Property(x => x.Description).HasMaxLength(500);
            entity.Property(x => x.FeeGroup).HasMaxLength(30).IsUnicode(false);
            entity.Property(x => x.RefundMode).HasMaxLength(20).IsUnicode(false);
            entity.Property(x => x.Status).HasMaxLength(20).IsUnicode(false);
        });
        modelBuilder.Entity<FeePolicy>(entity =>
        {
            entity.ToTable("FeePolicy");
            entity.HasKey(x => x.FeePolicyId);
            entity.HasIndex(x => x.PolicyCode, "UQ_FeePolicy_PolicyCode").IsUnique();
            entity.HasIndex(x => x.RequestKey, "UQ_FeePolicy_RequestKey").IsUnique();
            entity.HasIndex(x => new { x.FeeTypeId, x.OrderType, x.ApprovalStatus }, "IX_FeePolicy_Lookup");
            entity.Property(x => x.PolicyCode).HasMaxLength(40).IsUnicode(false);
            entity.Property(x => x.Method).HasMaxLength(20).IsUnicode(false);
            entity.Property(x => x.CalculationBase).HasMaxLength(30).IsUnicode(false);
            entity.Property(x => x.Rate).HasColumnType("decimal(7, 4)");
            entity.Property(x => x.FixedAmount).HasColumnType("decimal(18, 2)");
            entity.Property(x => x.MinAmount).HasColumnType("decimal(18, 2)");
            entity.Property(x => x.MaxAmount).HasColumnType("decimal(18, 2)");
            entity.Property(x => x.OrderType).HasMaxLength(20).IsUnicode(false);
            entity.Property(x => x.ApprovalStatus).HasMaxLength(20).IsUnicode(false);
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.ReviewNote).HasMaxLength(500);
            entity.Property(x => x.RequestKey).HasMaxLength(100).IsUnicode(false);
            entity.Property(x => x.RowVersion).IsRowVersion();
            entity.HasOne(x => x.FeeType).WithMany(x => x.Policies).HasForeignKey(x => x.FeeTypeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByUserId)
                .OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.ApprovedByUserId)
                .OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<FeePolicyCategory>(entity =>
        {
            entity.ToTable("FeePolicyCategory");
            entity.HasKey(x => new { x.FeePolicyId, x.CategoryId });
            entity.HasOne(x => x.FeePolicy).WithMany(x => x.Categories).HasForeignKey(x => x.FeePolicyId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId)
                .OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<OrderItemFee>(entity =>
        {
            entity.ToTable("OrderItemFee");
            entity.HasKey(x => x.OrderItemFeeId);
            entity.HasIndex(x => x.OrderItemId, "IX_OrderItemFee_OrderItem");
            entity.Property(x => x.FeeCode).HasMaxLength(30).IsUnicode(false);
            entity.Property(x => x.FeeGroup).HasMaxLength(30).IsUnicode(false);
            entity.Property(x => x.RefundMode).HasMaxLength(20).IsUnicode(false);
            entity.Property(x => x.RateSnapshot).HasColumnType("decimal(7, 4)");
            entity.Property(x => x.BaseAmount).HasColumnType("decimal(18, 2)");
            entity.Property(x => x.Amount).HasColumnType("decimal(18, 2)");
            entity.Property(x => x.ReversedAmount).HasColumnType("decimal(18, 2)");
            entity.Ignore(x => x.NetAmount);
            entity.HasOne(x => x.OrderItem).WithMany(x => x.Fees).HasForeignKey(x => x.OrderItemId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<FeeType>().WithMany().HasForeignKey(x => x.FeeTypeId)
                .OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<FeePolicy>().WithMany().HasForeignKey(x => x.FeePolicyId)
                .OnDelete(DeleteBehavior.NoAction);
        });
    }
}
