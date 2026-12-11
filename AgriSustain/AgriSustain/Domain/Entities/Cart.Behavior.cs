namespace AgriSustain.Domain.Entities;

public partial class Cart
{
    /// <summary>UC-RC-01: a cart holds at most this many product lines.</summary>
    public const int MaxLines = 100;

    public CartItem? FindLine(long productId, long? batchId) =>
        CartItems.SingleOrDefault(item => item.ProductId == productId
            && item.HarvestBatchId == batchId
            && item.PreOrderCampaignId == null);

    public void RemoveLines(IEnumerable<long> itemIds)
    {
        var ids = itemIds.ToHashSet();
        foreach (var item in CartItems.Where(item => ids.Contains(item.CartItemId)).ToArray())
        {
            CartItems.Remove(item);
        }
    }
}
