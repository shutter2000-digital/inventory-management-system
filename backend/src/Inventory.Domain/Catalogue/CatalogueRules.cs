using System.Text;

namespace Inventory.Domain.Catalogue;

public readonly record struct CatalogueText(string Display, string Key)
{
    public const int CodeLength = 64;
    public const int NameLength = 200;
    public const int SymbolLength = 32;
    public const int NotesLength = 1000;

    public static bool TryCreate(string? value, int maxLength, out CatalogueText text)
    {
        text = default;
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\0'))
        {
            return false;
        }

        try
        {
            var display = value.Trim().Normalize(NormalizationForm.FormC);
            var key = display.ToUpperInvariant();
            if (!Fits(display, maxLength) || !Fits(key, maxLength))
            {
                return false;
            }

            text = new CatalogueText(display, key);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool ValidText(string? value, int maxLength) =>
        value is null || (!value.Contains('\0') && Fits(value.Trim(), maxLength));

    private static bool Fits(string text, int maxLength) => text.EnumerateRunes().Take(maxLength + 1).Count() <= maxLength;
}

public static class QuantityLimits
{
    public const int MaximumPrecision = 6;
    public const decimal Maximum = 999999999999.999999m;

    public static bool SupportsPrecision(int precision) => precision is >= 0 and <= MaximumPrecision;

    public static bool ValidThreshold(decimal threshold) => threshold is >= 0 and <= Maximum;

    public static bool FitsPrecision(decimal value, int precision) =>
        ((decimal.GetBits(value)[3] >> 16) & 255) <= precision;
}
