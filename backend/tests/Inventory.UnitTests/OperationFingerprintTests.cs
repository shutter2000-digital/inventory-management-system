using Inventory.Application.Transactions;
using Xunit;

namespace Inventory.UnitTests;

public sealed class OperationFingerprintTests
{
    [Fact]
    public void FreezesVersionOneAndNormalizesTypedSemanticValues()
    {
        var id = Guid.Parse("a1f2667d-52fb-4ea4-8b45-570dd3116374");
        var date = new DateOnly(2026, 12, 4);
        var original = new Payload(date, id);
        var equivalent = new
        {
            steps = new[] { 2, 1 },
            reference = Guid.ParseExact(id.ToString("D").ToUpperInvariant(), "D"),
            quantity = 1.250000m,
            date = DateOnly.ParseExact("2026-12-04", "yyyy-MM-dd"),
            allow = false
        };

        var expected = "8ff68907d8c91c50020d2f3d0dd203d58c19b3ba4e273d98aa17b83ff127c37a";
        Assert.Equal(1, OperationFingerprint.Version);
        Assert.Equal(expected, OperationFingerprint.Compute("CreateMaterial", id, original));
        Assert.Equal(expected, OperationFingerprint.Compute("CreateMaterial", id, equivalent));
        Assert.Equal(expected, OperationFingerprint.Compute("CreateMaterial", id, new Payload(date, id, Allow: false)));
        Assert.NotEqual(expected, OperationFingerprint.Compute("UpdateMaterial", id, original));
        Assert.NotEqual(expected, OperationFingerprint.Compute("CreateMaterial", Guid.Empty, original));
        Assert.NotEqual(expected, OperationFingerprint.Compute("CreateMaterial", id, original with { Quantity = 1.26m }));
        Assert.NotEqual(expected, OperationFingerprint.Compute("CreateMaterial", id, original with { Steps = [1, 2] }));
        Assert.NotEqual(expected, OperationFingerprint.Compute("CreateMaterial", id, original with { Date = date.AddDays(1) }));
    }

    private sealed record Payload(DateOnly Date, Guid Reference, decimal Quantity = 1.25m, bool Allow = false)
    {
        public int[] Steps { get; init; } = [2, 1];
    }
}
