using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Peyk;

sealed class Args
{
    // Seçeneklerin İngilizce adları; denetimden önce Türkçe asıl ada çevrilir, kodun geri kalanı yalnızca asıl adı bilir.
    static readonly Dictionary<string, string> EnglishNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["code"] = "kod", ["address"] = "adres", ["connections"] = "baglanti", ["seconds"] = "sure", ["self"] = "kendim",
    };

    public readonly List<string> Positional = [];
    readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);

    // Asıl ad -> kullanıcının yazdığı ad; hata iletisi seçeneği kullanıcının yazdığı biçimde anar.
    readonly Dictionary<string, string> _typed = new(StringComparer.OrdinalIgnoreCase);

    public Args(ReadOnlySpan<string> args, params string[] allowed)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--") || args[i].Length == 2)
            {
                Positional.Add(args[i]);
                continue;
            }
            string name = args[i][2..];
            string key = EnglishNames.GetValueOrDefault(name, name);
            if (!allowed.Contains(key, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException(Lang.T($"Bilinmeyen seçenek: --{name}", $"Unknown option: --{name}"));
            if (i + 1 >= args.Length) throw new ArgumentException(Lang.T($"--{name} için değer eksik.", $"Missing value for --{name}."));
            _options[key] = args[++i];
            _typed[key] = name;
        }
    }

    public string? Get(string name) => _options.GetValueOrDefault(name);

    public int Int(string name, int fallback, int min, int max)
    {
        if (Get(name) is not { } text) return fallback;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            throw new ArgumentException(Lang.T(
                $"--{_typed[name]} {min} ile {max} arasında bir sayı olmalı.",
                $"--{_typed[name]} must be a number between {min} and {max}."));
        return value;
    }
}

static class Program
{
    static bool CanPrompt => !Console.IsInputRedirected;

