using Inventory.Domain.Catalogue;
using Xunit;

namespace Inventory.UnitTests;

public sealed class CatalogueRulesTests
{
    [Fact]
    public void NormalizesDisplayAndOrdinalKeyBeforeCheckingLength()
    {
        Assert.True(CatalogueText.TryCreate("  e\u0301-9  ", 3, out var code));
        Assert.Equal("é-9", code.Display);
        Assert.Equal("É-9", code.Key);
        Assert.True(CatalogueText.TryCreate(string.Concat(Enumerable.Repeat("e\u0301", 64)), 64, out _));
        Assert.False(CatalogueText.TryCreate(new string('x', 65), 64, out _));
        Assert.False(CatalogueText.TryCreate(" \t ", 64, out _));
        Assert.False(CatalogueText.TryCreate("a\0b", 64, out _));
        Assert.False(CatalogueText.TryCreate("\uD800", 64, out _));
    }

    [Fact]
    public void QuantityRulesPreserveScaleAndExactRange()
    {
        Assert.True(QuantityLimits.ValidThreshold(0m));
        Assert.True(QuantityLimits.ValidThreshold(999999999999.999999m));
        Assert.False(QuantityLimits.ValidThreshold(1000000000000m));
        Assert.False(QuantityLimits.ValidThreshold(-0.000001m));
        Assert.True(QuantityLimits.FitsPrecision(1m, 0));
        Assert.False(QuantityLimits.FitsPrecision(1.0m, 0));
        Assert.True(QuantityLimits.FitsPrecision(0.000001m, 6));
        Assert.False(QuantityLimits.FitsPrecision(0.0000001m, 6));
        Assert.False(QuantityLimits.SupportsPrecision(-1));
        Assert.False(QuantityLimits.SupportsPrecision(7));
    }
}
