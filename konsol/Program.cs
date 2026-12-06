using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Peyk;

sealed class Args
{
    public readonly List<string> Positional = [];
    readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);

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
            if (!allowed.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException($"Bilinmeyen seçenek: --{name}");
            if (i + 1 >= args.Length) throw new ArgumentException($"--{name} için değer eksik.");
            _options[name] = args[++i];
        }
    }

    public string? Get(string name) => _options.GetValueOrDefault(name);

    public int Int(string name, int fallback, int min, int max)
    {
        if (Get(name) is not { } text) return fallback;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            throw new ArgumentException($"--{name} {min} ile {max} arasında bir sayı olmalı.");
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
        CultureInfo.DefaultThreadCurrentCulture = Fmt.Tr;
        CultureInfo.CurrentCulture = Fmt.Tr;

        try
        {
            if (args.Length == 0) return Menu();
            switch (args[0].ToLowerInvariant())
            {
                case "al":
                    return Receive(args.AsSpan(1));
                case "gonder" or "gönder":
                    return Send(args.AsSpan(1));
                case "bul":
                    return Find(args.AsSpan(1));
                case "hiz" or "hız":
                    return Speed(args.AsSpan(1));
                case "ag" or "ağ":
                    return NetworkCommand(args.AsSpan(1));
                case "oztest":
                    return SelfTest.Run();
                case "olc":
                    return Bench.Run(args.AsSpan(1));
                case "yardim" or "yardım" or "-h" or "--help" or "/?":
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
        Console.WriteLine("""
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

            Aynı gönderim yeniden çalıştırılırsa alıcıda zaten bulunan dosyalar atlanır.
            Veri şifrelenmez; yalnızca güvendiğin yerel ağda kullan.
            """);
    }

    static int Menu()
    {
        Console.WriteLine("PEYK - yerel ağda hızlı dosya aktarımı");
        Console.WriteLine();
        Console.WriteLine("  1) Dosya AL      (bu bilgisayar alıcı olur)");
        Console.WriteLine("  2) Dosya GÖNDER");
        Console.WriteLine();
        string choice = Ask("Seçim (1/2): ");
        if (choice == "1") return Receive([]);
        if (choice != "2") return 64;

        string path = Ask("Gönderilecek klasör ya da dosya (pencereye sürükleyebilirsin): ").Trim('"');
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
        if (code.Length == 0) throw new ArgumentException("--kod boş olamaz.");
        IPAddress bind = IPAddress.Any;
        if (args.Get("adres") is { } address && !IPAddress.TryParse(address, out bind!))
            throw new ArgumentException($"Geçersiz adres: {address}");

        using var host = new ReceiverHost(root, code, port);
        host.SessionStarted += s =>
        {
            Console.WriteLine($"{s.Remote} gönderiyor...");
            s.Tag = new ConsoleProgress(s.Stats, showTotals: false);
        };
        host.SessionEnded += s =>
        {
            (s.Tag as IDisposable)?.Dispose();
            if (s.IsSpeedTest && s.Stats.FilesDone == 0) Console.WriteLine("Hız testi tamamlandı.");
            else Report.Receiver(s).ForEach(Console.WriteLine);
            Console.WriteLine();
        };
        host.BadCodeAttempt += remote => Console.WriteLine($"Yanlış kod denemesi: {remote}");

        try
        {
            host.Start(bind);
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"{port} numaralı port açılamadı: {ex.Message}");
            return 1;
        }

        Console.WriteLine("Peyk alıcı hazır.");
        Console.WriteLine($"  Kayıt klasörü : {host.Root}");
        Console.WriteLine($"  Kod           : {Config.DisplayCode(code)}");
        string label = "  Adresler      : ";
        foreach (var (ni, ua) in Discovery.LocalAddresses())
        {
            if (!bind.Equals(IPAddress.Any) && !bind.Equals(ua.Address)) continue;
            Console.WriteLine($"{label}{ua.Address} ({ni.Name}, {ni.Speed / 1_000_000} Mbps)");
            label = "                  ";
        }
        if (!host.Discoverable) Console.WriteLine("Not: otomatik bulunma kapalı (UDP portu kullanımda); gönderen adresi elle girmeli.");
        Console.WriteLine("Çıkmak için Ctrl+C.");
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
            Console.WriteLine("Alıcı aranıyor...");
            var pick = Choose(Discovery.Find(port));
            if (pick != null)
            {
                host = pick.Address.ToString();
                port = pick.Port;
                receiver = pick.Name;
                local = pick.LocalAddress;
                Console.WriteLine($"Alıcı: {pick.Name} ({host}) | hat {pick.Mbps} Mbps | {pick.LocalInterface} üzerinden");
            }
            else
            {
                Console.WriteLine("Alıcı bulunamadı. Karşı bilgisayarda Peyk açık ve aynı ağda mı?");
                host = CanPrompt ? Ask("Alıcının adresi (ör. 192.168.1.25), vazgeçmek için boş bırak: ") : "";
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
            Console.WriteLine("Kod gerekli: --kod ile ver.");
            return null;
        }
        string code = Config.NormalizeCode(Ask("Alıcının ekranındaki kod: "));
        return code.Length == 0 ? null : code;
    }

    static int Send(ReadOnlySpan<string> raw)
    {
        var args = new Args(raw, "kod", "port", "adres", "baglanti");
        if (args.Positional.Count == 0) throw new ArgumentException("Gönderilecek dosya ya da klasörü belirt.");
        foreach (string path in args.Positional)
            if (!File.Exists(path) && !Directory.Exists(path))
                throw new ArgumentException($"Bulunamadı: {path}");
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
                    Console.WriteLine("Kod yanlış.");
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
            Console.WriteLine($"Hat hızı: {result.MegabytesPerSecond.ToString("N1", Fmt.Tr)} MB/sn ({(result.MegabytesPerSecond * 8).ToString("N0", Fmt.Tr)} Mbps) | " +
                              $"{Fmt.Bytes(result.Bytes)} / {result.Seconds.ToString("N1", Fmt.Tr)} sn | {result.Links} bağlantı");
            Config.SaveCode(receiver, code);
            return 0;
        }
        catch (BadCodeException)
        {
            Console.WriteLine("Kod yanlış.");
            return 77;
        }
        catch (Exception ex) when (Sender.IsNetwork(ex))
        {
            Console.WriteLine($"Alıcıya bağlanılamadı: {ex.Message}");
            return 1;
        }
    }

    static int Find(ReadOnlySpan<string> raw)
    {
        var args = new Args(raw, "port", "kendim");
        var found = Discovery.Find(args.Int("port", Wire.DefaultPort, 1, 65535), includeSelf: args.Get("kendim") != null);
        if (found.Count == 0)
        {
            Console.WriteLine("Alıcı bulunamadı.");
            return 68;
        }
        foreach (var f in found)
            Console.WriteLine($"{f.Name}  {f.Address}:{f.Port}  hat {f.Mbps} Mbps  ({f.LocalInterface} üzerinden)");
        return 0;
    }

    static int NetworkCommand(ReadOnlySpan<string> raw)
    {
        if (raw.Length == 0)
        {
            Console.WriteLine("Seçilebilir ağlar:");
            foreach (var option in Networks.List())
                Console.WriteLine($"  [{option.Key}]  {option.Label}");
            Console.WriteLine("Wi-Fi kartları:");
            var cards = Wifi.Interfaces();
            if (cards.Count == 0) Console.WriteLine("  (yok)");
            foreach (var card in cards)
            {
                Console.WriteLine($"  {card.Description}: " + (card.Connected ? $"bağlı -> {card.Profile} (SSID {card.Ssid}, sinyal %{card.Signal})" : "bağlı değil"));
                Console.WriteLine($"    kayıtlı ağlar: {string.Join(", ", Wifi.Profiles(card.Id))}");
            }
            return 0;
        }

        if (raw.Length == 2 && raw[0] is "gec" or "geç")
        {
            try
            {
                var (local, switched) = Networks.Ensure("wifi:" + raw[1], Console.WriteLine, CancellationToken.None);
                Console.WriteLine(switched == null ? $"Zaten bu ağdasın ({local})." : $"Geçildi. Önceki ağ: {switched.PreviousProfile ?? "(yoktu)"}");
                return 0;
            }
            catch (IOException ex)
            {
                Console.WriteLine(ex.Message);
                return 1;
            }
        }

        // Geliştirme sınaması: denetimleri atlayıp Windows'a doğrudan bağlanma isteği gönderir ve yanıtını yazar.
        if (raw.Length == 2 && raw[0] == "dene")
        {
            var card = Wifi.Interfaces().FirstOrDefault();
            if (card == null)
            {
                Console.WriteLine("Wi-Fi kartı yok.");
                return 1;
            }
            try
            {
                Console.WriteLine($"Bağlandı: {Wifi.ConnectAndWait(card.Id, raw[1], TimeSpan.FromSeconds(4), CancellationToken.None)}");
                return 0;
            }
            catch (IOException ex)
            {
                Console.WriteLine(ex.Message);
                return 1;
            }
        }

        throw new ArgumentException("Kullanım: peyk-konsol ag  |  peyk-konsol ag gec <profil>");
    }

    /// <summary>Tek bir bilgisayar bulunduysa en hızlı yolunu seçer; birden fazlaysa sorar.</summary>
    static Found? Choose(List<Found> found)
    {
        if (found.Count == 0) return null;
        if (found.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1) return found[0];
        if (!CanPrompt)
        {
            Console.WriteLine("Birden fazla alıcı var; --adres ile seç:");
            foreach (var f in found) Console.WriteLine($"  {f.Name}  {f.Address}");
            return null;
        }
        for (int i = 0; i < found.Count; i++)
            Console.WriteLine($"  {i + 1}) {found[i].Name}  {found[i].Address}  hat {found[i].Mbps} Mbps");
        string answer = Ask($"Hangisi (1-{found.Count}) [1]: ");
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
        Console.Write("Kapatmak için Enter'a bas.");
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
            Console.WriteLine($"BAŞARISIZ: \"{path}\" beklenen={ok} sonuç={got} yol={full}");
        }
        Console.WriteLine(failed == 0 ? $"Yol denetimi: {cases.Length} durumun tümü geçti." : $"Yol denetimi: {failed} hata.");

        failed += Check("Yarım kalan bağlantının yerine geçme", StaleSession);
        failed += Check("Alıcı adresi seçimi", AddressChoice);
        failed += Check("Bağlanırken durdurma", StopWhileConnecting);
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
        (string Name, string Host, int Port)[] cases = [("yanıt vermeyen adres", "10.255.255.1", Wire.DefaultPort), ("susan karşı taraf", "127.0.0.1", silentPort)];
        foreach (var (name, host, port) in cases)
        {
            using var cts = new CancellationTokenSource(400);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var outcome = Sender.Run(new SendJob { Host = host, Port = port, Code = "1", Paths = [] }, new Stats(), cts.Token);
            if (outcome.Result != SendResult.Cancelled) return $"{name}: sonuç {outcome.Result} ({outcome.Failure})";
            if (clock.ElapsedMilliseconds > 2500) return $"{name}: durdurma {clock.ElapsedMilliseconds} ms sürdü";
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
            ("kablo + Wi-Fi, gönderen kablosuz", "192.168.0.60",
                Discovery.Pick(Ip("192.168.0.30"), 2402, "192.168.0.30/2402/w,192.168.0.60/1000/e", Ip("192.168.0.40"), mask, 2402, true).Address),
            ("eski sürüm alıcı (liste yok)", "192.168.0.30",
                Discovery.Pick(Ip("192.168.0.30"), 2402, null, Ip("192.168.0.40"), mask, 2402, true).Address),
            ("yavaş kablo, hızlı Wi-Fi, gönderen kablolu", "192.168.0.20",
                Discovery.Pick(Ip("192.168.0.10"), 100, "192.168.0.10/100/e,192.168.0.20/1200/w", Ip("192.168.0.5"), mask, 1000, false).Address),
            ("başka alt ağdaki adres yok sayılır", "192.168.0.30",
                Discovery.Pick(Ip("192.168.0.30"), 866, "10.0.0.5/10000/e", Ip("192.168.0.40"), mask, 866, true).Address),
            ("bozuk liste yok sayılır", "192.168.0.30",
                Discovery.Pick(Ip("192.168.0.30"), 866, "abc,1.2.3/x/e,,192.168.0.9/-5/e", Ip("192.168.0.40"), mask, 866, true).Address),
        ];
        foreach (var (name, want, got) in cases)
            if (got.ToString() != want)
                return $"{name}: beklenen {want}, seçilen {got}";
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
        Console.WriteLine(problem == null ? $"{name}: geçti." : $"{name}: BAŞARISIZ - {problem}");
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
            if (Wire.ReadU8(s) != Wire.AuthOk) return "el sıkışma reddedildi";

            byte[] name = Encoding.UTF8.GetBytes("buyuk.bin");
            s.WriteByte(Wire.MsgBatch);
            Wire.WriteI32(s, 1);
            Wire.WriteU16(s, name.Length);
            s.Write(name);
            Wire.WriteI64(s, content.Length);
            Wire.WriteI64(s, File.GetLastWriteTimeUtc(file).Ticks);
            if (Wire.ReadU8(s) != Wire.Send) return "alıcı dosyayı istemedi";
            s.WriteByte(1);
            Wire.WriteI32(s, 1 << 20);
            s.Write(content, 0, 1 << 20);
            s.Flush();
            for (int i = 0; i < 100 && !File.Exists(written); i++) Thread.Sleep(50);
            if (!File.Exists(written)) return "alıcı yarım dosyayı oluşturmadı";

            // 2) Aynı dosyanın yeniden gönderimi.
            var stats = new Stats();
            var outcome = Sender.Run(new SendJob { Host = "127.0.0.1", Port = port, Code = code, Paths = [file], Connections = 2 }, stats);
            if (outcome.Result != SendResult.Ok)
                return $"yeniden gönderim sonucu {outcome.Result}, alıcının yazamadığı dosya: {outcome.RemoteErrors}";
            if (outcome.RemoteFiles != 1 || outcome.RemoteBytes != content.Length || outcome.Unwritten(stats) != 0)
                return $"alıcının sayımı yanlış: {outcome.RemoteFiles} dosya, {outcome.RemoteBytes} bayt";
            if (!File.Exists(written)) return "gönderim başarılı göründü ama dosya yok";

            // 3) Eski bağlantı sonradan kapanır; yeni yazılan dosyaya dokunmamalı.
            stale.Close();
            Thread.Sleep(700);
            if (!File.Exists(written)) return "eski bağlantı kapanınca yeni dosya silindi";
            if (!File.ReadAllBytes(written).AsSpan().SequenceEqual(content)) return "dosya içeriği kaynakla aynı değil";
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
