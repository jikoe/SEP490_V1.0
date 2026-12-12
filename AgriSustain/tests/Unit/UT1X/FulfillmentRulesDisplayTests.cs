using AgriSustain.Application.Services;
using Xunit;

namespace AgriSustain.UnitTests.UT1X;

/// <summary>
/// UC-FAR-06 3.1.1: the Farmer sees the recipient's telephone masked, and history lines recorded without a reason
/// read as Vietnamese text instead of the raw action code.
/// </summary>
[Trait("UseCase", "UC-FAR-06")]
public sealed class FulfillmentRulesDisplayTests
{
    [Theory]
    [InlineData("0982000001", "098****001")]
    [InlineData(" 0912345678 ", "091****678")]
    [InlineData("1234567", "123*567")]
    [InlineData("123456", "******")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void MaskPhone_KeepsFirstAndLastThreeDigits(string? phone, string expected)
    {
        Assert.Equal(expected, FulfillmentRules.MaskPhone(phone));
    }

    [Theory]
    [InlineData("confirm", "Nông trại xác nhận đơn hàng")]
    [InlineData("ready", "Nông trại đánh dấu sẵn sàng giao")]
    [InlineData("dispatch", "Nông trại bắt đầu giao hàng mô phỏng")]
    [InlineData("delivery-report", "Nông trại báo giao hàng không thành công")]
    [InlineData("Khách yêu cầu hủy: Đặt nhầm", "Khách yêu cầu hủy: Đặt nhầm")]
    [InlineData(null, null)]
    public void HistoryReason_TranslatesRawActionCodes(string? reason, string? expected)
    {
        Assert.Equal(expected, FulfillmentRules.HistoryReason(reason));
    }
}