    static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
        }
        // Dil: önce kayıtlı seçim, sonra komuttan önce verilen genel seçenek (--dil tr|en); ikisi de yoksa Windows'un dili.
        Lang.Set(Config.Get("dil"));
        bool languageGiven = args.Length > 0 && args[0].Equals("--dil", StringComparison.OrdinalIgnoreCase);
        string? language = languageGiven && args.Length > 1 ? args[1].Trim().ToLowerInvariant() : null;
        if (languageGiven)
        {
            Lang.Set(language);
            args = args[Math.Min(2, args.Length)..];
        }
        CultureInfo.DefaultThreadCurrentCulture = Fmt.Culture;
        CultureInfo.CurrentCulture = Fmt.Culture;
        if (languageGiven && language is not ("tr" or "en"))
        {
            Console.WriteLine(Lang.T("--dil tr ya da en olmalı.", "--dil must be tr or en."));
            return 64;
        }

        try
        {
            if (args.Length == 0) return Menu();
            switch (args[0].ToLowerInvariant())
            {
                case "al" or "receive":
                    return Receive(args.AsSpan(1));
                case "gonder" or "gönder" or "send":
                    return Send(args.AsSpan(1));
                case "bul" or "find":
                    return Find(args.AsSpan(1));
                case "hiz" or "hız" or "speed":
                    return Speed(args.AsSpan(1));
                case "ag" or "ağ" or "net":
                    return NetworkCommand(args.AsSpan(1));
                case "oztest" or "selftest":
                    return SelfTest.Run();
                case "olc" or "bench":
                    return Bench.Run(args.AsSpan(1));
                case "yardim" or "yardım" or "help" or "-h" or "--help" or "/?":
                    Usage();
                    return 0;
                default:
                    // Klasör ya da dosya exe'nin üstüne sürüklendiğinde yollar doğrudan argüman olarak gelir.
                    if (File.Exists(args[0]) || Directory.Exists(args[0]))
                    {
                        int code = Send(args);
                        Pause();
                        return code;
                    }
                    Usage();
                    return 64;
            }
        }
        catch (ArgumentException ex)
        {
            Console.WriteLine(ex.Message);
            return 64;
        }
    }

    static void Usage()
    {
        Console.WriteLine(Lang.T(
            """
            PEYK (konsol) - yerel ağda hızlı dosya ve klasör aktarımı

            Alıcı bilgisayarda:
              peyk-konsol al [klasör] [--kod KOD] [--port N] [--adres IP]
                  Gelenler varsayılan olarak İndirilenler\Peyk klasörüne yazılır.

            Gönderen bilgisayarda:
              peyk-konsol gonder <dosya ya da klasör>... [--adres IP] [--kod KOD] [--port N] [--baglanti N]
                  --adres verilmezse alıcı ağda otomatik aranır.

            Diğer:
              peyk-konsol bul                      Ağdaki alıcıları listeler.
              peyk-konsol hiz --adres IP [--kod K] Hattın hızını dosya yazmadan ölçer.
              peyk-konsol ag                       Seçilebilir ağları ve Wi-Fi durumunu gösterir.
              peyk-konsol ag gec <profil>          Wi-Fi'ı kayıtlı bir ağa geçirir.

            Dil: komuttan önce --dil tr ya da --dil en yazılır (ör. peyk-konsol --dil en help).
            Aynı gönderim yeniden çalıştırılırsa alıcıda zaten bulunan dosyalar atlanır.
            Veri şifrelenmez; yalnızca güvendiğin yerel ağda kullan.
            """,
            """
            PEYK (console) - fast file and folder transfer on the local network

            On the receiving computer:
              peyk-konsol receive [folder] [--code CODE] [--port N] [--address IP]
                  Incoming files are saved to the Downloads\Peyk folder by default.

            On the sending computer:
              peyk-konsol send <file or folder>... [--address IP] [--code CODE] [--port N] [--connections N]
                  Without --address, the receiver is found on the network automatically.

            Other:
              peyk-konsol find                           Lists the receivers on the network.
              peyk-konsol speed --address IP [--code C]  Measures the line speed without writing files.
              peyk-konsol net                            Shows the selectable networks and the Wi-Fi status.
              peyk-konsol net switch <profile>           Switches Wi-Fi to a saved network.

            Language: put --dil en or --dil tr before the command (e.g. peyk-konsol --dil tr yardim).
            If the same send is run again, files already on the receiver are skipped.
            Data is not encrypted; use it only on a local network you trust.
            """));
    }

    static int Menu()
    {
        Console.WriteLine(Lang.T("PEYK - yerel ağda hızlı dosya aktarımı", "PEYK - fast file transfer on the local network"));
        Console.WriteLine();
        Console.WriteLine(Lang.T("  1) Dosya AL      (bu bilgisayar alıcı olur)", "  1) RECEIVE files (this computer becomes the receiver)"));
        Console.WriteLine(Lang.T("  2) Dosya GÖNDER", "  2) SEND files"));
        Console.WriteLine();
        string choice = Ask(Lang.T("Seçim (1/2): ", "Choice (1/2): "));
        if (choice == "1") return Receive([]);
        if (choice != "2") return 64;

        string path = Ask(Lang.T("Gönderilecek klasör ya da dosya (pencereye sürükleyebilirsin): ", "Folder or file to send (you can drag it into this window): ")).Trim('"');
        if (path.Length == 0) return 64;
        int code = Send([path]);
        Pause();
        return code;
    }

    static int Receive(ReadOnlySpan<string> raw)
    {
        var args = new Args(raw, "kod", "port", "adres");
        string root = args.Positional.FirstOrDefault() ?? Config.DefaultRoot;
        int port = args.Int("port", Wire.DefaultPort, 1, 65535);
        string code = args.Get("kod") is { } given ? Config.NormalizeCode(given) : Config.ReceiverCode();
        if (code.Length == 0) throw new ArgumentException(Lang.T("--kod boş olamaz.", "--code cannot be empty."));
        IPAddress bind = IPAddress.Any;
        if (args.Get("adres") is { } address && !IPAddress.TryParse(address, out bind!))
            throw new ArgumentException(Lang.T($"Geçersiz adres: {address}", $"Invalid address: {address}"));

        using var host = new ReceiverHost(root, code, port);
        host.SessionStarted += s =>
        {
            Console.WriteLine(Lang.T($"{s.Remote} gönderiyor...", $"{s.Remote} is sending..."));
            s.Tag = new ConsoleProgress(s.Stats, showTotals: false);
        };
        host.SessionEnded += s =>
        {
            (s.Tag as IDisposable)?.Dispose();
            if (s.IsSpeedTest && s.Stats.FilesDone == 0) Console.WriteLine(Lang.T("Hız testi tamamlandı.", "Speed test finished."));
            else Report.Receiver(s).ForEach(Console.WriteLine);
            Console.WriteLine();
        };
        host.BadCodeAttempt += remote => Console.WriteLine(Lang.T($"Yanlış kod denemesi: {remote}", $"Wrong code attempt: {remote}"));

        try
        {
            host.Start(bind);
        }
        catch (SocketException ex)
        {
            Console.WriteLine(Lang.T($"{port} numaralı port açılamadı: {ex.Message}", $"Could not open port {port}: {ex.Message}"));
            return 1;
        }

        Console.WriteLine(Lang.T("Peyk alıcı hazır.", "Peyk receiver is ready."));
        Console.WriteLine(Lang.T($"  Kayıt klasörü : {host.Root}", $"  Save folder   : {host.Root}"));
        Console.WriteLine(Lang.T($"  Kod           : {Config.DisplayCode(code)}", $"  Code          : {Config.DisplayCode(code)}"));
        string label = Lang.T("  Adresler      : ", "  Addresses     : ");
        foreach (var (ni, ua) in Discovery.LocalAddresses())
        {
            if (!bind.Equals(IPAddress.Any) && !bind.Equals(ua.Address)) continue;
            Console.WriteLine($"{label}{ua.Address} ({ni.Name}, {ni.Speed / 1_000_000} Mbps)");
            label = "                  ";
        }
        if (!host.Discoverable)
            Console.WriteLine(Lang.T(
                "Not: otomatik bulunma kapalı (UDP portu kullanımda); gönderen adresi elle girmeli.",
                "Note: automatic discovery is off (the UDP port is in use); the sender must enter the address by hand."));
        Console.WriteLine(Lang.T("Çıkmak için Ctrl+C.", "Press Ctrl+C to quit."));
        Console.WriteLine();
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    /// <summary>Alıcıyı ve kodu belirler: --adres/--kod verilmişse onları, yoksa ağda arama ve kayıtlı kodu kullanır.</summary>
    static bool ResolveTarget(Args args, out string host, out int port, out string receiver, out string? code, out IPAddress? local)
    {
        port = args.Int("port", Wire.DefaultPort, 1, 65535);
        local = null;
        if (args.Get("adres") is { } given)
        {
            host = receiver = given;
        }
        else
        {
            Console.WriteLine(Lang.T("Alıcı aranıyor...", "Looking for the receiver..."));
            var pick = Choose(Discovery.Find(port));
            if (pick != null)
            {
                host = pick.Address.ToString();
                port = pick.Port;
                receiver = pick.Name;
                local = pick.LocalAddress;
                Console.WriteLine(Lang.T(
                    $"Alıcı: {pick.Name} ({host}) | hat {pick.Mbps} Mbps | {pick.LocalInterface} üzerinden",
                    $"Receiver: {pick.Name} ({host}) | line {pick.Mbps} Mbps | via {pick.LocalInterface}"));
            }
            else
            {
                Console.WriteLine(Lang.T(
                    "Alıcı bulunamadı. Karşı bilgisayarda Peyk açık ve aynı ağda mı?",
                    "No receiver found. Is Peyk open on the other computer, and is it on the same network?"));
                host = CanPrompt
                    ? Ask(Lang.T("Alıcının adresi (ör. 192.168.1.25), vazgeçmek için boş bırak: ", "Receiver's address (e.g. 192.168.1.25), leave empty to cancel: "))
                    : "";
                receiver = host;
                if (host.Length == 0)
                {
                    code = null;
                    return false;
                }
            }
        }
        code = args.Get("kod") is { } k ? Config.NormalizeCode(k) : Config.SavedCode(receiver);
        return true;
    }

    static string? PromptCode()
    {
        if (!CanPrompt)
        {
            Console.WriteLine(Lang.T("Kod gerekli: --kod ile ver.", "A code is needed: give it with --code."));
            return null;
        }
        string code = Config.NormalizeCode(Ask(Lang.T("Alıcının ekranındaki kod: ", "Code on the receiver's screen: ")));
        return code.Length == 0 ? null : code;
    }

    static int Send(ReadOnlySpan<string> raw)
    {
        var args = new Args(raw, "kod", "port", "adres", "baglanti");
        if (args.Positional.Count == 0) throw new ArgumentException(Lang.T("Gönderilecek dosya ya da klasörü belirt.", "Specify the file or folder to send."));
        foreach (string path in args.Positional)
            if (!File.Exists(path) && !Directory.Exists(path))
                throw new ArgumentException(Lang.T($"Bulunamadı: {path}", $"Not found: {path}"));
        int connections = args.Int("baglanti", 8, 1, 32);

        if (!ResolveTarget(args, out string host, out int port, out string receiver, out string? code, out IPAddress? local)) return 68;

        for (int attempt = 1; ; attempt++)
        {
            code ??= PromptCode();
            if (code == null) return 77;

            var stats = new Stats();
            SendOutcome outcome;
            using (new ConsoleProgress(stats, showTotals: true))
                outcome = Sender.Run(new SendJob { Host = host, Port = port, Code = code, Paths = args.Positional, Connections = connections, LocalAddress = local }, stats);

            switch (outcome.Result)
            {
                case SendResult.BadCode:
                    Console.WriteLine(Lang.T("Kod yanlış.", "Wrong code."));
                    code = null;
                    if (attempt >= 3 || !CanPrompt) return 77;
                    continue;
                case SendResult.ConnectFailed:
                    Console.WriteLine(outcome.Failure);
                    return 1;
                default:
                    Report.Sender(stats, outcome).ForEach(Console.WriteLine);
                    Config.SaveCode(receiver, code);
                    return outcome.Result == SendResult.Ok ? 0 : 2;
            }
        }
    }

    static int Speed(ReadOnlySpan<string> raw)
    {
        var args = new Args(raw, "kod", "port", "adres", "baglanti", "sure");
        int seconds = args.Int("sure", 4, 1, 60);
        int connections = args.Int("baglanti", 4, 1, 32);
        if (!ResolveTarget(args, out string host, out int port, out string receiver, out string? code, out IPAddress? local)) return 68;
        code ??= PromptCode();
        if (code == null) return 77;

        try
        {
            var result = Sender.SpeedTest(new SendJob { Host = host, Port = port, Code = code, Connections = connections, LocalAddress = local }, seconds);
            string rate = result.MegabytesPerSecond.ToString("N1", Fmt.Culture), mbps = (result.MegabytesPerSecond * 8).ToString("N0", Fmt.Culture);
            string took = result.Seconds.ToString("N1", Fmt.Culture);
            Console.WriteLine(Lang.T(
                $"Hat hızı: {rate} MB/sn ({mbps} Mbps) | {Fmt.Bytes(result.Bytes)} / {took} sn | {result.Links} bağlantı",
                $"Line speed: {rate} MB/s ({mbps} Mbps) | {Fmt.Bytes(result.Bytes)} / {took} s | {result.Links} {(result.Links == 1 ? "connection" : "connections")}"));
            Config.SaveCode(receiver, code);
            return 0;
        }
        catch (BadCodeException)
        {
            Console.WriteLine(Lang.T("Kod yanlış.", "Wrong code."));
            return 77;
        }
        catch (Exception ex) when (Sender.IsNetwork(ex))
        {
            Console.WriteLine(Lang.T($"Alıcıya bağlanılamadı: {ex.Message}", $"Could not connect to the receiver: {ex.Message}"));
            return 1;
        }
    }

    static int Find(ReadOnlySpan<string> raw)
    {
        var args = new Args(raw, "port", "kendim");
        var found = Discovery.Find(args.Int("port", Wire.DefaultPort, 1, 65535), includeSelf: args.Get("kendim") != null);
        if (found.Count == 0)
        {
            Console.WriteLine(Lang.T("Alıcı bulunamadı.", "No receiver found."));
            return 68;
        }
        foreach (var f in found)
            Console.WriteLine(Lang.T(
                $"{f.Name}  {f.Address}:{f.Port}  hat {f.Mbps} Mbps  ({f.LocalInterface} üzerinden)",
                $"{f.Name}  {f.Address}:{f.Port}  line {f.Mbps} Mbps  (via {f.LocalInterface})"));
        return 0;
    }

    static int NetworkCommand(ReadOnlySpan<string> raw)
    {
        if (raw.Length == 0)
        {
            Console.WriteLine(Lang.T("Seçilebilir ağlar:", "Selectable networks:"));
            foreach (var option in Networks.List())
                Console.WriteLine($"  [{option.Key}]  {option.Label}");
            Console.WriteLine(Lang.T("Wi-Fi kartları:", "Wi-Fi adapters:"));
            var cards = Wifi.Interfaces();
            if (cards.Count == 0) Console.WriteLine(Lang.T("  (yok)", "  (none)"));
            foreach (var card in cards)
            {
                string state = !card.Connected
                    ? Lang.T("bağlı değil", "not connected")
                    : Lang.T(
                        $"bağlı -> {card.Profile} (SSID {card.Ssid}, sinyal %{card.Signal})",
                        $"connected -> {card.Profile} (SSID {card.Ssid}, signal {card.Signal}%)");
                Console.WriteLine($"  {card.Description}: " + state);
                string saved = string.Join(", ", Wifi.Profiles(card.Id));
                Console.WriteLine(Lang.T($"    kayıtlı ağlar: {saved}", $"    saved networks: {saved}"));
            }
            return 0;
        }

        if (raw.Length == 2 && raw[0] is "gec" or "geç" or "switch")
        {
            try
            {
                var (local, switched) = Networks.Ensure("wifi:" + raw[1], Console.WriteLine, CancellationToken.None);
                Console.WriteLine(switched == null
                    ? Lang.T($"Zaten bu ağdasın ({local}).", $"You are already on this network ({local}).")
                    : Lang.T(
                        $"Geçildi. Önceki ağ: {switched.PreviousProfile ?? "(yoktu)"}",
                        $"Switched. Previous network: {switched.PreviousProfile ?? "(none)"}"));
                return 0;
            }
            catch (IOException ex)
            {
                Console.WriteLine(ex.Message);
                return 1;
            }
        }

        // Geliştirme sınaması: denetimleri atlayıp Windows'a doğrudan bağlanma isteği gönderir ve yanıtını yazar.
        if (raw.Length == 2 && raw[0] is "dene" or "try")
        {
            var card = Wifi.Interfaces().FirstOrDefault();
            if (card == null)
            {
                Console.WriteLine(Lang.T("Wi-Fi kartı yok.", "No Wi-Fi adapter."));
                return 1;
            }
            try
            {
                // Bağlanma isteği bir kez gönderilmeli; iki dildeki metin aynı sonucu kullanır.
                var connected = Wifi.ConnectAndWait(card.Id, raw[1], TimeSpan.FromSeconds(4), CancellationToken.None);
                Console.WriteLine(Lang.T($"Bağlandı: {connected}", $"Connected: {connected}"));
                return 0;
            }
            catch (IOException ex)
            {
                Console.WriteLine(ex.Message);
                return 1;
            }
        }

        throw new ArgumentException(Lang.T(
            "Kullanım: peyk-konsol ag  |  peyk-konsol ag gec <profil>",
            "Usage: peyk-konsol net  |  peyk-konsol net switch <profile>"));
    }

    /// <summary>Tek bir bilgisayar bulunduysa en hızlı yolunu seçer; birden fazlaysa sorar.</summary>
    static Found? Choose(List<Found> found)
    {
        if (found.Count == 0) return null;
        if (found.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1) return found[0];
        if (!CanPrompt)
        {
            Console.WriteLine(Lang.T("Birden fazla alıcı var; --adres ile seç:", "More than one receiver found; choose one with --address:"));
            foreach (var f in found) Console.WriteLine($"  {f.Name}  {f.Address}");
            return null;
        }
        for (int i = 0; i < found.Count; i++)
            Console.WriteLine(Lang.T(
                $"  {i + 1}) {found[i].Name}  {found[i].Address}  hat {found[i].Mbps} Mbps",
                $"  {i + 1}) {found[i].Name}  {found[i].Address}  line {found[i].Mbps} Mbps"));
        string answer = Ask(Lang.T($"Hangisi (1-{found.Count}) [1]: ", $"Which one (1-{found.Count}) [1]: "));
        if (answer.Length == 0) return found[0];
        return int.TryParse(answer, out int n) && n >= 1 && n <= found.Count ? found[n - 1] : null;
    }

    static string Ask(string prompt)
    {
        Console.Write(prompt);
        return (Console.ReadLine() ?? "").Trim();
    }

    static void Pause()
    {
        if (!CanPrompt) return;
        Console.WriteLine();
        Console.Write(Lang.T("Kapatmak için Enter'a bas.", "Press Enter to close."));
        Console.ReadLine();
    }
}

