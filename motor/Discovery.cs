using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Peyk;

/// <param name="LocalAddress">Alıcının yanıt verdiği yerel adres; gönderim bu arayüzden yapılır.</param>
/// <param name="Mbps">İki ucun bildirdiği bağlantı hızlarının küçüğü (gösterim için).</param>
sealed record Found(string Name, IPAddress Address, int Port, string LocalInterface, IPAddress LocalAddress, long Mbps)
{
    /// <summary>Bu yolun tahmini taşıma hızı; aynı alıcıya giden yollar arasında sıralama için (bkz. <see cref="Discovery.PathScore"/>).</summary>
    public long Score { get; init; }

    public override string ToString() => $"{Name}  ·  {Address}" + (Mbps > 0 ? $"  ·  {Mbps} Mbps" : "");
}

/// <summary>
/// UDP yayınıyla alıcı bulma. Sorgu her yerel ağ arayüzünden ayrı ayrı gönderilir. Alıcı, sorgu sahibiyle aynı
/// alt ağdaki bütün adreslerini bildirir; gönderen bunların en iyisini seçer. Liste yoksa (eski sürüm alıcı)
/// yanıtın geldiği kaynak adres kullanılır.
/// </summary>
static class Discovery
{
    const string Query = "PEYK1?";
    const string Answer = "PEYK1!";

