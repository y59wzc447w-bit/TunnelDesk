using System.Text.RegularExpressions;

namespace TunnelDesk.Core.UpdateManager;

public sealed partial class VersionNumber : IComparable<VersionNumber>
{
    private readonly int[] numbers;
    private readonly string[] pre;
    public VersionNumber(string text)
    {
        var match = Pattern().Match(text);
        if (!match.Success) throw new FormatException("Ожидается версия SemVer.");
        numbers = Enumerable.Range(1, 3).Select(i => int.Parse(match.Groups[i].Value)).ToArray();
        pre = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
        if (pre.Any(x => x.All(char.IsAsciiDigit) && x.Length > 1 && x[0] == '0')) throw new FormatException("Ведущий ноль в prerelease.");
    }
    public int CompareTo(VersionNumber? other)
    {
        if (other is null) return 1;
        for (var i = 0; i < 3; i++) if (numbers[i] != other.numbers[i]) return numbers[i].CompareTo(other.numbers[i]);
        if (pre.Length == 0 || other.pre.Length == 0) return pre.Length == other.pre.Length ? 0 : pre.Length == 0 ? 1 : -1;
        for (var i = 0; i < Math.Min(pre.Length, other.pre.Length); i++)
        {
            var a = pre[i]; var b = other.pre[i];
            var an = a.All(char.IsAsciiDigit); var bn = b.All(char.IsAsciiDigit);
            var c = an && bn ? a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b)
                : an != bn ? an ? -1 : 1 : string.CompareOrdinal(a, b);
            if (c != 0) return c;
        }
        return pre.Length.CompareTo(other.pre.Length);
    }
    [GeneratedRegex(@"^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$")]
    private static partial Regex Pattern();
}