/// <summary>Yol denetiminin kök dışına çıkışı engellediğini doğrulayan küçük iç sınama (peyk-konsol oztest).</summary>
static class SelfTest
{
    public static int Run()
    {
        const string root = @"C:\kok\";
        (string Path, bool Ok)[] cases =
        [
            ("a.txt", true), ("klasör/alt/dosya.bin", true), ("a b/c d.txt", true), (".gizli", true), ("a..b/c", true),
            ("console", true), ("nulls.txt", true), ("com10", true),
            ("", false), ("/a", false), ("a/", false), ("a//b", false), ("../a", false), ("a/../b", false), ("a/./b", false),
            ("..", false), ("C:/Windows/x", false), ("a:b", false), ("a\\b", false), ("\\\\sunucu\\pay\\x", false),
            ("a/b ", false), ("a/b.", false), ("nul", false), ("a/CON.txt", false), ("com1", false), ("a/lpt9.log", false),
            ("COM0", false), ("a\u0001b", false), ("a/b?", false), ("a*b", false), (new string('x', 256), false),
        ];

        int failed = 0;
        foreach (var (path, ok) in cases)
        {
            bool got = PathGuard.TryResolve(root, path, out string full);
            bool inside = !got || (Path.GetFullPath(full) == full && full.StartsWith(root, StringComparison.Ordinal));
            if (got == ok && inside) continue;
            failed++;
            Console.WriteLine(Lang.T(
                $"BAŞARISIZ: \"{path}\" beklenen={ok} sonuç={got} yol={full}",
                $"FAILED: \"{path}\" expected={ok} result={got} path={full}"));
        }
        Console.WriteLine(failed == 0
            ? Lang.T($"Yol denetimi: {cases.Length} durumun tümü geçti.", $"Path check: all {cases.Length} cases passed.")
            : Lang.T($"Yol denetimi: {failed} hata.", $"Path check: {failed} of {cases.Length} cases failed."));

        failed += Check(Lang.T("Yarım kalan bağlantının yerine geçme", "Taking over from an unfinished connection"), StaleSession);
        failed += Check(Lang.T("Alıcı adresi seçimi", "Choosing the receiver's address"), AddressChoice);
        failed += Check(Lang.T("Bağlanırken durdurma", "Stopping while connecting"), StopWhileConnecting);
        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// Durdurma, bağlantı kurulmadan önce de hemen etkili olmalı: hem yanıt vermeyen adrese bağlanırken
    /// hem de bağlantıyı kabul edip el sıkışmaya yanıt vermeyen bir karşı tarafta.
    /// </summary>
    static string? StopWhileConnecting()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        int silentPort = ((IPEndPoint)silent.LocalEndpoint).Port;

        // 10.255.255.1: özel adres aralığında, yanıt vermeyen bir adres; bağlantı isteği zaman aşımına kadar bekler.
        (string Name, string Host, int Port)[] cases =
        [
            (Lang.T("yanıt vermeyen adres", "address that does not answer"), "10.255.255.1", Wire.DefaultPort),
            (Lang.T("susan karşı taraf", "other side that stays silent"), "127.0.0.1", silentPort),
        ];
        foreach (var (name, host, port) in cases)
        {
            using var cts = new CancellationTokenSource(400);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var outcome = Sender.Run(new SendJob { Host = host, Port = port, Code = "1", Paths = [] }, new Stats(), cts.Token);
            if (outcome.Result != SendResult.Cancelled)
                return Lang.T($"{name}: sonuç {outcome.Result} ({outcome.Failure})", $"{name}: result {outcome.Result} ({outcome.Failure})");
            long took = clock.ElapsedMilliseconds;
            if (took > 2500) return Lang.T($"{name}: durdurma {took} ms sürdü", $"{name}: stopping took {took} ms");
        }
        return null;
    }

