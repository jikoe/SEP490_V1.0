using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Verification;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public sealed class KycVerificationService(
    IKycVerificationRepository repository,
    IActorContext actorContext,
    TimeProvider clock) : IKycVerificationService
{
    public const string MSG01 = "Không tìm thấy hồ sơ KYC phù hợp với tiêu chí tìm kiếm.";
    public const string MSG27 = "Phê duyệt hồ sơ KYC thành công. Trạng thái xác minh đã được cập nhật.";
    public const string MSG28 = "Đã từ chối hồ sơ KYC và gửi thông báo cho người dùng.";
    public const string MSG_REQUEST_INFO = "Đã gửi yêu cầu bổ sung thông tin KYC cho người dùng.";
    public const string MSG_REVOKE = "Đã thu hồi trạng thái xác minh KYC và gửi thông báo cho người dùng.";

    public static string ComputeConcurrencyVersion(User user)
    {
        string input = JsonSerializer.Serialize(new
        {
            user.UserId,
            user.Status,
            user.IsEmailVerified,
            VerificationStatus = GetCurrentVerificationStatus(user),
            ApprovedAt = user.FarmerProfile?.ApprovedAt ?? user.WholesaleBuyerProfile?.ApprovedAt,
            RejectReason = user.FarmerProfile?.RejectReason ?? user.WholesaleBuyerProfile?.RejectReason,
            EntityName = user.FarmerProfile?.FarmName ?? user.WholesaleBuyerProfile?.CompanyName,
            RepresentativeName = user.FarmerProfile?.RepresentativeName ?? user.WholesaleBuyerProfile?.RepresentativeName,
            LegalNumber = user.FarmerProfile?.BusinessLicenseNumber ?? user.WholesaleBuyerProfile?.TaxCode,
            DocumentUrl = user.WholesaleBuyerProfile?.DocumentUrl
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    private async Task<User?> GetAuthorizedOfficerAsync(CancellationToken cancellationToken)
    {
        var actor = await repository.FindActorAsync(actorContext.UserId, cancellationToken);
        if (actor is null || actor.Status != "Active" || actor.IsTemporarilyLocked(clock.GetUtcNow()))
        {
            return null;
        }

        return actor.Role is "VerificationOfficer" or "Verification Officer"
            or "SystemAdmin" or "Administrator" or "Admin"
            ? actor
            : null;
    }

    public async Task<UseCaseResult<Page<KycApplicationSummaryDto>>> SearchAsync(
        KycApplicationSearch search,
        CancellationToken cancellationToken)
    {
        if (await GetAuthorizedOfficerAsync(cancellationToken) is null)
        {
            return Denied<Page<KycApplicationSummaryDto>>();
        }

        var normalized = search with
        {
            Keyword = search.Keyword?.Trim(),
            Role = string.IsNullOrWhiteSpace(search.Role) ? null : search.Role.Trim(),
            Status = string.IsNullOrWhiteSpace(search.Status) ? null : search.Status.Trim(),
            Page = Math.Max(search.Page, 1),
            PageSize = Math.Clamp(search.PageSize, 1, 100)
        };

        return UseCaseResult<Page<KycApplicationSummaryDto>>.Success(
            await repository.SearchAsync(normalized, cancellationToken));
    }

    public async Task<UseCaseResult<KycApplicationDetailDto>> GetDetailAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        if (await GetAuthorizedOfficerAsync(cancellationToken) is null)
        {
            return Denied<KycApplicationDetailDto>();
        }

        var detail = await repository.GetDetailAsync(userId, cancellationToken);
        return detail is null
            ? Missing<KycApplicationDetailDto>()
            : UseCaseResult<KycApplicationDetailDto>.Success(detail);
    }

    public async Task<UseCaseResult<KycReviewResultDto>> ReviewAsync(
        long userId,
        KycReviewDecisionRequest request,
        CancellationToken cancellationToken)
    {
        var officer = await GetAuthorizedOfficerAsync(cancellationToken);
        if (officer is null)
        {
            return Denied<KycReviewResultDto>();
        }

        var action = request.Action?.Trim().ToLowerInvariant();
        if (action is not ("approve" or "reject" or "request-info" or "revoke"))
        {
            return UseCaseResult<KycReviewResultDto>.Failure(
                "INVALID_ACTION",
                "Thao tác thẩm định không hợp lệ. Chỉ chấp nhận approve, reject, request-info hoặc revoke.");
        }

        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (action is "reject" or "request-info" or "revoke")
        {
            if (string.IsNullOrWhiteSpace(reason))
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "REASON_REQUIRED",
                    action switch
                    {
                        "reject" => "Vui lòng nhập lý do từ chối hồ sơ KYC.",
                        "revoke" => "Vui lòng nhập lý do thu hồi xác minh KYC.",
                        _ => "Vui lòng nhập nội dung yêu cầu bổ sung thông tin KYC."
                    });
            }

            if (reason.Length > 500)
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "REASON_TOO_LONG",
                    "Lý do hoặc nội dung yêu cầu không được vượt quá 500 ký tự.");
            }
        }
        else if (reason is { Length: > 500 })
        {
            return UseCaseResult<KycReviewResultDto>.Failure(
                "REASON_TOO_LONG",
                "Ghi chú phê duyệt không được vượt quá 500 ký tự.");
        }

        var user = await repository.GetUserForKycReviewAsync(userId, cancellationToken);
        if (user is null || user.Role is not ("Farmer" or "WholesaleBuyer"))
        {
            return Missing<KycReviewResultDto>();
        }

        // Optimistic concurrency guard: detect stale UI or concurrent edit/review by another officer.
        if (!string.IsNullOrWhiteSpace(request.ExpectedVersion)
            && !string.Equals(request.ExpectedVersion.Trim(), ComputeConcurrencyVersion(user), StringComparison.Ordinal))
        {
            return UseCaseResult<KycReviewResultDto>.Failure(
                "CONCURRENT_MODIFICATION",
                "Hồ sơ KYC đã bị thay đổi hoặc vừa được chuyên viên khác xử lý. Vui lòng tải lại trang trước khi thao tác.",
                "Conflict");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var targetStatus = action switch
        {
            "approve" => VerificationStatuses.Approved,
            "reject" => VerificationStatuses.Rejected,
            "revoke" => VerificationStatuses.Revoked,
            _ => VerificationStatuses.AdditionalInfoRequired
        };

        string previousVerificationStatus = GetCurrentVerificationStatus(user);
        string previousAccountStatus = user.Status;

        if (action == "revoke")
        {
            if (previousVerificationStatus is not (VerificationStatuses.Approved or "Verified"))
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "INVALID_STATUS",
                    "Chỉ có thể thu hồi KYC đối với hồ sơ đang ở trạng thái Đã xác minh.",
                    "Conflict");
            }
        }
        else
        {
            if (previousVerificationStatus is VerificationStatuses.Approved or "Verified")
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "ALREADY_APPROVED",
                    "Hồ sơ KYC đã ở trạng thái Đã xác minh, không thể thẩm định lại.",
                    "Conflict");
            }

            if (previousVerificationStatus is VerificationStatuses.Rejected)
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "ALREADY_REJECTED",
                    "Hồ sơ KYC đã bị từ chối và đang chờ người dùng cập nhật, nộp lại hồ sơ.",
                    "Conflict");
            }

            if (previousVerificationStatus is VerificationStatuses.AdditionalInfoRequired)
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "ADDITIONAL_INFO_REQUIRED",
                    "Hồ sơ KYC đang chờ người dùng bổ sung thông tin và nộp lại.",
                    "Conflict");
            }

            if (previousVerificationStatus is VerificationStatuses.Revoked)
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "ALREADY_REVOKED",
                    "Hồ sơ KYC đã bị thu hồi và đang chờ người dùng cập nhật, nộp lại hồ sơ.",
                    "Conflict");
            }

            if (previousVerificationStatus is VerificationStatuses.NotSubmitted)
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "NOT_SUBMITTED",
                    "Hồ sơ người dùng chưa được gửi thẩm định KYC (trạng thái Chưa nộp).",
                    "Conflict");
            }

            if (!VerificationStatuses.IsPending(previousVerificationStatus))
            {
                return UseCaseResult<KycReviewResultDto>.Failure(
                    "INVALID_STATUS",
                    "Chỉ có thể thẩm định hồ sơ khi đang ở trạng thái Chờ thẩm định.",
                    "Conflict");
            }

            if (action == "approve")
            {
                if (string.Equals(user.Status, "Suspended", StringComparison.OrdinalIgnoreCase))
                {
                    return UseCaseResult<KycReviewResultDto>.Failure(
                        "ACCOUNT_SUSPENDED",
                        "Không thể phê duyệt KYC vì tài khoản người dùng đang bị tạm ngưng (Suspended).",
                        "Conflict");
                }

                if (!user.IsEmailVerified)
                {
                    return UseCaseResult<KycReviewResultDto>.Failure(
                        "EMAIL_NOT_VERIFIED",
                        "Không thể phê duyệt KYC vì tài khoản người dùng chưa xác thực địa chỉ email.",
                        "Conflict");
                }

                if (user.FarmerProfile is { BusinessLicenseNumber: { } license }
                    && !string.IsNullOrWhiteSpace(license)
                    && await repository.IsBusinessLicenseDuplicateAsync(license.Trim(), user.UserId, cancellationToken))
                {
                    return UseCaseResult<KycReviewResultDto>.Failure(
                        "BUSINESS_LICENSE_EXISTS",
                        "Không thể phê duyệt KYC vì Số ĐKKD / Mã số HTX đã tồn tại ở tài khoản nông trại khác.",
                        "Conflict");
                }
            }
        }

        if (user.FarmerProfile is not null)
        {
            user.FarmerProfile.VerificationStatus = targetStatus;
            user.FarmerProfile.ApprovedAt = action == "approve" ? now : null;
            user.FarmerProfile.RejectReason = action == "approve" ? null : reason;

            if (action is "approve" or "reject")
            {
                foreach (var certificate in user.FarmerProfile.FarmCertificates)
                {
                    // Chỉ cập nhật các chứng chỉ đang chờ thẩm định (Pending / PendingReview).
                    // Không ghi đè lên các chứng chỉ đã được Verified hoặc đã bị thu hồi/từ chối từ trước.
                    // Khi yêu cầu bổ sung thông tin (request-info), giữ nguyên trạng thái chứng chỉ để nông dân không bị từ chối oan.
                    if (certificate.VerificationStatus is "Pending" or "PendingReview" or null)
                    {
                        certificate.VerificationStatus = action == "approve" ? "Verified" : "Rejected";
                        certificate.ReviewedByUserId = officer.UserId;
                        certificate.ReviewedAt = now;
                        if (action == "reject")
                        {
                            certificate.RevocationReason = reason;
                        }
                    }
                }
            }
        }
        else if (user.WholesaleBuyerProfile is not null)
        {
            user.WholesaleBuyerProfile.VerificationStatus = targetStatus;
            user.WholesaleBuyerProfile.ApprovedAt = action == "approve" ? now : null;
            user.WholesaleBuyerProfile.RejectReason = action == "approve" ? null : reason;
        }

        if (user.Status != "Suspended")
        {
            // Khi thẩm định KYC (Approve / Reject / Request-info):
            // - Trạng thái hồ sơ KYC (VerificationStatus) được cập nhật tương ứng (Approved / Rejected / AdditionalInfoRequired).
            // - Trạng thái tài khoản người dùng (user.Status) được duy trì là "Active" (hoặc kích hoạt Active nếu trước đó là Pending),
            //   để người dùng không bị khóa tài khoản mà vẫn có thể đăng nhập, xem thông báo/lý do từ chối và cập nhật lại hồ sơ (Option 2).
            user.Status = "Active";
        }

        var auditAction = action switch
        {
            "approve" => "ApproveKyc",
            "reject" => "RejectKyc",
            "revoke" => "RevokeKyc",
            _ => "RequestKycInfo"
        };

        repository.AddAudit(new AuditLog
        {
            PerformedByUserId = officer.UserId,
            EntityType = "KycApplication",
            EntityId = user.UserId,
            Action = auditAction,
            OldValue = JsonSerializer.Serialize(new
            {
                VerificationStatus = previousVerificationStatus,
                AccountStatus = previousAccountStatus
            }),
            NewValue = JsonSerializer.Serialize(new
            {
                VerificationStatus = targetStatus,
                AccountStatus = user.Status
            }),
            Reason = reason,
            OccurredAt = now,
            TraceId = actorContext.TraceId
        });

        var (notificationTitle, notificationContent, resultMessage) = action switch
        {
            "approve" => (
                "Hồ sơ KYC đã được phê duyệt",
                "Hồ sơ xác minh danh tính / pháp lý (KYC) của bạn đã được Chuyên viên thẩm định phê duyệt. Tài khoản đã sẵn sàng sử dụng các chức năng trên hệ thống.",
                MSG27),
            "reject" => (
                "Hồ sơ KYC bị từ chối",
                $"Hồ sơ xác minh KYC của bạn chưa được chấp thuận. Lý do: {reason}",
                MSG28),
            "revoke" => (
                "Hồ sơ KYC đã bị thu hồi",
                $"Trạng thái xác minh KYC của bạn đã bị Chuyên viên thẩm định thu hồi. Lý do: {reason}. Vui lòng cập nhật lại hồ sơ pháp lý và gửi thẩm định lại.",
                MSG_REVOKE),
            _ => (
                "Yêu cầu bổ sung thông tin KYC",
                $"Chuyên viên thẩm định yêu cầu bạn bổ sung/chỉnh sửa thông tin KYC: {reason}",
                MSG_REQUEST_INFO)
        };

        repository.AddNotification(new Notification
        {
            UserId = user.UserId,
            Title = notificationTitle,
            Content = notificationContent,
            NotificationType = "KycVerification",
            IsRead = false,
            SentAt = now,
            DeliveryChannel = "InApp",
            DeliveryStatus = "Sent",
            RetryCount = 0,
            RelatedRecordType = "User",
            RelatedRecordId = user.UserId
        });

        bool committed = await repository.TrySaveKycReviewAsync(
            user.UserId,
            user.Role,
            previousVerificationStatus,
            cancellationToken);
        if (!committed)
        {
            return UseCaseResult<KycReviewResultDto>.Failure(
                "CONCURRENT_MODIFICATION",
                "Hồ sơ KYC vừa được chuyên viên khác xử lý hoặc trạng thái đã thay đổi. Vui lòng tải lại trang.",
                "Conflict");
        }

        var effectiveAccountStatus = ComputeEffectiveAccountStatus(user, targetStatus);
        return UseCaseResult<KycReviewResultDto>.Success(new KycReviewResultDto(
            user.UserId,
            targetStatus,
            effectiveAccountStatus,
            resultMessage,
            now,
            officer.FullName,
            reason,
            ComputeConcurrencyVersion(user)));
    }

    public async Task<UseCaseResult<CertificateReviewResultDto>> ReviewCertificateAsync(
        long certificateId,
        CertificateReviewDecisionRequest request,
        CancellationToken cancellationToken)
    {
        var officer = await GetAuthorizedOfficerAsync(cancellationToken);
        if (officer is null)
        {
            return Denied<CertificateReviewResultDto>();
        }

        var action = request.Action?.Trim().ToLowerInvariant();
        if (action is not ("approve" or "verify" or "reject" or "revoke"))
        {
            return UseCaseResult<CertificateReviewResultDto>.Failure(
                "INVALID_ACTION",
                "Thao tác thẩm định chứng chỉ không hợp lệ. Chỉ chấp nhận approve, reject hoặc revoke.");
        }

        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (action is "reject" or "revoke")
        {
            if (string.IsNullOrWhiteSpace(reason))
            {
                return UseCaseResult<CertificateReviewResultDto>.Failure(
                    "REASON_REQUIRED",
                    action == "revoke"
                        ? "Vui lòng nhập lý do thu hồi chứng chỉ."
                        : "Vui lòng nhập lý do từ chối chứng chỉ.");
            }

            if (reason.Length > 500)
            {
                return UseCaseResult<CertificateReviewResultDto>.Failure(
                    "REASON_TOO_LONG",
                    "Lý do không được vượt quá 500 ký tự.");
            }
        }

        var certificate = await repository.FindCertificateAsync(certificateId, cancellationToken);
        if (certificate is null)
        {
            return UseCaseResult<CertificateReviewResultDto>.Failure(
                "NOT_FOUND",
                "Không tìm thấy chứng chỉ chất lượng nông trại.",
                "NotFound");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now.AddHours(7));
        string? currentCertStatus = certificate.VerificationStatus;
        bool isCertPending = string.IsNullOrWhiteSpace(currentCertStatus)
            || VerificationStatuses.IsPending(currentCertStatus)
            || string.Equals(currentCertStatus, "PendingReview", StringComparison.OrdinalIgnoreCase);
        bool isCertVerified = string.Equals(currentCertStatus, "Verified", StringComparison.OrdinalIgnoreCase)
            || string.Equals(currentCertStatus, VerificationStatuses.Approved, StringComparison.OrdinalIgnoreCase);

        if (action is "approve" or "verify")
        {
            if (!isCertPending)
            {
                return UseCaseResult<CertificateReviewResultDto>.Failure(
                    "INVALID_CERTIFICATE_STATUS",
                    "Chỉ có thể phê duyệt chứng chỉ đang ở trạng thái Chờ thẩm định.",
                    "Conflict");
            }

            if (certificate.ExpiryDate.HasValue && certificate.ExpiryDate.Value <= today)
            {
                return UseCaseResult<CertificateReviewResultDto>.Failure(
                    "CERTIFICATE_EXPIRED",
                    "Không thể phê duyệt chứng chỉ đã hết hạn hiệu lực.",
                    "Conflict");
            }
        }
        else if (action == "reject")
        {
            if (!isCertPending)
            {
                return UseCaseResult<CertificateReviewResultDto>.Failure(
                    "INVALID_CERTIFICATE_STATUS",
                    "Chỉ có thể từ chối chứng chỉ đang ở trạng thái Chờ thẩm định.",
                    "Conflict");
            }
        }
        else if (action == "revoke")
        {
            if (!isCertVerified)
            {
                return UseCaseResult<CertificateReviewResultDto>.Failure(
                    "INVALID_CERTIFICATE_STATUS",
                    "Chỉ có thể thu hồi chứng chỉ đang ở trạng thái Đã xác minh (Verified).",
                    "Conflict");
            }
        }

        string newStatus = action switch
        {
            "approve" or "verify" => "Verified",
            "revoke" => "Revoked",
            _ => "Rejected"
        };

        certificate.VerificationStatus = newStatus;
        certificate.ReviewedByUserId = officer.UserId;
        certificate.ReviewedAt = now;
        certificate.RevocationReason = action is "reject" or "revoke" ? reason : null;

        repository.AddAudit(new AuditLog
        {
            PerformedByUserId = officer.UserId,
            EntityType = "FarmCertificate",
            EntityId = certificate.FarmCertificateId,
            Action = action == "revoke" ? "RevokeFarmCertificate"
                : action is "approve" or "verify" ? "ApproveFarmCertificate"
                : "RejectFarmCertificate",
            Reason = reason,
            OccurredAt = now
        });

        // Notify farmer
        if (certificate.FarmerProfile?.UserId is { } farmerUserId)
        {
            string notifTitle = newStatus switch
            {
                "Verified" => "Chứng chỉ nông trại của bạn đã được xác minh",
                "Revoked" => "Chứng chỉ nông trại của bạn đã bị thu hồi",
                _ => "Chứng chỉ nông trại của bạn bị từ chối"
            };
            string notifContent = newStatus switch
            {
                "Verified" => $"Chứng chỉ {certificate.CertificateType} (Số: {certificate.CertificateNumber}) của bạn đã được xác minh thành công và kích hoạt huy hiệu trên sàn.",
                "Revoked" => $"Chứng chỉ {certificate.CertificateType} (Số: {certificate.CertificateNumber}) của bạn đã bị thu hồi. Lý do: {reason}",
                _ => $"Chứng chỉ {certificate.CertificateType} (Số: {certificate.CertificateNumber}) của bạn đã bị từ chối thẩm định. Lý do: {reason}"
            };

            repository.AddNotification(new Notification
            {
                UserId = farmerUserId,
                NotificationType = "CertificateReview",
                Title = notifTitle,
                Content = notifContent,
                SentAt = now,
                DeliveryChannel = "InApp",
                IsRead = false,
                DeliveryStatus = "Sent",
                RetryCount = 0,
                RelatedRecordType = "FarmCertificate",
                RelatedRecordId = certificate.FarmCertificateId
            });
        }

        await repository.SaveChangesAsync(cancellationToken);

        string message = newStatus switch
        {
            "Verified" => "Phê duyệt chứng chỉ thành công. Trạng thái đã được cập nhật thành Đã xác minh (Verified).",
            "Revoked" => "Thu hồi chứng chỉ thành công.",
            _ => "Từ chối chứng chỉ thành công."
        };

        return UseCaseResult<CertificateReviewResultDto>.Success(new CertificateReviewResultDto(
            certificate.FarmCertificateId,
            newStatus,
            message,
            now,
            officer.FullName,
            reason));
    }

    private static string GetCurrentVerificationStatus(User user)
    {
        if (user.FarmerProfile is not null)
        {
            return user.FarmerProfile.VerificationStatus;
        }

        if (user.WholesaleBuyerProfile is not null)
        {
            return user.WholesaleBuyerProfile.VerificationStatus;
        }

        return VerificationStatuses.NotSubmitted;
    }

    private static string ComputeEffectiveAccountStatus(User user, string verificationStatus)
    {
        if (user.Status == "Suspended")
        {
            return "Suspended";
        }

        return user.Status;
    }

    private static UseCaseResult<T> Denied<T>() => UseCaseResult<T>.Failure(
        "FORBIDDEN",
        "Bạn không có quyền truy cập chức năng thẩm định KYC.",
        "Forbidden");

    private static UseCaseResult<T> Missing<T>() => UseCaseResult<T>.Failure(
        "NOT_FOUND",
        "Không tìm thấy hồ sơ KYC.",
        "NotFound");
}
