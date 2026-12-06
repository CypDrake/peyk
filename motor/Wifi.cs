using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Peyk;

sealed record WifiInterface(Guid Id, string Description, bool Connected, string? Profile, string? Ssid, int Signal);

/// <summary>
/// Windows'un Native Wifi API'si (wlanapi.dll) üzerinden Wi-Fi durumunu okur ve kayıtlı bir ağa geçer.
/// netsh çıktısını ayrıştırmak yerine API kullanılır; çıktı dili bilgisayara göre değişir.
/// Yapı ofsetleri wlanapi.h'deki WLAN_INTERFACE_INFO, WLAN_PROFILE_INFO ve WLAN_CONNECTION_ATTRIBUTES tanımlarından gelir.
/// </summary>
static class Wifi
{
    const string Lib = "wlanapi.dll";
    const int InterfaceInfoSize = 16 + 512 + 4; // GUID + WCHAR[256] + durum
    const int ProfileInfoSize = 512 + 4;        // WCHAR[256] + bayraklar
    const int StateConnected = 1;
    const int OpCurrentConnection = 7;

    [DllImport(Lib)]
    static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);

    [DllImport(Lib)]
    static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);

    [DllImport(Lib)]
    static extern void WlanFreeMemory(IntPtr memory);

    [DllImport(Lib)]
    static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);

    [DllImport(Lib)]
    static extern uint WlanQueryInterface(IntPtr handle, in Guid iface, int opCode, IntPtr reserved, out uint size, out IntPtr data, IntPtr valueType);

    [DllImport(Lib)]
    static extern uint WlanGetProfileList(IntPtr handle, in Guid iface, IntPtr reserved, out IntPtr list);

    [DllImport(Lib)]
    static extern uint WlanConnect(IntPtr handle, in Guid iface, in ConnectionParameters parameters, IntPtr reserved);

    [StructLayout(LayoutKind.Sequential)]
    struct ConnectionParameters
    {
        public int Mode;            // 0 = kayıtlı profille bağlan
        public IntPtr Profile;      // LPCWSTR
        public IntPtr Ssid;
        public IntPtr DesiredBssids;
        public int BssType;         // 1 = altyapı (erişim noktası)
        public uint Flags;
    }

    /// <summary>Wi-Fi hizmeti ya da kartı yoksa IntPtr.Zero döner.</summary>
    static IntPtr Open()
    {
        try
        {
            return WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) == 0 ? handle : IntPtr.Zero;
        }
        catch (DllNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    public static List<WifiInterface> Interfaces()
    {
        var result = new List<WifiInterface>();
        IntPtr handle = Open();
        if (handle == IntPtr.Zero) return result;
        try
        {
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr list) != 0) return result;
            try
            {
                int count = Marshal.ReadInt32(list);
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = list + 8 + i * InterfaceInfoSize;
                    Guid id = Marshal.PtrToStructure<Guid>(item);
                    string description = Marshal.PtrToStringUni(item + 16) ?? "";
                    bool connected = Marshal.ReadInt32(item + 16 + 512) == StateConnected;
                    var (profile, ssid, signal) = connected ? Current(handle, id) : (null, null, 0);
                    result.Add(new WifiInterface(id, description, profile != null, profile, ssid, signal));
                }
            }
            finally
            {
                WlanFreeMemory(list);
            }
        }
        finally
        {
            WlanCloseHandle(handle, IntPtr.Zero);
        }
        return result;
    }

    /// <summary>Arayüzün o an bağlı olduğu profil; bağlı değilse null.</summary>
    static (string? Profile, string? Ssid, int Signal) Current(IntPtr handle, Guid iface)
    {
        if (WlanQueryInterface(handle, iface, OpCurrentConnection, IntPtr.Zero, out _, out IntPtr data, IntPtr.Zero) != 0)
            return (null, null, 0);
        try
        {
            if (Marshal.ReadInt32(data) != StateConnected) return (null, null, 0);
            string? profile = Marshal.PtrToStringUni(data + 8);
            int ssidLength = Math.Clamp(Marshal.ReadInt32(data + 520), 0, 32);
            var ssid = new byte[ssidLength];
            Marshal.Copy(data + 524, ssid, 0, ssidLength);
            return (profile, Encoding.UTF8.GetString(ssid), Marshal.ReadInt32(data + 576));
        }
        finally
        {
            WlanFreeMemory(data);
        }
    }

    /// <summary>Bu arayüzde kayıtlı (şifresi bilinen) Wi-Fi ağlarının adları.</summary>
    public static List<string> Profiles(Guid iface)
    {
        var result = new List<string>();
        IntPtr handle = Open();
        if (handle == IntPtr.Zero) return result;
        try
        {
            if (WlanGetProfileList(handle, iface, IntPtr.Zero, out IntPtr list) != 0) return result;
            try
            {
                int count = Marshal.ReadInt32(list);
                for (int i = 0; i < count; i++)
                    if (Marshal.PtrToStringUni(list + 8 + i * ProfileInfoSize) is { Length: > 0 } name)
                        result.Add(name);
            }
            finally
            {
                WlanFreeMemory(list);
            }
        }
        finally
        {
            WlanCloseHandle(handle, IntPtr.Zero);
        }
        return result;
    }

    /// <summary>Kayıtlı profile bağlanır ve arayüz o ağdan IPv4 adresi alana kadar bekler.</summary>
    /// <exception cref="IOException">Bağlantı başlatılamadı ya da süre doldu.</exception>
    public static IPAddress ConnectAndWait(Guid iface, string profile, TimeSpan timeout, CancellationToken ct)
    {
        IntPtr handle = Open();
        if (handle == IntPtr.Zero) throw new IOException(Lang.T("Wi-Fi hizmetine erişilemedi.", "The Wi-Fi service could not be reached."));
        IntPtr name = Marshal.StringToHGlobalUni(profile);
        try
        {
            IPAddress? before = AddressOf(iface);

            // Belgeler profilin ağ türünü (altyapı = 1) ister; yaygın örnekler "herhangi" (3) kullanır.
            // İlki geçersiz parametre (87) dönerse ikincisi denenir.
            var parameters = new ConnectionParameters { Mode = 0, Profile = name, BssType = 1 };
            uint rc = WlanConnect(handle, iface, parameters, IntPtr.Zero);
            if (rc == 87)
            {
                parameters.BssType = 3;
                rc = WlanConnect(handle, iface, parameters, IntPtr.Zero);
            }
            if (rc != 0)
                throw new IOException(Lang.T(
                    $"'{profile}' ağına bağlantı başlatılamadı (Windows hata kodu {rc}).",
                    $"Could not start connecting to the '{profile}' network (Windows error code {rc})."));

            // Tanıtıcı bağlantı kurulana kadar açık tutulur.
            long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            long connectedSince = 0;
            while (Environment.TickCount64 < deadline)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(300);
                var (current, _, _) = Current(handle, iface);
                if (!string.Equals(current, profile, StringComparison.OrdinalIgnoreCase))
                {
                    connectedSince = 0;
                    continue;
                }
                if (connectedSince == 0) connectedSince = Environment.TickCount64;
                // Önceki ağın adresi kısa süre arayüzde kalabilir; yeni adres gelene (ya da 3 sn geçene) kadar beklenir.
                if (AddressOf(iface) is { } address && (!address.Equals(before) || Environment.TickCount64 - connectedSince > 3000))
                    return address;
            }
            throw new IOException(Lang.T(
                $"'{profile}' ağına {timeout.TotalSeconds:N0} saniyede bağlanılamadı. Ağ kapsama alanında ve şifresi kayıtlı mı?",
                $"Could not connect to the '{profile}' network within {timeout.TotalSeconds:N0} seconds. Is the network in range and its password saved?"));
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    /// <summary>Verilen arayüzün kullanılabilir IPv4 adresi; yoksa null.</summary>
    public static IPAddress? AddressOf(Guid iface)
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!Guid.TryParse(ni.Id, out Guid id) || id != iface || ni.OperationalStatus != OperationalStatus.Up) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                byte[] b = ua.Address.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue; // DHCP henüz adres vermedi
                return ua.Address;
            }
        }
        return null;
    }
}
