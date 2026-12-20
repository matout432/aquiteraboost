using System.Globalization;
using System.Text.RegularExpressions;

namespace Aquitera.GameBooster.Hardware;

/// <summary>
/// Reads the rated (XMP/EXPO) speed encoded in common memory kit part numbers.
/// WMI often reports the running speed in both Speed and ConfiguredClockSpeed, so the
/// part number is the only reliable software-visible source of the rated speed.
/// Unknown formats return null: never guessed.
/// </summary>
public static partial class MemoryPartNumber
{
    public static int? TryGetRatedSpeedMts(string? partNumber)
    {
        if (string.IsNullOrWhiteSpace(partNumber)) return null;
        var pn = partNumber.Trim().ToUpperInvariant();

        // G.Skill: F4-3600C16D-16GTZNC, F5-6000J3038F16G
        if (GSkill().Match(pn) is { Success: true } g) return Parse(g.Groups[1].Value);
        // Corsair: CMK16GX4M2B3200C16, CMK32GX5M2B6000C36
        if (Corsair().Match(pn) is { Success: true } c) return Parse(c.Groups[1].Value);
        // Kingston FURY: KF436C16BB/8 (3600), KF560C36BBE-16 (6000)
        if (Kingston().Match(pn) is { Success: true } k) return Parse(k.Groups[2].Value) * 100;
        // Crucial Ballistix: BL2K8G36C16U4B (3600)
        if (Ballistix().Match(pn) is { Success: true } b) return Parse(b.Groups[1].Value) * 100;
        return null;
    }

    private static int Parse(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^F[45]-(\d{4})[A-Z]")]
    private static partial Regex GSkill();

    [GeneratedRegex(@"^CM[A-Z0-9]*X[45]M\d[A-Z]?(\d{4})C\d")]
    private static partial Regex Corsair();

    [GeneratedRegex(@"^KF([45])(\d{2})C\d")]
    private static partial Regex Kingston();

    [GeneratedRegex(@"^BL\d*K?\d+G(\d{2})C\d")]
    private static partial Regex Ballistix();
}
