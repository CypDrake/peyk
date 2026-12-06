using System.Security.Cryptography;

namespace Peyk;

/// <summary>Kullanıcı profilinde saklanan küçük ayarlar: alıcının kodu ve gönderenin hatırladığı kodlar.</summary>
static class Config
{
    static string Dir
    {
        get
        {
            string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Peyk");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Peyk");

    /// <summary>Alıcının kalıcı eşleşme kodu; ilk çalıştırmada rastgele üretilir.</summary>
    public static string ReceiverCode()
    {
        string path = Path.Combine(Dir, "kod.txt");
        if (File.Exists(path))
        {
            string saved = File.ReadAllText(path).Trim();
            if (saved.Length > 0) return saved;
        }
        string code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        File.WriteAllText(path, code);
        return code;
    }

    /// <summary>"483 921" gibi boşluklu yazılmış kodu sadeleştirir.</summary>
    public static string NormalizeCode(string code)
    {
        code = code.Trim();
        return code.All(c => char.IsAsciiDigit(c) || c == ' ') ? code.Replace(" ", "") : code;
    }

    public static string DisplayCode(string code) =>
        code.Length == 6 && code.All(char.IsAsciiDigit) ? code[..3] + " " + code[3..] : code;

    static string SettingsPath => Path.Combine(Dir, "ayarlar.txt");

    /// <summary>ayarlar.txt içindeki "anahtar=değer" satırını okur.</summary>
    public static string? Get(string key)
    {
        if (!File.Exists(SettingsPath)) return null;
        foreach (string line in File.ReadAllLines(SettingsPath))
        {
            int eq = line.IndexOf('=');
            if (eq > 0 && line.AsSpan(0, eq).Equals(key, StringComparison.OrdinalIgnoreCase)) return line[(eq + 1)..];
        }
        return null;
    }

    /// <summary>Ayarı yazar; değer null ise satırı siler.</summary>
    public static void Set(string key, string? value)
    {
        var lines = File.Exists(SettingsPath) ? File.ReadAllLines(SettingsPath).ToList() : [];
        lines.RemoveAll(l => l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
        if (value != null) lines.Add(key + "=" + value);
        File.WriteAllLines(SettingsPath, lines);
    }

    static string CodesPath => Path.Combine(Dir, "kodlar.txt");

    public static string? SavedCode(string receiver)
    {
        if (!File.Exists(CodesPath)) return null;
        foreach (string line in File.ReadAllLines(CodesPath))
        {
            int eq = line.IndexOf('=');
            if (eq > 0 && line.AsSpan(0, eq).Equals(receiver, StringComparison.OrdinalIgnoreCase)) return line[(eq + 1)..];
        }
        return null;
    }

    public static void SaveCode(string receiver, string code)
    {
        var lines = File.Exists(CodesPath) ? File.ReadAllLines(CodesPath).ToList() : [];
        lines.RemoveAll(l => l.StartsWith(receiver + "=", StringComparison.OrdinalIgnoreCase));
        lines.Add(receiver + "=" + code);
        File.WriteAllLines(CodesPath, lines);
    }
}
