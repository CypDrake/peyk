using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Peyk;

/// <summary>
/// Kablo üstü biçim. Her bağlantı: el sıkışma, ardından toplu iş (batch) döngüsü.
///
/// Toplu iş: gönderen N dosyanın yol/boyut/tarih bilgisini tek seferde yollar, alıcı N baytlık
/// kararla yanıtlar (gönder / zaten var / reddedildi), sonra istenen dosyaların içeriği art arda akar.
/// Böylece gidiş-dönüş dosya başına değil, yüzlerce dosyada bir yapılır.
///
/// Dosya içeriği: [açıldı mı: u8] ve açıldıysa [i32 n][n bayt]... dizisi; n = 0 dosya tamam,
/// n = -1 gönderen okumayı yarıda kesti (alıcı dosyayı siler).
/// </summary>
static class Wire
{
    public const int DefaultPort = 47600;
    public const byte Version = 1;
    public static ReadOnlySpan<byte> Magic => "PEYK"u8;

    /// <summary>MsgSpeed: hat hızı testi; gönderen [i32 n][n bayt]... [0] yollar, alıcı veriyi atar ve toplam baytı (i64) bildirir.</summary>
    public const byte MsgBatch = 1, MsgEnd = 2, MsgSpeed = 3;
    public const byte Skip = 0, Send = 1, Rejected = 2, DirOk = 3;
    public const byte AuthOk = 0, AuthBadCode = 1, AuthBadVersion = 2;
    public const int EndOk = 0, EndAbort = -1;

    public const int MaxBatchFiles = 512;
    public const long MaxBatchBytes = 32L << 20;
    public const int Chunk = 1 << 20;
    public const int MaxPathBytes = 32000;
    public const int MaxPathChars = 10000; // UTF-8'de en çok 3 bayt/karakter -> MaxPathBytes'a sığar

    public static void Tune(Socket s)
    {
        s.NoDelay = true; // tamponlamayı kendimiz yapıyoruz
        s.SendBufferSize = 4 << 20;
        s.ReceiveBufferSize = 4 << 20;
        s.SendTimeout = 120_000;
        s.ReceiveTimeout = 120_000;

        // Karşı taraf sessizce kaybolursa (Wi-Fi koptu, bilgisayar uyudu) kapanış paketi gelmez. Yoklama olmadan
        // veri bekleyen taraf bunu ancak yukarıdaki zaman aşımında (2 dk) anlar; yoklamayla yaklaşık 10 saniyede.
        try
        {
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 5);
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 2);
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch (SocketException)
        {
            // Eski Windows sürümleri bu ayarları tanımaz; zaman aşımı yine devrededir.
        }
    }

    public static byte[] Proof(string code, ReadOnlySpan<byte> nonce, Guid session)
    {
        Span<byte> data = stackalloc byte[32];
        nonce.CopyTo(data);
        session.TryWriteBytes(data[16..]);
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(code), data);
    }

    public static void WriteU16(Stream s, int v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v);
        s.Write(b);
    }

    public static void WriteI32(Stream s, int v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, v);
        s.Write(b);
    }

    public static void WriteI64(Stream s, long v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(b, v);
        s.Write(b);
    }

    public static byte ReadU8(Stream s)
    {
        int v = s.ReadByte();
        if (v < 0) throw new EndOfStreamException();
        return (byte)v;
    }

    public static int ReadU16(Stream s)
    {
        Span<byte> b = stackalloc byte[2];
        s.ReadExactly(b);
        return BinaryPrimitives.ReadUInt16LittleEndian(b);
    }

    public static int ReadI32(Stream s)
    {
        Span<byte> b = stackalloc byte[4];
        s.ReadExactly(b);
        return BinaryPrimitives.ReadInt32LittleEndian(b);
    }

    public static long ReadI64(Stream s)
    {
        Span<byte> b = stackalloc byte[8];
        s.ReadExactly(b);
        return BinaryPrimitives.ReadInt64LittleEndian(b);
    }
}

/// <summary>Bir TCP bağlantısı; okuma ve yazma için ayrı tamponlar.</summary>
sealed class Link : IDisposable
{
    public readonly Stream R, W;
    readonly NetworkStream _ns;

    public Link(Socket socket, int readBuffer, int writeBuffer)
    {
        Wire.Tune(socket);
        _ns = new NetworkStream(socket, ownsSocket: true);
        R = new BufferedStream(_ns, readBuffer);
        W = new BufferedStream(_ns, writeBuffer);
    }

    // W bilerek boşaltılmaz: başarılı yollar Flush'ı kendisi çağırır, hata yolunda ölü sokete yazmak istemeyiz.
    public void Dispose()
    {
        try { _ns.Dispose(); } catch (IOException) { }
    }
}
