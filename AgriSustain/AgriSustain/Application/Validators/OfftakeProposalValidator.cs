using System.Text.RegularExpressions;
using AgriSustain.Application.DTOs.Offtake;

namespace AgriSustain.Application.Validators;

public static class OfftakeProposalValidator
{
    private static readonly int[] LegacyArticleNumbers = [1, 2, 3, 4, 6, 7, 8];
    private static readonly Regex ArticleBoundary = new(@"\n\n(?=Điều [0-9]+: )");

    public static bool IsValid(OfftakeProposalRequest proposal)
    {
        const decimal maximumMoney = 9999999999999999.99m;
        if (proposal.RequestId == Guid.Empty || proposal.FarmerId <= 0 || proposal.ProductId <= 0
            || proposal.Quantity is <= 0 or > 999999999999999.999m
            || proposal.UnitPrice is <= 0 or > maximumMoney
            || proposal.DepositAmount is < 0 or > maximumMoney
            || decimal.Round(proposal.Quantity, 3) != proposal.Quantity
            || decimal.Round(proposal.UnitPrice, 2) != proposal.UnitPrice
            || decimal.Round(proposal.DepositAmount, 2) != proposal.DepositAmount
            || proposal.ValidFrom == default || proposal.DeliveryDate < proposal.ValidFrom
            || proposal.DeliveryDate > proposal.ValidUntil
            || string.IsNullOrWhiteSpace(proposal.DeliveryTerms)
            || proposal.DeliveryTerms.Length > 10000 || proposal.PaymentTerms?.Length > 1000
            || proposal.Quantity > maximumMoney / proposal.UnitPrice)
        {
            return false;
        }

        var total = Total(proposal);
        return total > 0 && proposal.DepositAmount <= total;
    }

    public static bool HasCompleteArticles(OfftakeProposalRequest proposal)
    {
        if (string.IsNullOrWhiteSpace(proposal.DeliveryTerms))
        {
            return false;
        }

        var sections = ArticleBoundary.Split(proposal.DeliveryTerms.Replace("\r\n", "\n"));
        return sections.Select((section, index) => HasArticle(section, index + 1)).All(valid => valid)
            || (!string.IsNullOrWhiteSpace(proposal.PaymentTerms) && sections.Length == LegacyArticleNumbers.Length
                && sections.Zip(LegacyArticleNumbers).All(section => HasArticle(section.First, section.Second)));
    }

    public static string? ScheduleError(OfftakeProposalRequest proposal, DateOnly today)
    {
        var replyDays = proposal.ReplyDays ?? proposal.ResponseDays ?? 7;
        var depositDays = proposal.DepositDays ?? 3;
        if (replyDays is < 1 or > 14 || depositDays is < 1 or > 7)
            return "Hạn phản hồi phải từ 1–14 ngày và hạn cọc từ 1–7 ngày làm việc.";
        if (proposal.ValidFrom.Year < 9999 && proposal.ValidUntil > proposal.ValidFrom.AddYears(1))
            return "Hợp đồng chỉ có hiệu lực tối đa 12 tháng.";
        if (proposal.ValidFrom < today)
            return "Ngày bắt đầu hiệu lực phải từ hôm nay trở đi.";
        if (proposal.DeliveryDate.DayNumber - proposal.ValidFrom.DayNumber < 3)
            return "Ngày giao hàng dự kiến phải cách ngày bắt đầu hiệu lực ít nhất 3 ngày.";

        if (proposal.ValidUntil.DayNumber - today.DayNumber < replyDays)
            return "Hạn trả lời vượt quá ngày hết hiệu lực hợp đồng. Hãy giảm số ngày trả lời hoặc đổi ngày hết hiệu lực.";

        var day = today.AddDays(replyDays);
        // Reserve the agreed working days even if both parties only confirm on the response deadline.
        while (depositDays > 0 && day < proposal.ValidUntil)
        {
            day = day.AddDays(1);
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                depositDays--;
        }
        if (depositDays > 0)
            return "Hạn cọc dự kiến vượt quá ngày hết hiệu lực nếu hai bên xác nhận vào ngày cuối của hạn trả lời. Hãy giảm số ngày hoặc đổi ngày hết hiệu lực.";

        return null;
    }

    private static bool HasArticle(string section, int number)
    {
        var prefix = $"Điều {number}: ";
        var lineBreak = section.IndexOf('\n');
        return lineBreak > prefix.Length && section.StartsWith(prefix, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(section[prefix.Length..lineBreak])
            && !string.IsNullOrWhiteSpace(section[(lineBreak + 1)..]);
    }

    internal static decimal Total(OfftakeProposalRequest proposal) =>
        decimal.Round(proposal.Quantity * proposal.UnitPrice, 0, MidpointRounding.AwayFromZero);
}
