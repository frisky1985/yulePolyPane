using System.Text;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Business codes are the stable identity of a trace node. They are normalized for
/// comparison only; the original spelling is preserved for display.
/// </summary>
public static class TraceIdentity
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return value.Normalize(NormalizationForm.FormKC).Trim();
    }

    public static string CreateKey(string? value) => Normalize(value).ToUpperInvariant();

    public static bool IsSameId(string? left, string? right) =>
        string.Equals(CreateKey(left), CreateKey(right), StringComparison.Ordinal);

    public static bool IsValid(string? value) => Normalize(value).Length > 0;
}
