using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace AgriSustain.UnitTests.UT3X;

[Trait("UseCase", "UC-FAR-08")]
public sealed class FarmerOfftakeContractTests
{
    [Fact]
    public async Task UT_FAR_08_001_FilterAndAccessAreCheckedBeforeReading()
    {
        var f = new Fixture();
        Assert.Equal("FORBIDDEN", (await f.Service.GetContractsAsync(99, new(), default)).Error?.Code);

        var reversed = new ContractQuery { From = new(2026, 11, 2), To = new(2026, 11, 1) };
        Assert.Equal("MSG111", (await f.Service.GetContractsAsync(7, reversed, default)).Error?.Code);
        Assert.Null(f.ReadFilter);

        Assert.Equal("MSG120", (await f.Service.GetContractsAsync(7, new ContractQuery { Page = 0 }, default)).Error?.Code);
        Assert.Equal("MSG120", (await f.Service.GetContractsAsync(7, new ContractQuery { Page = 100001 }, default)).Error?.Code);
        Assert.Equal("MSG120", (await f.Service.GetContractsAsync(7, new ContractQuery { Keyword = new string('a', 151) }, default)).Error?.Code);
        Assert.Equal("MSG120", (await f.Service.GetContractsAsync(7, new ContractQuery { To = DateOnly.MaxValue }, default)).Error?.Code);
        Assert.Null(f.ReadFilter);

        var equalDates = new ContractQuery { From = new(2026, 11, 2), To = new(2026, 11, 2), Page = 1 };
        Assert.True((await f.Service.GetContractsAsync(7, equalDates, default)).IsSuccess);
        Assert.Same(equalDates, f.ReadFilter);

        Assert.Equal("FORBIDDEN", (await f.Service.GetContextAsync(7, 99, default)).Error?.Code);
        Assert.Equal("FORBIDDEN", (await f.Service.GetContextAsync(99, 10, default)).Error?.Code);
    }