    /// <summary>Alıcı aynı ağda birden fazla adres bildirdiğinde doğru olanın seçildiğini doğrular.</summary>
    static string? AddressChoice()
    {
        static IPAddress Ip(string text) => IPAddress.Parse(text);
        var mask = Ip("255.255.255.0");
        (string Name, string Want, IPAddress Got)[] cases =
        [
            // Yaşanan durum: alıcı aynı ağa kablo + Wi-Fi ile bağlı, yanıt Wi-Fi adresinden geldi, gönderen de kablosuz.
            (Lang.T("kablo + Wi-Fi, gönderen kablosuz", "wired + Wi-Fi, sender on Wi-Fi"), "192.168.0.60",
                Discovery.Pick(Ip("192.168.0.30"), 2402, "192.168.0.30/2402/w,192.168.0.60/1000/e", Ip("192.168.0.40"), mask, 2402, true).Address),
            (Lang.T("eski sürüm alıcı (liste yok)", "older receiver version (no list)"), "192.168.0.30",
                Discovery.Pick(Ip("192.168.0.30"), 2402, null, Ip("192.168.0.40"), mask, 2402, true).Address),
            (Lang.T("yavaş kablo, hızlı Wi-Fi, gönderen kablolu", "slow wired link, fast Wi-Fi, sender wired"), "192.168.0.20",
                Discovery.Pick(Ip("192.168.0.10"), 100, "192.168.0.10/100/e,192.168.0.20/1200/w", Ip("192.168.0.5"), mask, 1000, false).Address),
            (Lang.T("başka alt ağdaki adres yok sayılır", "an address on another subnet is ignored"), "192.168.0.30",
                Discovery.Pick(Ip("192.168.0.30"), 866, "10.0.0.5/10000/e", Ip("192.168.0.40"), mask, 866, true).Address),
            (Lang.T("bozuk liste yok sayılır", "a broken list is ignored"), "192.168.0.30",
                Discovery.Pick(Ip("192.168.0.30"), 866, "abc,1.2.3/x/e,,192.168.0.9/-5/e", Ip("192.168.0.40"), mask, 866, true).Address),
        ];
        foreach (var (name, want, got) in cases)
            if (got.ToString() != want)
                return Lang.T($"{name}: beklenen {want}, seçilen {got}", $"{name}: expected {want}, chosen {got}");
        return null;
    }

