export const supportOfftakeMessages = Object.freeze({
    loading: "Đang tải hồ sơ…",
    empty: "Không có yêu cầu chấm dứt hợp đồng phù hợp với bộ lọc.",
    emptyCount: "0 yêu cầu",
    unavailable: "Không thể tải hồ sơ. Vui lòng thử lại.",
    invalid: "Vui lòng kiểm tra lại thông tin.",
    missingEvidence: "Không thể mở bằng chứng. Vui lòng thử lại.",
    noEvidence: "Chưa có bằng chứng đính kèm.",
    amount: "Nhập số tiền nguyên từ 0 đ đến số dư có thể quyết toán.",
    saved: "Đã ghi nhận quyết định.",
    requestStatus: {
        PendingReview: "Chờ xem xét", WaitingEvidence: "Chờ bổ sung bằng chứng", Pending: "Chờ xem xét",
        Approved: "Đã chấp thuận", Rejected: "Đã từ chối", Cancelled: "Đã hủy"
    },
    contractStatus: {
        AwaitingDeposit: "Chờ đặt cọc", Active: "Đang thực hiện",
        Terminated: "Đã chấm dứt", Completed: "Hoàn thành", Cancelled: "Đã hủy"
    },
    parties: { Farmer: "Nông dân", WholesaleBuyer: "Doanh nghiệp mua hàng" },
    dispositions: { Refund: "Hoàn cho doanh nghiệp", Farmer: "Chi cho nông dân" },
    finance: { Pending: "Chờ Finance Staff xử lý" }
});
