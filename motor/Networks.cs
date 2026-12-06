using System.Net;
using System.Net.NetworkInformation;

namespace Peyk;

/// <summary>Kullanıcının "aktarım ağı" olarak seçebileceği bir seçenek.</summary>
/// <param name="Key">Kalıcı kimlik: "auto", "eth:{arayüz kimliği}" ya da "wifi:{profil adı}".</param>
/// <param name="Connected">Bilgisayar şu an bu ağa bağlı mı. Bağlı olmayan Wi-Fi seçenekleri gerektiğinde geçiş yapılarak kullanılır.</param>
sealed record NetOption(string Key, string Label, bool Connected, IPAddress? Address, long Mbps, Guid WifiInterface, string? Profile)
{
    public bool IsWifi => Profile != null;
    public override string ToString() => Label;
}

/// <summary>Uygulamanın yaptığı bir Wi-Fi geçişi; önceki ağa dönmek için saklanır.</summary>
sealed record Switched(Guid Interface, string? PreviousProfile, string Profile)
{
    public string Serialize() => $"{Interface}|{PreviousProfile}|{Profile}";

    public static Switched? Parse(string? text)
    {
        string[] parts = (text ?? "").Split('|');
        return parts.Length == 3 && Guid.TryParse(parts[0], out Guid id)
            ? new Switched(id, parts[1].Length == 0 ? null : parts[1], parts[2])
            : null;
    }
}

static class Networks
{
    public const string Auto = "auto";
    static readonly TimeSpan SwitchTimeout = TimeSpan.FromSeconds(30);
    static readonly string[] VirtualMarkers = ["tailscale", "virtual", "hyper-v", "vmware", "wintun", "tap-", "bluetooth", "loopback", "wireguard"];

    public static List<NetOption> List()
    {
        var options = new List<NetOption> { new(Auto, "Otomatik  ·  bağlı ağların en hızlısı", true, null, 0, default, null) };
        var wifi = Wifi.Interfaces();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (ni, ua) in Discovery.LocalAddresses())
        {
            if (VirtualMarkers.Any(m => ni.Description.Contains(m, StringComparison.OrdinalIgnoreCase))) continue;
            long mbps = ni.Speed / 1_000_000;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            {
                var card = wifi.FirstOrDefault(w => Guid.TryParse(ni.Id, out Guid id) && id == w.Id);
                if (card?.Profile == null || !seen.Add("wifi:" + card.Profile)) continue;
                options.Add(new NetOption("wifi:" + card.Profile, $"Wi-Fi  ·  {card.Profile}  ·  {ua.Address}  ·  {mbps} Mbps", true, ua.Address, mbps, card.Id, card.Profile));
            }
            else if (ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                     or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx)
            {
                options.Add(new NetOption("eth:" + ni.Id, $"Kablo  ·  {ni.Name}  ·  {ua.Address}  ·  {mbps} Mbps", true, ua.Address, mbps, default, null));
            }
        }

        // Kayıtlı ama şu an bağlı olunmayan Wi-Fi ağları: seçilirse aktarım sırasında geçiş yapılır.
        foreach (var card in wifi)
            foreach (string profile in Wifi.Profiles(card.Id))
                if (seen.Add("wifi:" + profile))
                    options.Add(new NetOption("wifi:" + profile, $"Wi-Fi  ·  {profile}  ·  bağlı değil, gerektiğinde geçilir", false, null, 0, card.Id, profile));

        return options;
    }

    /// <summary>
    /// Seçilen ağın kullanılabilir olmasını sağlar; gerekiyorsa Wi-Fi'ı o ağa geçirir.
    /// </summary>
    /// <returns>Kullanılacak yerel adres ("auto" için null) ve geçiş yapıldıysa geri dönüş bilgisi.</returns>
    /// <exception cref="IOException">Ağ kullanılamıyor.</exception>
    public static (IPAddress? Local, Switched? Switched) Ensure(string key, Action<string> log, CancellationToken ct)
    {
        if (key == Auto) return (null, null);

        if (key.StartsWith("eth:", StringComparison.Ordinal))
        {
            string id = key[4..];
            foreach (var (ni, ua) in Discovery.LocalAddresses())
                if (ni.Id == id)
                    return (ua.Address, null);
            throw new IOException("Seçili kablolu ağ şu an bağlı değil.");
        }

        string profile = key[5..];
        var cards = Wifi.Interfaces();
        if (cards.Count == 0) throw new IOException("Bu bilgisayarda kullanılabilir Wi-Fi kartı yok.");

        var connected = cards.FirstOrDefault(c => string.Equals(c.Profile, profile, StringComparison.OrdinalIgnoreCase));
        if (connected != null)
        {
            // Bağlı ama adres henüz gelmemiş olabilir (az önce bağlandıysa).
            for (int i = 0; i < 20; i++)
            {
                if (Wifi.AddressOf(connected.Id) is { } address) return (address, null);
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(300);
            }
            throw new IOException($"'{profile}' ağına bağlı ama adres alınamadı.");
        }

        var card = cards.FirstOrDefault(c => Wifi.Profiles(c.Id).Contains(profile, StringComparer.OrdinalIgnoreCase))
                   ?? throw new IOException($"'{profile}' ağı bu bilgisayarda kayıtlı değil. Windows'tan bir kez bağlanıp şifresini kaydet.");

        log($"Wi-Fi '{profile}' ağına geçiliyor" + (card.Profile != null ? $" (şu an: {card.Profile})..." : "..."));
        IPAddress local = Wifi.ConnectAndWait(card.Id, profile, SwitchTimeout, ct);
        log($"'{profile}' ağına bağlanıldı ({local}).");
        if (Discovery.WiredInterfaceTowards(local) is { } wired)
            log($"Not: bu bilgisayar aynı ağa zaten kabloyla bağlı ({wired}). Wi-Fi'ı buraya almaya gerek yok; " +
                "aktarım ağı olarak 'Kablo' ya da 'Otomatik' seçersen Wi-Fi internette kalır.");
        return (local, new Switched(card.Id, card.Profile, profile));
    }

    /// <summary>Uygulamanın yaptığı geçişi geri alır. Önceki ağ yoksa (Wi-Fi bağlı değildi) bir şey yapmaz.</summary>
    public static void Restore(Switched switched, Action<string> log, CancellationToken ct)
    {
        if (switched.PreviousProfile == null) return;
        log($"Önceki Wi-Fi ağına dönülüyor: {switched.PreviousProfile}...");
        IPAddress local = Wifi.ConnectAndWait(switched.Interface, switched.PreviousProfile, SwitchTimeout, ct);
        log($"'{switched.PreviousProfile}' ağına dönüldü ({local}).");
    }
}