    static int Check(string name, Func<string?> test)
    {
        string? problem;
        try
        {
            problem = test();
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
        {
            problem = ex.GetType().Name + ": " + ex.Message;
        }
        Console.WriteLine(problem == null
            ? Lang.T($"{name}: geçti.", $"{name}: passed.")
            : Lang.T($"{name}: BAŞARISIZ - {problem}", $"{name}: FAILED - {problem}"));
        return problem == null ? 0 : 1;
    }

    /// <summary>
    /// Gerçekte yaşanan durum: gönderenin Wi-Fi'ı aktarım ortasında kopar, alıcı bunu hemen fark etmez ve
    /// yarım dosyayı açık tutar; gönderen aynı dosyayı yeniden yollar. Yeni gönderim dosyayı eksiksiz yazabilmeli,
    /// eski bağlantı sonradan kapanınca da dosya yerinde kalmalı.
    /// </summary>
    static string? StaleSession()
    {
        const string code = "123456";
        string dir = Path.Combine(Path.GetTempPath(), "peyk-oztest-" + Guid.NewGuid().ToString("N")[..8]);
        string source = Path.Combine(dir, "kaynak"), target = Path.Combine(dir, "hedef");
        Directory.CreateDirectory(source);
        string file = Path.Combine(source, "buyuk.bin"), written = Path.Combine(target, "buyuk.bin");
        byte[] content = new byte[24 << 20];
        Random.Shared.NextBytes(content);
        File.WriteAllBytes(file, content);

        int port;
        using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            port = ((IPEndPoint)probe.LocalEndPoint!).Port;
        }

        using var host = new ReceiverHost(target, code, port);
        host.Start(IPAddress.Loopback);
        using var stale = new TcpClient();
        try
        {
            // 1) Yarım kalan gönderen: el sıkışır, dosyanın ilk 1 MB'ını yollar ve bağlantıyı kapatmadan susar.
            stale.Connect(IPAddress.Loopback, port);
            var s = stale.GetStream();
            var session = Guid.NewGuid();
            s.Write(Wire.Magic);
            s.WriteByte(Wire.Version);
            s.Write(session.ToByteArray());
            var nonce = new byte[16];
            s.ReadExactly(nonce);
            s.Write(Wire.Proof(code, nonce, session));
            if (Wire.ReadU8(s) != Wire.AuthOk) return Lang.T("el sıkışma reddedildi", "the handshake was rejected");

            byte[] name = Encoding.UTF8.GetBytes("buyuk.bin");
            s.WriteByte(Wire.MsgBatch);
            Wire.WriteI32(s, 1);
            Wire.WriteU16(s, name.Length);
            s.Write(name);
            Wire.WriteI64(s, content.Length);
            Wire.WriteI64(s, File.GetLastWriteTimeUtc(file).Ticks);
            if (Wire.ReadU8(s) != Wire.Send) return Lang.T("alıcı dosyayı istemedi", "the receiver did not ask for the file");
            s.WriteByte(1);
            Wire.WriteI32(s, 1 << 20);
            s.Write(content, 0, 1 << 20);
            s.Flush();
            for (int i = 0; i < 100 && !File.Exists(written); i++) Thread.Sleep(50);
            if (!File.Exists(written)) return Lang.T("alıcı yarım dosyayı oluşturmadı", "the receiver did not create the unfinished file");

            // 2) Aynı dosyanın yeniden gönderimi.
            var stats = new Stats();
            var outcome = Sender.Run(new SendJob { Host = "127.0.0.1", Port = port, Code = code, Paths = [file], Connections = 2 }, stats);
            if (outcome.Result != SendResult.Ok)
                return Lang.T(
                    $"yeniden gönderim sonucu {outcome.Result}, alıcının yazamadığı dosya: {outcome.RemoteErrors}",
                    $"result of sending again: {outcome.Result}, files the receiver could not write: {outcome.RemoteErrors}");
            if (outcome.RemoteFiles != 1 || outcome.RemoteBytes != content.Length || outcome.Unwritten(stats) != 0)
                return Lang.T(
                    $"alıcının sayımı yanlış: {outcome.RemoteFiles} dosya, {outcome.RemoteBytes} bayt",
                    $"the receiver's count is wrong: {Fmt.Files(outcome.RemoteFiles)}, {outcome.RemoteBytes} bytes");
            if (!File.Exists(written)) return Lang.T("gönderim başarılı göründü ama dosya yok", "the send looked successful but the file is missing");

            // 3) Eski bağlantı sonradan kapanır; yeni yazılan dosyaya dokunmamalı.
            stale.Close();
            Thread.Sleep(700);
            if (!File.Exists(written)) return Lang.T("eski bağlantı kapanınca yeni dosya silindi", "the new file was deleted when the old connection closed");
            if (!File.ReadAllBytes(written).AsSpan().SequenceEqual(content))
                return Lang.T("dosya içeriği kaynakla aynı değil", "the file content is not the same as the source");
            return null;
        }
        finally
        {
            stale.Dispose();
            host.Dispose();
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
