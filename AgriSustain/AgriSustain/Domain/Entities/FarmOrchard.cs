namespace AgriSustain.Domain.Entities;

public sealed class FarmOrchard
{
    public long FarmOrchardId { get; set; }

    public long FarmerProfileId { get; set; }

    public long ProductId { get; set; }

    public string Name { get; set; } = null!;
}