    /// <returns>Yanıtlayıcının soketi (kapatmak için); UDP portu açılamadıysa null.</returns>
    public static Socket? StartResponder(IPAddress bind, int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(bind, port));
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;
        }

        new Thread(() =>
        {
            var buffer = new byte[256];
            while (true)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    int n = socket.ReceiveFrom(buffer, ref from);
                    if (Encoding.ASCII.GetString(buffer, 0, n) != Query) continue;
                    var remote = (IPEndPoint)from;
                    // İlk dört satır eski sürüm gönderenlerin de okuduğu biçimdir; beşinci satırı yalnızca yeniler kullanır.
                    string reply = $"{Answer}\n{Environment.MachineName}\n{port}\n{LinkSpeedTowards(remote.Address)}\n{AddressesTowards(remote.Address)}";
                    socket.SendTo(Encoding.UTF8.GetBytes(reply), remote);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException ex)
                {
                    // Soket kapatıldıysa çık. Diğer durum: Windows, önceki bir gönderim "port kapalı"
                    // yanıtı aldığında burada ConnectionReset fırlatır; o yoksayılır.
                    if (ex.SocketErrorCode is SocketError.Interrupted or SocketError.OperationAborted or SocketError.NotSocket) return;
                }
            }
        }) { IsBackground = true, Name = "bulunma" }.Start();
        return socket;
    }

    /// <param name="only">Verilirse yalnızca bu yerel adresin ağı aranır.</param>
    /// <param name="untilName">Verilirse bu adlı alıcı yanıt verince beklemeden dönülür (bilinen bir alıcının güncel adresini bulmak için).</param>
    public static List<Found> Find(int port, IPAddress? only = null, bool includeSelf = false, int waitMs = 900, string? untilName = null)
    {
        byte[] query = Encoding.ASCII.GetBytes(Query);
        var probes = new List<(Socket Socket, string Interface, IPAddress Local, IPAddress Mask, long Mbps, bool Wireless)>();
        var own = new HashSet<IPAddress>();

        foreach (var (ni, ua) in LocalAddresses())
        {
            own.Add(ua.Address);
            if (only != null && !only.Equals(ua.Address)) continue;
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
            try
            {
                s.Bind(new IPEndPoint(ua.Address, 0));
                s.SendTo(query, new IPEndPoint(BroadcastOf(ua.Address, ua.IPv4Mask), port));
                s.SendTo(query, new IPEndPoint(IPAddress.Broadcast, port));
                probes.Add((s, ni.Name, ua.Address, ua.IPv4Mask, ni.Speed / 1_000_000, ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211));
            }
            catch (SocketException)
            {
                s.Dispose();
            }
        }

        if (includeSelf)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            s.SendTo(query, new IPEndPoint(IPAddress.Loopback, port));
            probes.Add((s, "loopback", IPAddress.Loopback, IPAddress.Parse("255.0.0.0"), 0, false));
        }

        var found = new Dictionary<IPAddress, Found>();
        var buffer = new byte[1024];
        long deadline = Environment.TickCount64 + waitMs;
        while (Environment.TickCount64 < deadline)
        {
            bool any = false;
            foreach (var probe in probes)
            {
                try
                {
                    if (probe.Socket.Available == 0) continue;
                    any = true;
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    int n = probe.Socket.ReceiveFrom(buffer, ref from);
                    var source = ((IPEndPoint)from).Address;
                    if (!includeSelf && own.Contains(source)) continue;

                    string[] parts = Encoding.UTF8.GetString(buffer, 0, n).Split('\n');
                    if (parts.Length < 4 || parts[0] != Answer || !int.TryParse(parts[2], out int tcpPort)) continue;
                    long.TryParse(parts[3], out long sourceMbps);
                    var (address, remoteMbps, score) = Pick(source, sourceMbps, parts.Length > 4 ? parts[4] : null,
                        probe.Local, probe.Mask, probe.Mbps, probe.Wireless);
                    long mbps = probe.Mbps > 0 && remoteMbps > 0 ? Math.Min(probe.Mbps, remoteMbps) : Math.Max(probe.Mbps, remoteMbps);
                    found[address] = new Found(parts[1], address, tcpPort, probe.Interface, probe.Local, mbps) { Score = score };

                    // Aranan alıcı bulundu: başka bir arayüzden gelebilecek yanıt için kısa bir pay bırakıp dön.
                    if (untilName != null && string.Equals(parts[1], untilName, StringComparison.OrdinalIgnoreCase))
                        deadline = Math.Min(deadline, Environment.TickCount64 + 80);
                }
                catch (SocketException)
                {
                }
            }
            if (!any) Thread.Sleep(20);
        }

        foreach (var p in probes) p.Socket.Dispose();
        return found.Values.OrderByDescending(f => f.Score).ThenByDescending(f => f.Mbps).ThenBy(f => f.Name).ToList();
    }

    /// <summary>
    /// Alıcının bildirdiği adreslerden gönderilecek olanı seçer. Alıcı aynı ağa hem kabloyla hem Wi-Fi ile bağlıysa
    /// yanıt çoğu zaman Wi-Fi adresinden gelir; oysa o adres geçici olabilir (alıcı Wi-Fi'ı başka ağa döndürünce kaybolur)
    /// ve iki ucun da kablosuz olduğu yol daha yavaştır.
    /// </summary>
    /// <param name="alternatives">"adres/Mbps/k,..." (k: w = kablosuz, e = kablolu); eski sürüm alıcıda null.</param>
    internal static (IPAddress Address, long Mbps, long Score) Pick(
        IPAddress source, long sourceMbps, string? alternatives, IPAddress local, IPAddress mask, long localMbps, bool localWireless)
    {
        (IPAddress Address, long Mbps, long Score, bool Wireless)? best = null;
        uint m = ToUInt(mask), net = ToUInt(local) & m;
        foreach (string item in (alternatives ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] f = item.Split('/');
            if (f.Length != 3 || !IPAddress.TryParse(f[0], out var address) || address.AddressFamily != AddressFamily.InterNetwork) continue;
            if (!long.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out long mbps)) continue;
            if ((ToUInt(address) & m) != net) continue; // yalnızca bu arayüzün doğrudan ulaşabildiği adresler
            bool wireless = f[2] == "w";
            long score = PathScore(localMbps, localWireless, mbps, wireless);
            if (best is not { } b || score > b.Score || (score == b.Score && b.Wireless && !wireless))
                best = (address, mbps, score, wireless);
        }
        return best is { } chosen
            ? (chosen.Address, chosen.Mbps, chosen.Score)
            : (source, sourceMbps, PathScore(localMbps, localWireless, sourceMbps, false));
    }

    /// <summary>
    /// Bir yolun kaba hız tahmini (Mbps). Wi-Fi'ın bildirdiği bağlantı hızı gerçek aktarım hızının yaklaşık iki katıdır;
    /// iki uç da aynı ağda kablosuzsa veri havadan iki kez geçtiği için bir kez daha yarıya iner.
    /// </summary>
    internal static long PathScore(long localMbps, bool localWireless, long remoteMbps, bool remoteWireless)
    {
        long a = localWireless ? localMbps / 2 : localMbps, b = remoteWireless ? remoteMbps / 2 : remoteMbps;
        long path = a > 0 && b > 0 ? Math.Min(a, b) : Math.Max(a, b);
        return localWireless && remoteWireless ? path / 2 : path;
    }

    /// <summary>Çalışır durumdaki arayüzlerin kullanılabilir IPv4 adresleri (loopback ve 169.254.x.x hariç).</summary>
    public static IEnumerable<(NetworkInterface Interface, UnicastIPAddressInformation Address)> LocalAddresses()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                byte[] b = ua.Address.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue;
                yield return (ni, ua);
            }
        }
    }

    /// <summary>Verilen adresle aynı alt ağdaki kablolu arayüzün adı; yoksa null.</summary>
    public static string? WiredInterfaceTowards(IPAddress address)
    {
        uint a = ToUInt(address);
        foreach (var (ni, ua) in LocalAddresses())
        {
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || ua.Address.Equals(address)) continue;
            uint mask = ToUInt(ua.IPv4Mask);
            if (mask != 0 && (ToUInt(ua.Address) & mask) == (a & mask)) return ni.Name;
        }
        return null;
    }

    /// <summary>Verilen uzak adresle aynı alt ağdaki yerel arayüzün bağlantı hızı (Mbps); bulunamazsa 0.</summary>
    static long LinkSpeedTowards(IPAddress remote)
    {
        uint r = ToUInt(remote);
        foreach (var (ni, ua) in LocalAddresses())
        {
            uint mask = ToUInt(ua.IPv4Mask);
            if (mask != 0 && (ToUInt(ua.Address) & mask) == (r & mask)) return ni.Speed / 1_000_000;
        }
        return 0;
    }

    /// <summary>Bu bilgisayarın, verilen uzak adresle aynı alt ağdaki bütün adresleri: "adres/Mbps/k,..." (k: w = kablosuz, e = kablolu).</summary>
    static string AddressesTowards(IPAddress remote)
    {
        uint r = ToUInt(remote);
        var items = new List<string>();
        foreach (var (ni, ua) in LocalAddresses())
        {
            uint mask = ToUInt(ua.IPv4Mask);
            if (mask == 0 || (ToUInt(ua.Address) & mask) != (r & mask)) continue;
            char kind = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 'w' : 'e';
            items.Add(string.Create(CultureInfo.InvariantCulture, $"{ua.Address}/{ni.Speed / 1_000_000}/{kind}"));
        }
        return string.Join(',', items);
    }

    static IPAddress BroadcastOf(IPAddress address, IPAddress mask) => FromUInt(ToUInt(address) | ~ToUInt(mask));

    static uint ToUInt(IPAddress a)
    {
        Span<byte> b = stackalloc byte[4];
        a.TryWriteBytes(b, out _);
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    static IPAddress FromUInt(uint v) => new([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
}