    [Theory]
    [InlineData(10, 100000)]
    [InlineData(30, 300000)]
    [InlineData(80, 800000)]
    public async Task UT_FAR_08_002_ConfirmTermsValidatesDepositRateBoundariesAndSeason(int ratePercent, decimal expectedDeposit)
    {
        var f = Fixture.ForProposal();
        var input = new ContractTermsResponseRequest
        {
            CropSeasonId = 2,
            VersionNo = 1,
            DepositRatePercent = ratePercent,
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var result = await f.Service.ConfirmTermsAsync(7, 10, input, default);
        var replay = await f.Service.ConfirmTermsAsync(7, 10, input, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.True(replay.IsSuccess, replay.Error?.Message);
        Assert.Equal(FarmerBusinessMessages.Text("MSG-OC-08"), result.Value!.Message);
        Assert.Equal("Negotiating", f.Context.Contract.Status);
        Assert.Equal(2, f.Context.Contract.CurrentVersionNo);
        Assert.Equal(expectedDeposit, f.Context.Contract.DepositAmount);
        Assert.Equal("PartiallySigned", f.Context.Contract.DigitalSignatureStatus);

        var current = OfftakeContractRules.Current(f.Context);
        Assert.Equal(ratePercent, current.DepositRatePercent);
        Assert.Equal(expectedDeposit, current.FarmerProposedDeposit);
        Assert.Equal("Withdrawn", f.Context.Contract.ContractVersions.Single(v => v.VersionNo == 1).VersionStatus);
        Assert.Single(current.ContractSignatures, s => s.PartyRole == "Farmer" && OfftakeContractRules.Confirmed(s));
        Assert.Single(f.Context.History);
        Assert.Equal(new[] { "Email", "InApp" }, f.Notifications.Select(n => n.DeliveryChannel).Order());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(9.0)]
    [InlineData(81.0)]
    [InlineData(25.5)]
    public async Task UT_FAR_08_003_ConfirmTermsRejectsOutOfRangeOrFractionalDepositRate(double? rawRate)
    {
        var f = Fixture.ForProposal();
        var input = new ContractTermsResponseRequest
        {
            CropSeasonId = 2,
            VersionNo = 1,
            DepositRatePercent = rawRate.HasValue ? (decimal)rawRate.Value : null,
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var result = await f.Service.ConfirmTermsAsync(7, 10, input, default);

        Assert.Equal("MSG-OC-26", result.Error?.Code);
        Assert.Equal("PendingApproval", f.Context.Contract.Status);
        Assert.Single(f.Context.Contract.ContractVersions);
        Assert.Empty(f.Context.History);
        Assert.Empty(f.Notifications);
    }

    [Theory]
    [InlineData("expired-due", "MSG-OC-09")]
    [InlineData("expired-status", "MSG-OC-09")]
    [InlineData("stale-version-no", "CONFLICT")]
    [InlineData("missing-season", "MSG02")]
    [InlineData("active-status", "MSG131")]
    public async Task UT_FAR_08_004_ConfirmTermsRejectsExpiredProposalAndStaleVersion(string scenario, string expectedCode)
    {
        var f = Fixture.ForProposal();
        var version = OfftakeContractRules.Current(f.Context);
        long? seasonId = 2;
        int versionNo = 1;
        switch (scenario)
        {
            case "expired-due": version.ResponseDueAtUtc = DateTime.UtcNow.AddMinutes(-1); break;
            case "expired-status": version.VersionStatus = "Expired"; break;
            case "stale-version-no": versionNo = 99; break;
            case "missing-season": seasonId = null; break;
            case "active-status": f.Context.Contract.Status = "Active"; break;
        }

        var input = new ContractTermsResponseRequest
        {
            CropSeasonId = seasonId,
            VersionNo = versionNo,
            DepositRatePercent = 20,
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var result = await f.Service.ConfirmTermsAsync(7, 10, input, default);

        Assert.Equal(expectedCode, result.Error?.Code);
        Assert.Single(f.Context.Contract.ContractVersions);
        Assert.Empty(f.Notifications);
    }

    [Theory]
    [InlineData("insufficient-capacity", "MSG-OC-11")]
    [InlineData("below-wholesale-min", "MSG-OC-11")]
    [InlineData("over-60-days-post-harvest", "MSG-OC-13")]
    [InlineData("over-12-months", "MSG-OC-13")]
    [InlineData("delivery-before-harvest", "MSG-OC-13")]
    [InlineData("deposit-window-overlap", "OfftakeDepositWindow")]
    [InlineData("closed-season", "MSG120")]
    public async Task UT_FAR_08_005_ConfirmTermsValidatesSeasonEligibilityAndDepositWindow(string scenario, string expectedCode)
    {
        var f = Fixture.ForProposal();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var season = f.Context.Seasons.Single();
        var line = OfftakeContractRules.Lines(f.Context).Single();

        switch (scenario)
        {
            case "insufficient-capacity": season.EstimatedYield = 9; break;
            case "below-wholesale-min": line.Product.WholesaleMinQuantity = 20; break;
            case "over-60-days-post-harvest": f.Context.Contract.ValidUntil = season.EstimatedHarvestDate.AddDays(61); break;
            case "over-12-months":
                season.EstimatedHarvestDate = today.AddMonths(11);
                f.Milestone.DueDate = season.EstimatedHarvestDate.AddDays(5);
                f.Context.Contract.ValidFrom = today;
                f.Context.Contract.ValidUntil = today.AddMonths(12).AddDays(1);
                break;
            case "delivery-before-harvest": f.Milestone.DueDate = season.EstimatedHarvestDate.AddDays(-1); break;
            case "deposit-window-overlap":
                season.EstimatedHarvestDate = today;
                f.Milestone.DueDate = today.AddDays(1);
                break;
            case "closed-season": season.Status = "PostHarvestCare"; break;
        }

        var input = new ContractTermsResponseRequest
        {
            CropSeasonId = 2,
            VersionNo = 1,
            DepositRatePercent = 25,
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var result = await f.Service.ConfirmTermsAsync(7, 10, input, default);

        Assert.Equal(expectedCode, result.Error?.Code);
        Assert.Single(f.Context.Contract.ContractVersions);
    }

    [Theory]
    [InlineData("   ", "OfftakeDepositRevision")]
    [InlineData("501", "OfftakeDepositRevision")]
    [InlineData("1", null)]
    [InlineData("500", null)]
    public async Task UT_FAR_08_006_ConfirmReturnedDepositRequiresSeparateRevisionReason(string reasonToken, string? expectedError)
    {
        var f = Fixture.ForProposal();
        var v1 = OfftakeContractRules.Current(f.Context);
        v1.ProposedByUserId = 7;
        v1.FarmerProposedDeposit = 300000;
        v1.DepositRatePercent = 30;
        v1.DepositReturnReason = "Doanh nghiệp đề nghị giảm tỷ lệ cọc xuống 20%.";
        f.Context.Contract.Status = "Negotiating";

        string reason = reasonToken switch
        {
            "1" => " A ",
            "500" => new string('r', 500),
            "501" => new string('r', 501),
            _ => reasonToken
        };

        var input = new ContractTermsResponseRequest
        {
            CropSeasonId = 2,
            VersionNo = 1,
            DepositRatePercent = 20,
            Reason = reason,
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var result = await f.Service.ConfirmTermsAsync(7, 10, input, default);

        if (expectedError is not null)
        {
            Assert.Equal(expectedError, result.Error?.Code);
            Assert.Single(f.Context.Contract.ContractVersions);
        }
        else
        {
            Assert.True(result.IsSuccess, result.Error?.Message);
            var current = OfftakeContractRules.Current(f.Context);
            Assert.Equal(2, current.VersionNo);
            Assert.Equal(reason.Trim(), current.DepositRevisionReason);
            Assert.Equal("Rejected", v1.VersionStatus);
            Assert.Equal(200000, current.FarmerProposedDeposit);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public async Task UT_FAR_08_007_RejectProposalValidatesTrimmedReasonBoundaries(int trimmedLength, bool shouldSucceed)
    {
        var f = Fixture.ForProposal();
        string reason = "  " + new string('x', trimmedLength) + "  ";
        var input = new ContractActionRequest
        {
            RequestKey = Guid.NewGuid().ToString(),
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            Reason = reason
        };

        var result = await f.Service.RejectProposalAsync(7, 10, input, default);

        if (!shouldSucceed)
        {
            Assert.Equal("MSG109", result.Error?.Code);
            Assert.Equal("PendingApproval", f.Context.Contract.Status);
            Assert.Empty(f.Context.History);
            Assert.Empty(f.Notifications);
        }
        else
        {
            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.True((await f.Service.RejectProposalAsync(7, 10, input, default)).IsSuccess);
            Assert.Equal("Rejected", f.Context.Contract.Status);
            Assert.Equal("Reject", Assert.Single(f.Context.History).Action);
            Assert.Equal(new[] { "Email", "InApp" }, f.Notifications.Select(x => x.DeliveryChannel).Order());
        }
    }

    [Theory]
    [InlineData("active", "MSG131")]
    [InlineData("farmer-own-proposal", "MSG131")]
    [InlineData("expired", "MSG-OC-09")]
    public async Task UT_FAR_08_008_RejectProposalBlockedWhenExpiredOrActive(string scenario, string expectedCode)
    {
        var f = Fixture.ForProposal();
        var version = OfftakeContractRules.Current(f.Context);
        switch (scenario)
        {
            case "active": f.Context.Contract.Status = "Active"; break;
            case "farmer-own-proposal": version.ProposedByUserId = 7; break;
            case "expired": version.ResponseDueAtUtc = DateTime.UtcNow.AddSeconds(-5); break;
        }

        var input = new ContractActionRequest
        {
            RequestKey = Guid.NewGuid().ToString(),
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            Reason = "Không thể đáp ứng thời gian giao hàng."
        };

        var result = await f.Service.RejectProposalAsync(7, 10, input, default);

        Assert.Equal(expectedCode, result.Error?.Code);
        Assert.Empty(f.Context.History);
        Assert.Empty(f.Notifications);
    }

    [Theory]
    [InlineData("blank-reason", "MSG109")]
    [InlineData("overlong-reason", "MSG109")]
    [InlineData("blank-changes", "MSG02")]
    [InlineData("overlong-changes", "MSG02")]
    [InlineData("awaiting-deposit", "MSG131")]
    [InlineData("expired", "MSG-OC-09")]
    [InlineData("protected-commitments", "MSG130")]
    public async Task UT_FAR_08_009_RequestAmendmentValidatesReasonChangesAndState(string scenario, string expectedCode)
    {
        var f = Fixture.ForProposal();
        switch (scenario)
        {
            case "awaiting-deposit": f.Context.Contract.Status = "AwaitingDeposit"; break;
            case "expired": OfftakeContractRules.Current(f.Context).ResponseDueAtUtc = DateTime.UtcNow.AddMinutes(-1); break;
            case "protected-commitments":
                f.Context.Contract.PaymentTransactions.Add(new PaymentTransaction { PaymentStatus = "Success", Amount = 100000 });
                break;
        }

        var input = new AmendContractRequest
        {
            RequestKey = Guid.NewGuid().ToString(),
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            Reason = scenario == "blank-reason" ? "   " : scenario == "overlong-reason" ? new string('r', 501) : "Đề nghị điều chỉnh điều khoản giao hàng",
            ProposedChanges = scenario == "blank-changes" ? " " : scenario == "overlong-changes" ? new string('c', 10001) : "Giao hàng tại kho nông trại"
        };

        var result = await f.Service.RequestAmendmentAsync(7, 10, input, default);

        Assert.Equal(expectedCode, result.Error?.Code);
        Assert.Single(f.Context.Contract.ContractVersions);
        Assert.Empty(f.Context.History);
        Assert.Empty(f.Notifications);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(500)]
    public async Task UT_FAR_08_010_RequestAmendmentAcceptsBoundariesAndPreservesTerms(int reasonLength)
    {
        var f = Fixture.ForProposal();
        var input = new AmendContractRequest
        {
            RequestKey = Guid.NewGuid().ToString(),
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            Reason = "  " + new string('r', reasonLength) + "  ",
            ProposedChanges = "Điều chỉnh quy cách đóng gói thùng 10kg."
        };

        var result = await f.Service.RequestAmendmentAsync(7, 10, input, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(FarmerBusinessMessages.Text("MSG154"), result.Value!.Message);
        Assert.Equal("Negotiating", f.Context.Contract.Status);
        Assert.Equal("Pending", f.Context.Contract.DigitalSignatureStatus);
        Assert.Equal(2, f.Context.Contract.ContractVersions.Count);
        Assert.Equal("Withdrawn", f.Context.Contract.ContractVersions.Single(v => v.VersionNo == 1).VersionStatus);
        var v2 = OfftakeContractRules.Current(f.Context);
        Assert.Equal(new string('r', reasonLength), v2.FeedbackReason);
        Assert.Contains("Điều chỉnh quy cách đóng gói thùng 10kg.", v2.TermsAndConditions);
        Assert.Equal(new[] { "Email", "InApp" }, f.Notifications.Select(x => x.DeliveryChannel).Order());
    }

    [Fact]
    public async Task UT_FAR_08_011_DispatchDeliveryRecordsShipmentDeductsStockAndIsIdempotent()
    {
        var f = Fixture.ForActiveDispatch();
        var input = new DispatchContractDeliveryRequest
        {
            MilestoneId = 31,
            BatchQuantities = [new(3, 4)],
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var first = await f.Service.DispatchDeliveryAsync(7, 10, input, default);
        var replay = await f.Service.DispatchDeliveryAsync(7, 10, input, default);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.True(replay.IsSuccess, replay.Error?.Message);
        Assert.Equal(FarmerBusinessMessages.Text("MSG155"), first.Value!.Message);
        Assert.Equal(4, f.Milestone.DeliveredQuantity);
        Assert.Equal("PartiallyShipped", f.Milestone.FulfillmentStatus);
        var batch = f.Context.Batches.Single();
        Assert.Equal(6, batch.AvailableQuantity);
        Assert.Equal(-4, Assert.Single(batch.InventoryMovements).QuantityChange);
        var sellerOrder = Assert.Single(f.Context.Contract.SellerOrders);
        Assert.Equal("InTransit", Assert.Single(sellerOrder.Shipments).ShipmentStatus);
        Assert.Equal(new[] { "Email", "InApp" }, f.Notifications.Select(n => n.DeliveryChannel).Order());
    }

    [Theory]
    [InlineData("expired", "MSG139")]
    [InlineData("blocked", "MSG139")]
    [InlineData("recalled", "MSG139")]
    [InlineData("missing-qr", "MSG139")]
    [InlineData("no-harvest", "MSG139")]
    [InlineData("excess-stock", "MSG139")]
    [InlineData("unpaid-deposit", "MSG152")]
    [InlineData("non-active", "MSG131")]
    public void UT_FAR_08_012_DispatchEligibilityBlocksInvalidBatchesAndDeposit(string condition, string expectedCode)
    {
        var f = Fixture.ForActiveDispatch();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var batch = f.Context.Batches.Single();
        var request = new DispatchContractDeliveryRequest { MilestoneId = 31, BatchQuantities = [new(3, 5)] };
        var rules = new OfftakeContractRules();

        Assert.Null(rules.ValidateDispatch(f.Context, request));
        switch (condition)
        {
            case "expired": batch.ExpirationDate = today; break;
            case "blocked": batch.Status = "Blocked"; break;
            case "recalled": batch.Status = "Recalled"; break;
            case "missing-qr": batch.TraceabilityQrcode = null; break;
            case "no-harvest": batch.ActualHarvestDate = null; break;
            case "excess-stock": batch.AvailableQuantity = 4; break;
            case "unpaid-deposit": f.Context.Contract.DepositAmount = 200000; break;
            case "non-active": f.Context.Contract.Status = "AwaitingDeposit"; break;
        }

        Assert.Equal(expectedCode, rules.ValidateDispatch(f.Context, request));
        Assert.Empty(f.Context.Contract.SellerOrders);
    }

    [Theory]
    [InlineData("excess-commitment", "MSG120")]
    [InlineData("early", null)]
    [InlineData("not-effective", "MSG120")]
    [InlineData("past-valid-until", "MSG120")]
    [InlineData("resolved-shortage", null)]
    [InlineData("unresolved-shortage", "MSG120")]
    [InlineData("replacement-in-transit", "MSG120")]
    [InlineData("no-shortage", "MSG120")]
    public void UT_FAR_08_013_DispatchEligibilityValidatesValidityWindowAndShortageReplacement(string condition, string? expected)
    {
        var f = Fixture.ForActiveDispatch();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var request = new DispatchContractDeliveryRequest { MilestoneId = 31, BatchQuantities = [new(3, 5)] };
        var rules = new OfftakeContractRules();

        switch (condition)
        {
            case "excess-commitment": request.BatchQuantities = [new(3, 11)]; break;
            case "early": f.Milestone.DueDate = today.AddDays(5); break;
            case "not-effective": f.Context.Contract.ValidFrom = today.AddDays(1); break;
            case "past-valid-until": f.Context.Contract.ValidUntil = today.AddDays(-1); break;
            case "resolved-shortage":
            case "unresolved-shortage":
            case "replacement-in-transit":
            case "no-shortage":
                f.Milestone.DeliveredQuantity = condition == "replacement-in-transit" ? 12 : 10;
                f.Milestone.AcceptedQuantity = condition == "no-shortage" ? 10 : 8;
                var shipment = new Shipment { SellerOrderId = 22 };
                shipment.ShipmentItems.Add(new ShipmentItem
                {
                    ShippedQuantity = 10,
                    ReceivedQuantity = 10,
                    AcceptedQuantity = f.Milestone.AcceptedQuantity,
                    ReconciliationStatus = "Resolved"
                });
                f.Milestone.Shipments.Add(shipment);
                if (condition == "unresolved-shortage")
                    f.Context.Disputes.Add(new DisputeTicket { SellerOrderId = 22, TicketStatus = "UnderReview" });
                request.BatchQuantities = [new(3, 2)];
                break;
        }

        Assert.Equal(expected, rules.ValidateDispatch(f.Context, request));
    }

    [Fact]
    public async Task UT_FAR_08_014_RescheduleDelayRequiresWholeRemainderAndValidDate()
    {
        var f = new Fixture();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        f.Context.Contract.ValidFrom = today;
        f.Context.Contract.ValidUntil = today.AddDays(30);
        f.Milestone.DueDate = today.AddDays(10);

        // Partial remainder rejected
        var partial = new ContractDelayRequest
        {
            Kind = "Reschedule",
            MilestoneId = 31,
            Quantity = 3,
            Reason = "Mưa lớn kéo dài",
            ProposedDate = today.AddDays(12),
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("OfftakeWholeRemainder", (await f.Service.ReportDelayAsync(7, 10, partial, default)).Error?.Code);

        // Date past ValidUntil rejected
        var lateDate = new ContractDelayRequest
        {
            Kind = "Reschedule",
            MilestoneId = 31,
            Quantity = 10,
            Reason = "Mưa lớn kéo dài",
            ProposedDate = today.AddDays(31),
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("OfftakeRescheduleDate", (await f.Service.ReportDelayAsync(7, 10, lateDate, default)).Error?.Code);

        // Whole remainder + valid date succeeds and is idempotent
        var valid = new ContractDelayRequest
        {
            Kind = "Reschedule",
            MilestoneId = 31,
            Quantity = 10,
            Reason = "Mưa lớn kéo dài",
            ProposedDate = today.AddDays(15),
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        var dueBefore = f.Milestone.DueDate;
        var ok = await f.Service.ReportDelayAsync(7, 10, valid, default);
        Assert.True(ok.IsSuccess, ok.Error?.Message);
        Assert.True((await f.Service.ReportDelayAsync(7, 10, valid, default)).IsSuccess);
        Assert.Equal(dueBefore, f.Milestone.DueDate);
        Assert.Equal("Delay", Assert.Single(f.Context.History).Action);
        Assert.Equal(2, f.Notifications.Count);

        // Altered payload with same RequestKey conflicts
        valid.ProposedDate = today.AddDays(16);
        Assert.Equal("CONFLICT", (await f.Service.ReportDelayAsync(7, 10, valid, default)).Error?.Code);

        // Second pending schedule request for same milestone blocked
        var second = new ContractDelayRequest
        {
            Kind = "Reschedule",
            MilestoneId = 31,
            Quantity = 10,
            Reason = "Đổi lịch lần 2",
            ProposedDate = today.AddDays(18),
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("OfftakeRequestPending", (await f.Service.ReportDelayAsync(7, 10, second, default)).Error?.Code);
    }

    [Theory]
    [InlineData(0, "OfftakeShortageQuantity")]
    [InlineData(10, "OfftakeShortageQuantity")]
    [InlineData(3.5, "OfftakeShortageQuantity")]
    [InlineData(6.1234, "OfftakeShortageQuantity")]
    [InlineData(4, null)]
    [InlineData(9.999, null)]
    public async Task UT_FAR_08_015_ShortageProposalValidatesQuantityBoundariesAndState(double qty, string? expectedError)
    {
        var f = new Fixture();
        f.Milestone.AcceptedQuantity = 4;
        var input = new ContractDelayRequest
        {
            Kind = "Shortage",
            MilestoneId = 31,
            Quantity = (decimal)qty,
            Reason = "Thiên tai làm giảm sản lượng thu hoạch.",
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var result = await f.Service.ReportDelayAsync(7, 10, input, default);

        if (expectedError is not null)
        {
            Assert.Equal(expectedError, result.Error?.Code);
            Assert.Empty(f.Context.History);
        }
        else
        {
            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.Equal(FarmerBusinessMessages.Text("MSG-OC-32"), result.Value!.Message);
            Assert.Equal(2, f.Notifications.Count);
        }
    }

    [Fact]
    public async Task UT_FAR_08_016_OpenDeliveryDisputeAndReplyPreserveAcceptedQuantity()
    {
        var f = Fixture.ForActiveDispatch();
        var version = OfftakeContractRules.Current(f.Context);
        var seller = new SellerOrder { SellerOrderId = 22, Order = new Order() };
        var shipment = new Shipment
        {
            ShipmentId = 71,
            SellerOrderId = 22,
            SellerOrder = seller,
            ContractMilestone = f.Milestone,
            ShippedAt = DateTime.UtcNow.AddHours(-2)
        };
        f.Milestone.ContractVersion = version;
        var item = new ShipmentItem
        {
            ShipmentItemId = 44,
            Shipment = shipment,
            ShippedQuantity = 10,
            ReceivedQuantity = 9,
            AcceptedQuantity = 8,
            ReconciliationStatus = "Disputed"
        };
        shipment.ShipmentItems.Add(item);
        seller.Shipments.Add(shipment);
        f.Context.Contract.SellerOrders.Add(seller);

        // Open delivery dispute rejects foreign evidence
        var badOpen = new OpenDeliveryDisputeRequest
        {
            ShipmentId = 71,
            Reason = "Đối chiếu lại biên bản giao nhận",
            Evidence = ["/other/proof.jpg"],
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("MSG120", (await f.Service.OpenDeliveryDisputeAsync(7, 10, badOpen, default)).Error?.Code);

        // Open delivery dispute succeeds with owned file
        var goodOpen = new OpenDeliveryDisputeRequest
        {
            ShipmentId = 71,
            Reason = "Đối chiếu lại biên bản giao nhận",
            Evidence = ["/test/proof.jpg"],
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.True((await f.Service.OpenDeliveryDisputeAsync(7, 10, goodOpen, default)).IsSuccess);
        var ticket = Assert.Single(seller.DisputeTickets);
        ticket.DisputeTicketId = 51;
        f.Context.Disputes.Add(ticket);
        ticket.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest
        {
            EvidenceRequestId = 1,
            RequestedPartyUserId = 7,
            RequestStatus = DisputeTicket.EvidenceRequestPending,
            RequestedAt = DateTime.UtcNow.AddHours(-1),
            DueAt = DateTime.UtcNow.AddHours(47)
        });

        // Proposal above shipped quantity fails with MSG120
        var overShipped = new ContractDiscrepancyResponseRequest
        {
            TicketId = 51,
            ShipmentItemId = 44,
            ProposedQuantity = 10.5m,
            Reason = "Đề nghị kiểm đếm lại",
            Evidence = ["/test/proof.jpg"],
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("MSG120", (await f.Service.SubmitDiscrepancyResponseAsync(7, 10, overShipped, default)).Error?.Code);

        // Open evidence request requires file attachment (MSG-OC-29)
        var noFile = new ContractDiscrepancyResponseRequest
        {
            TicketId = 51,
            ShipmentItemId = 44,
            ProposedQuantity = 9,
            Reason = "Đã kiểm đếm lại",
            Evidence = [],
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("MSG-OC-29", (await f.Service.SubmitDiscrepancyResponseAsync(7, 10, noFile, default)).Error?.Code);

        // Valid discrepancy reply answers open request without mutating AcceptedQuantity
        noFile.Evidence = ["/test/proof.jpg"];
        noFile.RequestKey = Guid.NewGuid().ToString();
        var replied = await f.Service.SubmitDiscrepancyResponseAsync(7, 10, noFile, default);
        Assert.True(replied.IsSuccess, replied.Error?.Message);
        Assert.Equal(8, item.AcceptedQuantity);
        Assert.NotNull(ticket.DisputeEvidenceRequests.Single().RespondedAt);

        // Legacy direct review escalation returns CONFLICT (must use shared delivery dispute referral)
        var legacyReview = await f.Service.RequestReviewAsync(7, 10, noFile, default);
        Assert.Equal("CONFLICT", legacyReview.Error?.Code);
    }

    [Fact]
    public async Task UT_FAR_08_017_AcceptInspectionBeforeReferralSettlesDisputeAndAllowsTolerance()
    {
        var f = Fixture.ForActiveDispatch();
        var version = OfftakeContractRules.Current(f.Context);
        version.B2bcontract = f.Context.Contract;
        f.Milestone.ContractVersion = version;
        f.Milestone.MilestoneType = "DeliveryAndPayment";
        var line = version.ContractLines.Single();
        line.PriceType = "Fixed";
        line.AgreedPrice = 100000;

        var seller = new SellerOrder { SellerOrderId = 22, Order = new Order() };
        var shipment = new Shipment
        {
            ShipmentId = 71,
            SellerOrderId = 22,
            SellerOrder = seller,
            ContractMilestone = f.Milestone,
            ShippedAt = DateTime.UtcNow.AddHours(-3)
        };
        var item = new ShipmentItem
        {
            ShipmentItemId = 44,
            Shipment = shipment,
            ShippedQuantity = 10,
            ReceivedQuantity = 9.5m,
            AcceptedQuantity = 9.5m,
            ReconciliationStatus = "Disputed",
            OrderItemBatchAllocation = new OrderItemBatchAllocation
            {
                OrderItem = new OrderItem { ContractLineId = line.ContractLineId, UnitPriceSnapshot = 100000 }
            }
        };
        shipment.ShipmentItems.Add(item);
        seller.Shipments.Add(shipment);
        f.Milestone.Shipments.Add(shipment);
        f.Context.Contract.SellerOrders.Add(seller);

        var ticket = new DisputeTicket
        {
            DisputeTicketId = 51,
            SellerOrderId = 22,
            ShipmentId = 71,
            TicketStatus = "Open",
            DisputeReason = "ContractDeliveryDiscrepancy"
        };
        f.Context.Disputes.Add(ticket);

        var accept = new ContractDiscrepancyResponseRequest
        {
            TicketId = 51,
            SettleWithinTolerance = true,
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        var result = await f.Service.AcceptInspectionAsync(7, 10, accept, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("Resolved", item.ReconciliationStatus);
        Assert.Equal("Resolved", ticket.TicketStatus);
        Assert.Equal(9.5m, f.Milestone.AcceptedQuantity);
        Assert.Equal("Delivered", f.Milestone.FulfillmentStatus);
        Assert.Single(f.Milestone.Invoices);
        Assert.Equal(4, f.Notifications.Count); // Both buyer & farmer (Email + InApp)

        // Referred dispute cannot be bilaterally accepted
        ticket.TicketStatus = "Open";
        ticket.SupportReferredAt = DateTime.UtcNow;
        item.ReconciliationStatus = "Disputed";
        accept.ExpectedVersion = OfftakeContractRules.Version(f.Context);
        accept.RequestKey = Guid.NewGuid().ToString();
        Assert.Equal("MSG131", (await f.Service.AcceptInspectionAsync(7, 10, accept, default)).Error?.Code);
    }

    [Fact]
    public async Task UT_FAR_08_018_UnilateralTerminationEndsActiveContractAndQueuesDepositRefund()
    {
        var f = new Fixture();
        f.Context.FinanceUsers.Add(11);
        f.Context.Contract.PaymentTransactions.Add(new PaymentTransaction
        {
            PaymentTransactionId = 501,
            PaymentPurpose = "ContractDeposit",
            PaymentStatus = "Success",
            Amount = 300000,
            PaidAt = DateTime.UtcNow.AddDays(-2)
        });

        var input = new TerminateContractRequest
        {
            Reason = "Bão lớn làm mất trắng toàn bộ diện tích canh tác.",
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var result = await f.Service.RequestTerminationAsync(7, 10, input, default);
        var replay = await f.Service.RequestTerminationAsync(7, 10, input, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.True(replay.IsSuccess, replay.Error?.Message);
        Assert.Equal("Terminated", f.Context.Contract.Status);
        var req = f.Context.Contract.ContractTerminationRequest;
        Assert.NotNull(req);
        Assert.Equal("Unilateral", req!.RequestKind);
        Assert.Equal("Approved", req.RequestStatus);
        var refund = Assert.Single(req.RefundTransactions);
        Assert.StartsWith("OFR-", refund.RefundCode);
        Assert.Equal(300000, refund.Amount);
        Assert.Contains(f.Notifications, n => n.UserId == 11); // Finance MSG-OC-14
        Assert.Contains(f.Notifications, n => n.UserId == 8);  // Buyer MSG-OC-19 & MSG-OC-28
        Assert.Contains(f.Notifications, n => n.UserId == 7);  // Farmer MSG-OC-28

        // When open delivery dispute exists, unilateral termination holds refund queueing
        var fWithDispute = new Fixture();
        fWithDispute.Context.FinanceUsers.Add(11);
        fWithDispute.Context.Contract.PaymentTransactions.Add(new PaymentTransaction
        {
            PaymentTransactionId = 502,
            PaymentPurpose = "ContractDeposit",
            PaymentStatus = "Success",
            Amount = 300000,
            PaidAt = DateTime.UtcNow.AddDays(-2)
        });
        fWithDispute.Context.Contract.DisputeTickets.Add(new DisputeTicket
        {
            DisputeReason = "ContractDeliveryDiscrepancy",
            TicketStatus = "Open"
        });
        var held = await fWithDispute.Service.RequestTerminationAsync(7, 10, new TerminateContractRequest
        {
            Reason = "Chấm dứt hợp đồng trong lúc còn tranh chấp.",
            ExpectedVersion = OfftakeContractRules.Version(fWithDispute.Context),
            RequestKey = Guid.NewGuid().ToString()
        }, default);
        Assert.True(held.IsSuccess, held.Error?.Message);
        Assert.Equal("Terminated", fWithDispute.Context.Contract.Status);
        Assert.Empty(fWithDispute.Context.Contract.ContractTerminationRequest!.RefundTransactions);
    }

    [Theory]
    [InlineData("blank", "OfftakeTerminationReason")]
    [InlineData("overlong", "OfftakeTerminationReason")]
    [InlineData("not-active", "OfftakeTerminationActiveOnly")]
    [InlineData("open-legacy", "MSG131")]
    [InlineData("min-1", null)]
    [InlineData("max-500", null)]
    public async Task UT_FAR_08_019_UnilateralTerminationRejectsInvalidReasonAndNonActiveState(string scenario, string? expectedError)
    {
        var f = new Fixture();
        if (scenario == "not-active") f.Context.Contract.Status = "AwaitingDeposit";
        if (scenario == "open-legacy")
            f.Context.Contract.ContractTerminationRequest = new ContractTerminationRequest { RequestStatus = "PendingReview" };

        string reason = scenario switch
        {
            "blank" => "   ",
            "overlong" => new string('t', 501),
            "min-1" => " A ",
            "max-500" => new string('t', 500),
            _ => "Lý do chấm dứt hợp lệ"
        };

        var input = new TerminateContractRequest
        {
            Reason = reason,
            ExpectedVersion = OfftakeContractRules.Version(f.Context),
            RequestKey = Guid.NewGuid().ToString()
        };

        var result = await f.Service.RequestTerminationAsync(7, 10, input, default);

        if (expectedError is not null)
        {
            Assert.Equal(expectedError, result.Error?.Code);
            Assert.NotEqual("Terminated", f.Context.Contract.Status);
            Assert.Empty(f.Context.History);
        }
        else
        {
            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.Equal("Terminated", f.Context.Contract.Status);
            Assert.Equal(reason.Trim(), f.Context.Contract.ContractTerminationRequest?.Reason);
        }
    }

    [Fact]
    public async Task UT_FAR_08_020_LegacyTerminationResponseAcceptOrReject()
    {
        // Reject path requires 1..500 char reason
        var fReject = new Fixture();
        fReject.Context.Contract.ContractTerminationRequest = new ContractTerminationRequest
        {
            ContractTerminationRequestId = 77,
            RequestKind = "Agreement",
            RequestStatus = "Pending",
            RequestedByUserId = 8,
            Reason = "Buyer wants to end"
        };
        var blankReject = new RespondToTerminationRequest
        {
            TerminationRequestId = 77,
            Accept = false,
            Reason = "   ",
            ExpectedVersion = OfftakeContractRules.Version(fReject.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("MSG02", (await fReject.Service.RespondToTerminationAsync(7, 10, blankReject, default)).Error?.Code);

        blankReject.Reason = "Nông trại đã chuẩn bị đủ hàng để giao.";
        blankReject.RequestKey = Guid.NewGuid().ToString();
        var rejected = await fReject.Service.RespondToTerminationAsync(7, 10, blankReject, default);
        Assert.True(rejected.IsSuccess, rejected.Error?.Message);
        Assert.Equal("Active", fReject.Context.Contract.Status);
        Assert.Equal("Rejected", fReject.Context.Contract.ContractTerminationRequest!.RequestStatus);

        // Accept path with settlement queues Finance & Buyer notices
        var fAccept = new Fixture();
        fAccept.Context.FinanceUsers.Add(11);
        fAccept.Context.Contract.PaymentTransactions.Add(new PaymentTransaction
        {
            PaymentTransactionId = 601,
            PaymentPurpose = "ContractDeposit",
            PaymentStatus = "Success",
            Amount = 200000,
            PaidAt = DateTime.UtcNow.AddDays(-1)
        });
        fAccept.Context.Contract.ContractTerminationRequest = new ContractTerminationRequest
        {
            ContractTerminationRequestId = 78,
            RequestKind = "Mutual",
            RequestStatus = "Pending",
            RequestedByUserId = 8,
            Reason = "Mutual agreement",
            SettlementAmount = 150000
        };
        var acceptReq = new RespondToTerminationRequest
        {
            TerminationRequestId = 78,
            Accept = true,
            ExpectedVersion = OfftakeContractRules.Version(fAccept.Context),
            RequestKey = Guid.NewGuid().ToString()
        };
        var accepted = await fAccept.Service.RespondToTerminationAsync(7, 10, acceptReq, default);
        Assert.True(accepted.IsSuccess, accepted.Error?.Message);
        Assert.Equal("Terminated", fAccept.Context.Contract.Status);
        Assert.Equal("Approved", fAccept.Context.Contract.ContractTerminationRequest!.RequestStatus);
        Assert.Contains(fAccept.Notifications, n => n.UserId == 11);
    }

    [Theory]
    [InlineData("undelivered", "MSG-OC-02")]
    [InlineData("unpaid", "MSG-OC-03")]
    [InlineData("inspection-pending", "MSG-OC-02")]
    [InlineData("refund-pending", "MSG-OC-05")]
    [InlineData("termination-pending", "MSG-OC-06")]
    [InlineData("missing-invoice", "MSG-OC-03")]
    [InlineData("insufficient-receipts", "MSG-OC-03")]
    [InlineData("deposit-unapplied", "MSG-OC-04")]
    [InlineData("open-dispute", "MSG156")]
    public async Task UT_FAR_08_021_OpenObligationsPreventAutomaticCompletion(string obligation, string expectedCode)
    {
        var f = Fixture.ForReadyToComplete();
        var item = f.Milestone.Shipments.Single().ShipmentItems.Single();
        var context = f.Context;
        Assert.True(new OfftakeContractRules().CanComplete(context));

        switch (obligation)
        {
            case "undelivered": f.Milestone.DeliveredQuantity = 9; break;
            case "unpaid": f.Milestone.PaymentStatus = "Unpaid"; break;
            case "inspection-pending": item.ReconciliationStatus = "Pending"; break;
            case "refund-pending": context.Refunds.Add(new RefundTransaction { RefundStatus = "Pending" }); break;
            case "termination-pending":
                context.Contract.ContractTerminationRequest = new ContractTerminationRequest { RequestStatus = "PendingReview" };
                break;
            case "missing-invoice": f.Milestone.Invoices.Clear(); break;
            case "insufficient-receipts": Assert.Single(context.Contract.PaymentTransactions).Amount = 999; break;
            case "deposit-unapplied":
                context.Contract.PaymentTransactions.Add(new PaymentTransaction
                {
                    PaymentPurpose = "ContractDeposit",
                    PaymentStatus = "Success",
                    Amount = 100,
                    PaidAt = DateTime.UtcNow
                });
                break;
            case "open-dispute": context.Disputes.Add(new DisputeTicket { TicketStatus = "Open" }); break;
        }

        Assert.Equal(expectedCode, OfftakeContractRules.CompletionBlocker(context));
        var result = await f.Service.GetFulfillmentProgressAsync(7, 10, default);
        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(FarmerBusinessMessages.Text(expectedCode), result.Value!.Message);
        Assert.Equal("Active", context.Contract.Status);
        Assert.Null(context.Contract.CompletedAt);
        Assert.Empty(context.History);
        Assert.Empty(f.Notifications);
    }

    [Theory]
    [InlineData("exact-100", 10, false, true)]
    [InlineData("tolerance-95", 9.5, false, true)]
    [InlineData("below-tolerance-94.9", 9.49, false, false)]
    [InlineData("shortage-settled", 7, true, true)]
    public async Task UT_FAR_08_022_CompletionSucceedsForFullToleranceAndShortageSettled(
        string scenario, double accepted, bool shortageSettled, bool shouldComplete)
    {
        Assert.NotEmpty(scenario);
        var f = Fixture.ForReadyToComplete();
        f.Milestone.DeliveredQuantity = 10;
        f.Milestone.AcceptedQuantity = (decimal)accepted;
        var item = f.Milestone.Shipments.Single().ShipmentItems.Single();
        item.AcceptedQuantity = (decimal)accepted;
        if (shortageSettled)
        {
            f.Context.History.Add(new AuditLog
            {
                Action = OfftakeContractRules.ShortageSettledAction,
                NewValue = JsonSerializer.Serialize(new { milestoneId = f.Milestone.ContractMilestoneId })
            });
        }

        var result = await f.Service.CompleteIfEligibleAsync(7, 10, default);
        Assert.True(result.IsSuccess, result.Error?.Message);

        if (shouldComplete)
        {
            Assert.Equal("Completed", f.Context.Contract.Status);
            Assert.NotNull(f.Context.Contract.CompletedAt);
            Assert.Equal(FarmerBusinessMessages.Text("MSG159"), result.Value!.Message);
            Assert.Equal(4, f.Notifications.Count);

            // Idempotent re-check does not duplicate completion audit or notices
            await f.Service.CompleteIfEligibleAsync(7, 10, default);
            Assert.Single(f.Context.History, h => h.Action == "Completed");
            Assert.Equal(4, f.Notifications.Count);
        }
        else
        {
            Assert.Equal("Active", f.Context.Contract.Status);
            Assert.Equal("MSG-OC-02", OfftakeContractRules.CompletionBlocker(f.Context));
        }
    }

    [Fact]
    public async Task UT_FAR_08_023_StaleVersionAndInvalidRequestKeyBlockMutations()
    {
        var f = new Fixture();
        string stale = new('0', 64);

        // Invalid RequestKey / ExpectedVersion length
        var badKey = new TerminateContractRequest
        {
            Reason = "Lý do hợp lệ",
            ExpectedVersion = stale,
            RequestKey = "not-a-guid"
        };
        Assert.Equal("MSG120", (await f.Service.RequestTerminationAsync(7, 10, badKey, default)).Error?.Code);

        var badVer = new TerminateContractRequest
        {
            Reason = "Lý do hợp lệ",
            ExpectedVersion = "short",
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("MSG120", (await f.Service.RequestTerminationAsync(7, 10, badVer, default)).Error?.Code);

        // Stale 64-char version conflicts on Delay and Termination
        var delay = new ContractDelayRequest
        {
            MilestoneId = 31,
            Quantity = 10,
            Reason = "Mưa bão",
            ProposedDate = f.Milestone.DueDate.AddDays(2),
            ExpectedVersion = stale,
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("CONFLICT", (await f.Service.ReportDelayAsync(7, 10, delay, default)).Error?.Code);

        var term = new TerminateContractRequest
        {
            Reason = "Bão lũ làm hỏng toàn bộ vụ mùa",
            ExpectedVersion = stale,
            RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("CONFLICT", (await f.Service.RequestTerminationAsync(7, 10, term, default)).Error?.Code);
        Assert.Equal("Active", f.Context.Contract.Status);
        Assert.Empty(f.Context.History);
        Assert.Empty(f.Notifications);
    }

    [Theory]
    [InlineData("PendingReview")]
    [InlineData("Rejected")]
    [InlineData("Approved")]
    public async Task UT_FAR_08_024_ReadContextAndEvidencePathEnforceOwnership(string requestStatus)
    {
        var f = new Fixture();
        f.Context.Contract.ContractTerminationRequest = new ContractTerminationRequest
        {
            RequestStatus = requestStatus,
            Reason = "Recorded reason",
            SettlementAmount = 15000
        };
        f.Context.Disputes.Add(new DisputeTicket
        {
            DisputeTicketId = 61,
            DisputeReason = "ContractDeliveryDiscrepancy",
            TicketStatus = "Open",
            DisputeEvidences =
            [
                new DisputeEvidence { DisputeEvidenceId = 81, SubmittedByUserId = 7, FileUrl = "/test/proof.jpg" }
            ]
        });

        var result = await f.Service.GetContextAsync(7, 10, default);
        Assert.True(result.IsSuccess, result.Error?.Message);
        var detail = JsonSerializer.SerializeToElement(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(requestStatus, detail.GetProperty("termination").GetProperty("requestStatus").GetString());
        Assert.Equal("Active", f.Context.Contract.Status);
        Assert.Empty(f.Context.History);

        Assert.Equal("/resolved/proof.jpg", await f.Service.GetEvidencePathAsync(7, 10, 81, default));
        Assert.Null(await f.Service.GetEvidencePathAsync(7, 10, 999, default));
        Assert.Null(await f.Service.GetEvidencePathAsync(99, 10, 81, default));
    }

    [Fact]
    public void UT_FAR_08_025_DepositDeadlineSkipsWeekendsAndRejectsDeliveryOverlap()
    {
        // Friday 2026-11-06 03:00 UTC (= 10:00 VN): 3 working days -> Mon 9, Tue 10, Wed 11
        var fridayUtc = new DateTime(2026, 11, 6, 3, 0, 0, DateTimeKind.Utc);
        var deliveryOk = new DateOnly(2026, 11, 12);
        var deliveryOverlap = new DateOnly(2026, 11, 11);

        var okDeadline = OfftakeContractRules.DepositDeadline(deliveryOk, fridayUtc, 3);
        Assert.NotNull(okDeadline);
        Assert.Equal(new DateTime(2026, 11, 11, 17, 0, 0, DateTimeKind.Utc), okDeadline);

        var overlapDeadline = OfftakeContractRules.DepositDeadline(deliveryOverlap, fridayUtc, 3);
        Assert.Null(overlapDeadline);
    }

    private sealed class Fixture : IFarmerOfftakeContractRepository, IFarmerComplaintFiles
    {
        public OfftakeContext Context { get; }
        public ContractMilestone Milestone { get; }
        public FarmerOfftakeContractService Service { get; }
        public ContractQuery? ReadFilter { get; private set; }
        public List<Notification> Notifications { get; } = [];

        public Fixture()
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
            Milestone = new ContractMilestone
            {
                ContractMilestoneId = 31,
                MilestoneType = "DeliveryAndPayment",
                DeliveryQuantity = 10,
                Amount = 1000000,
                DueDate = today.AddDays(15),
                FulfillmentStatus = "Pending",
                PaymentStatus = "Unpaid"
            };
            var version = new ContractVersion
            {
                VersionNo = 1,
                VersionStatus = "Signed",
                TermsAndConditions = "Điều 1: Nội dung hợp đồng",
                ProposedByUserId = 8,
                ResponseDueAtUtc = DateTime.UtcNow.AddDays(7)
            };
            version.ContractMilestones.Add(Milestone);
            var contract = new B2bcontract
            {
                B2bcontractId = 10,
                ContractNumber = "OFTC-TEST-10",
                Status = "Active",
                CurrentVersionNo = 1,
                ValidFrom = today,
                ValidUntil = today.AddDays(40),
                FarmerProfile = new FarmerProfile
                {
                    FarmerProfileId = 1,
                    UserId = 7,
                    FarmName = "Nông trại Xanh",
                    VerificationStatus = "Approved",
                    User = new User { UserId = 7, Status = "Active", Role = "Farmer" }
                },
                WholesaleBuyerProfile = new WholesaleBuyerProfile
                {
                    WholesaleBuyerProfileId = 2,
                    UserId = 8,
                    CompanyName = "Công ty Nông sản ABC",
                    RepresentativeName = "Nguyễn Văn B",
                    BusinessAddress = "Hà Nội",
                    User = new User { UserId = 8, PhoneNumber = "0900000008" }
                }
            };
            contract.ContractVersions.Add(version);
            Context = new OfftakeContext
            {
                Contract = contract,
                Seasons = [],
                Batches = [],
                OtherCommitments = [],
                History = [],
                Payouts = [],
                Disputes = [],
                Refunds = [],
                Reviewers = [new User { UserId = 9 }]
            };
            Service = new FarmerOfftakeContractService(this, new(), this);
        }

        public static Fixture ForProposal()
        {
            var f = new Fixture();
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
            f.Context.Contract.Status = "PendingApproval";
            var version = OfftakeContractRules.Current(f.Context);
            version.VersionStatus = "Pending";
            version.ProposedByUserId = 8;
            version.ResponseDueAtUtc = DateTime.UtcNow.AddDays(7);
            var product = new Product { ProductId = 1, ProductName = "Cà chua", Unit = "kg", WholesaleMinQuantity = 5 };
            version.ContractLines.Add(new ContractLine
            {
                ContractLineId = 51,
                ProductId = 1,
                Product = product,
                CommittedQuantity = 10,
                UnitSnapshot = "kg",
                PriceType = "Fixed",
                AgreedPrice = 100000
            });
            f.Milestone.ContractLineId = 51;
            f.Milestone.DueDate = today.AddDays(15);
            f.Context.Contract.ValidFrom = today;
            f.Context.Contract.ValidUntil = today.AddDays(45);
            f.Context.Seasons.Add(new CropSeason
            {
                CropSeasonId = 2,
                ProductId = 1,
                Product = product,
                SeasonName = "Vụ Đông 2026",
                EstimatedYield = 100,
                YieldUnit = "kg",
                Status = "Growing",
                EstimatedHarvestDate = today.AddDays(10)
            });
            return f;
        }

        public static Fixture ForActiveDispatch()
        {
            var f = new Fixture();
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
            var version = OfftakeContractRules.Current(f.Context);
            foreach (var role in new[] { "Farmer", "WholesaleBuyer" })
            {
                version.ContractSignatures.Add(new ContractSignature
                {
                    PartyRole = role,
                    ConfirmationStatus = "Confirmed",
                    ConfirmedAt = DateTime.UtcNow
                });
            }
            var product = new Product { ProductId = 1, ProductName = "Cà chua", Unit = "kg" };
            version.ContractLines.Add(new ContractLine
            {
                ContractLineId = 51,
                ProductId = 1,
                CropSeasonId = 2,
                CommittedQuantity = 10,
                UnitSnapshot = "kg",
                AgreedPrice = 100000,
                Product = product
            });
            f.Milestone.ContractLineId = 51;
            f.Milestone.DueDate = today;
            f.Context.Contract.ValidFrom = today;
            f.Context.Contract.ValidUntil = today.AddDays(30);
            f.Context.Batches.Add(new HarvestBatch
            {
                HarvestBatchId = 3,
                ProductId = 1,
                Product = product,
                CropSeasonId = 2,
                BatchCode = "HB-003",
                Status = "Available",
                ActualHarvestDate = today.AddDays(-1),
                StockEnteredAt = DateTime.UtcNow.AddDays(-1),
                ExpirationDate = today.AddDays(5),
                TraceabilityQrcode = new TraceabilityQrcode { IsRevoked = false },
                AvailableQuantity = 10
            });
            return f;
        }

        public static Fixture ForReadyToComplete()
        {
            var f = new Fixture();
            f.Milestone.DeliveredQuantity = 10;
            f.Milestone.AcceptedQuantity = 10;
            f.Milestone.Amount = 1000;
            f.Milestone.PaymentStatus = "Paid";
            f.Milestone.FulfillmentStatus = "Delivered";
            var shipment = new Shipment();
            shipment.ShipmentItems.Add(new ShipmentItem
            {
                ShippedQuantity = 10,
                ReceivedQuantity = 10,
                AcceptedQuantity = 10,
                ReconciliationStatus = "Accepted"
            });
            f.Milestone.Shipments.Add(shipment);
            f.Milestone.Invoices.Add(new Invoice
            {
                InvoiceId = 10,
                InvoiceNumber = "OFT-INV-31",
                InvoiceStatus = "Paid",
                TotalAmount = 1000
            });
            f.Context.Contract.PaymentTransactions.Add(new PaymentTransaction
            {
                PaymentPurpose = "ContractDelivery",
                PaymentStatus = "Success",
                Amount = 1000,
                PaidAt = DateTime.UtcNow
            });
            return f;
        }

        public Task<FarmerProfile?> FarmerAsync(long actor, CancellationToken ct) =>
            Task.FromResult<FarmerProfile?>(actor == 7 ? Context.Contract.FarmerProfile : null);
        public Task<object> SearchOwnedAsync(long actor, ContractQuery query, CancellationToken ct)
        {
            ReadFilter = query;
            return Task.FromResult<object>(Array.Empty<object>());
        }
        public Task<OfftakeContext?> LoadContextAsync(long actor, long id, bool update, CancellationToken ct) =>
            Task.FromResult<OfftakeContext?>(actor == 7 && id == 10 ? Context : null);
        public Task<FeatureResult<ContractActionResult>> SaveAtomicAsync(
            long actor, long id, Func<OfftakeContext, Task<FeatureResult<ContractActionResult>>> action,
            CancellationToken ct) => action(Context);
        public void Record(AuditLog entry)
        {
            entry.AuditLogId = Context.History.Count + 1;
            Context.History.Add(entry);
        }
        public void Queue(IEnumerable<Notification> notifications) => Notifications.AddRange(notifications);
        public Task<string> SaveAsync(long actor, IFormFile file, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<bool> IsValidOwnedAsync(long actor, string url, CancellationToken ct) =>
            Task.FromResult(actor == 7 && url == "/test/proof.jpg");
        public string? Resolve(long actor, string url) =>
            actor == 7 && url == "/test/proof.jpg" ? "/resolved/proof.jpg" : null;
    }
}
