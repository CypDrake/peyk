using System.Diagnostics;
using System.Globalization;

namespace Peyk;

/// <summary>Komut satırı seçenekleri. "oto" ile başlayanlar ve --goruntu yalnızca otomatik sınama içindir.</summary>
sealed class AppOptions
{
    public int Port = Wire.DefaultPort;
    public string? Screenshot;
    public readonly List<string> AutoPaths = [];
    public string? AutoAddress, AutoCode, AutoLog, AutoRoot;
    public bool AutoSpeed, Direct, BindLoopback;
    public int AutoWaitMs = 1200;

    /// <summary>
    /// Tanıtım görüntüsü kipi: bilgisayar adı, ağlar, kod ve klasör yerine örnek değerler gösterilir, listeye örnek
    /// satırlar konur ve --goruntu pencereyi Windows'un çizdiği başlık çubuğuyla kaydeder. Ayarlara dokunulmaz.
    /// </summary>
    public bool Showcase;

    /// <summary>Sınama için yazı boyutu (punto): Windows'un "metin boyutu" ayarını taklit eder (yazı büyür, düzen büyümez).</summary>
    public float? AutoFontSize;

    /// <summary>Sınama için ekran ölçeği (1,25 = %125): yüksek çözünürlüklü ekrandaki gibi hem yazı hem düzen bu oranda büyütülür.</summary>
    public float AutoScale = 1f;

    public bool Automated => Screenshot != null || AutoLog != null || AutoPaths.Count > 0 || AutoSpeed;

    /// <summary>--dil ile verilen arayüz dili; verilmediyse null (ayardaki ya da Windows'un dili kullanılır).</summary>
    public string? Language;

    public static AppOptions Parse(string[] args)
    {
        var o = new AppOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length
                ? args[++i]
                : throw new ArgumentException(Lang.T($"{args[i]} için değer eksik.", $"Missing value for {args[i]}."));
            switch (args[i])
            {
                case "--port": o.Port = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--dil": o.Language = Next(); break; // "tr" ya da "en": yalnızca bu açılış için, ayara yazılmaz
                case "--goruntu": o.Screenshot = Next(); break;
                case "--oto-gonder": o.AutoPaths.Add(Next()); break;
                case "--oto-adres": o.AutoAddress = Next(); break;
                case "--oto-kod": o.AutoCode = Next(); break;
                case "--oto-gunluk": o.AutoLog = Next(); break;
                case "--oto-hiz": o.AutoSpeed = true; break;
                case "--oto-bekle": o.AutoWaitMs = int.Parse(Next(), CultureInfo.InvariantCulture) * 1000; break;
                case "--oto-klasor": o.AutoRoot = Next(); break;
                case "--oto-yerel": o.BindLoopback = true; break; // yalnızca 127.0.0.1'i dinle; güvenlik duvarı sorusu çıkmaz
                case "--oto-yazi": o.AutoFontSize = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--oto-olcek": o.AutoScale = Math.Clamp(float.Parse(Next(), CultureInfo.InvariantCulture), 1f, 3f); break;
                case "--oto-vitrin": o.Showcase = true; break;
                case "--dogrudan": o.Direct = true; break;
                default:
                    // Exe'nin üstüne sürüklenen dosya ve klasörler listeye eklenir.
                    if (File.Exists(args[i]) || Directory.Exists(args[i])) o.DroppedPaths.Add(args[i]);
                    break;
            }
        }
        return o;
    }

    public readonly List<string> DroppedPaths = [];
}

static class AppIcon
{
    /// <summary>
    /// Uygulama simgesi. Pencerelere ayrıca atanır: hızlı kipte süreç dotnet.exe olduğu için başlıkta ve
    /// görev çubuğunda exe'nin kendi simgesi görünmez.
    /// </summary>
    public static Icon? Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("peyk.ico");
        return stream == null ? null : new Icon(stream);
    }
}

static class Program
{
    /// <summary>Uygulama dotnet.exe içinde mi çalışıyor.</summary>
    public static bool HostedByDotnet =>
        string.Equals(Path.GetFileName(Environment.ProcessPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase);

    [STAThread]
    static int Main(string[] args)
    {
        // Dil sırası: komut satırı (--dil), sonra kayıtlı ayar, yoksa Windows'un görüntüleme dili.
        Lang.Set(Config.Get("dil"));
        AppOptions options;
        try
        {
            options = AppOptions.Parse(args);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            MessageBox.Show(ex.Message, "Peyk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 64;
        }
        Lang.Set(options.Language);

        if (!options.Direct && !HostedByDotnet && RelaunchUnderDotnet(args)) return 0;

        CultureInfo.DefaultThreadCurrentCulture = Fmt.Culture;
        CultureInfo.CurrentCulture = Fmt.Culture;
        ApplicationConfiguration.Initialize();
        if (options.AutoFontSize != null || options.AutoScale != 1f)
            Application.SetDefaultFont(new Font("Segoe UI", options.AutoFontSize ?? 9.75f * options.AutoScale));

        using var single = new Mutex(true, $"Peyk.Uygulama.{options.Port}", out bool first);
        if (!first)
        {
            MessageBox.Show(Lang.T("Peyk zaten açık.", "Peyk is already open."), "Peyk", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        using var form = new MainForm(options);
        Application.Run(form);
        return form.ExitCode;
    }

    /// <summary>
    /// Yanında "hizli" klasörü ve bilgisayarda .NET 10 Desktop Runtime varsa uygulamayı dotnet.exe içinde yeniden başlatır.
    /// Ölçümlerde, kullanıcı klasörlerine çok sayıda küçük dosya yazarken dotnet.exe içinde çalışan kod
    /// aynı exe'ye göre yaklaşık üç kat hızlıydı (büyük olasılıkla Windows Defender'ın tanımadığı programlara
    /// uyguladığı ek denetim yüzünden). Koşullar yoksa uygulama olduğu gibi çalışır.
    /// </summary>
    static bool RelaunchUnderDotnet(string[] args)
    {
        try
        {
            string dll = Path.Combine(AppContext.BaseDirectory, "hizli", "Peyk.dll");
            string dotnetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
            string dotnet = Path.Combine(dotnetDir, "dotnet.exe");
            string desktop = Path.Combine(dotnetDir, "shared", "Microsoft.WindowsDesktop.App");
            if (!File.Exists(dll) || !File.Exists(dotnet) || !Directory.Exists(desktop)) return false;
            if (!Directory.EnumerateDirectories(desktop, "10.*").Any()) return false;

            var start = new ProcessStartInfo(dotnet) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory };
            start.ArgumentList.Add(dll);
            foreach (string a in args) start.ArgumentList.Add(a);
            using var process = Process.Start(start);
            return process != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
