using System.Buffers;

namespace Peyk;

/// <summary>
/// Ağdan gelen göreli yolu alıcının kök klasörü altına güvenle çözer.
/// Kök dışına çıkabilecek ya da Windows'ta belirsiz davranan her parça reddedilir:
/// "..", sürücü/akış belirten ":", ters eğik çizgi, denetim karakterleri, ayrılmış aygıt adları,
/// boşluk ya da noktayla biten adlar (Windows bunları sessizce kırpar).
/// </summary>
static class PathGuard
{
    static readonly SearchValues<char> Forbidden = SearchValues.Create("<>:\"|?*\\");

    /// <param name="rootWithSeparator">Sonu ayırıcıyla biten tam kök yol.</param>
    /// <param name="relative">'/' ile ayrılmış göreli yol.</param>
    public static bool TryResolve(string rootWithSeparator, string relative, out string full)
    {
        full = "";
        if (relative.Length == 0 || relative.Length > Wire.MaxPathChars) return false;

        var rest = relative.AsSpan();
        while (true)
        {
            int slash = rest.IndexOf('/');
            if (!SegmentOk(slash < 0 ? rest : rest[..slash])) return false;
            if (slash < 0) break;
            rest = rest[(slash + 1)..];
        }

        full = string.Concat(rootWithSeparator, relative.Replace('/', '\\'));
        return true;
    }

    static bool SegmentOk(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty || s.Length > 255) return false;
        if (s is "." or "..") return false;
        if (s[^1] is ' ' or '.') return false;
        if (s.IndexOfAny(Forbidden) >= 0) return false;
        foreach (char c in s)
            if (c < 32) return false;

        int dot = s.IndexOf('.');
        var stem = (dot < 0 ? s : s[..dot]).TrimEnd(' ');
        return !IsReservedDevice(stem);
    }

    static bool IsReservedDevice(ReadOnlySpan<char> stem)
    {
        const StringComparison ic = StringComparison.OrdinalIgnoreCase;
        if (stem.Length == 3)
            return stem.Equals("CON", ic) || stem.Equals("PRN", ic) || stem.Equals("AUX", ic) || stem.Equals("NUL", ic);
        if (stem.Length == 4 && stem[3] is (>= '0' and <= '9') or '¹' or '²' or '³')
            return stem[..3].Equals("COM", ic) || stem[..3].Equals("LPT", ic);
        return false;
    }
}
