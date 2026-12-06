using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace Peyk;

sealed class Stats
{
    public long FilesFound, BytesFound, FilesDone, BytesDone, FilesSkipped, BytesSkipped, Errors;
    public volatile bool EnumDone;

    /// <summary>Gönderimde: alıcıya bağlanıldı ve aktarım başladı. Öncesi bağlanma aşamasıdır.</summary>
    public volatile bool Started;

    public readonly Stopwatch Clock = Stopwatch.StartNew();
    public readonly ConcurrentQueue<string> ErrorList = new();

    public void Error(string message)
    {
        Interlocked.Increment(ref Errors);
        if (ErrorList.Count < 100) ErrorList.Enqueue(message);
    }

    public IEnumerable<string> ErrorLines(int max = 20)
    {
        int shown = 0;
        foreach (string e in ErrorList)
        {
            if (shown == max) break;
            shown++;
            yield return "  ! " + e;
        }
        long total = Interlocked.Read(ref Errors);
        if (total > shown) yield return $"  ... ve {Fmt.Count(total - shown)} hata daha";
    }
}

static class Fmt
{
    public static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static string Count(long n) => n.ToString("N0", Tr);

    public static string Bytes(long b) => b switch
    {
        >= 1L << 30 => (b / (double)(1L << 30)).ToString("N2", Tr) + " GB",
        >= 1L << 20 => (b / (double)(1L << 20)).ToString("N1", Tr) + " MB",
        >= 1L << 10 => (b / (double)(1L << 10)).ToString("N0", Tr) + " KB",
        _ => b + " B",
    };

    public static string Duration(TimeSpan t) =>
        t.TotalSeconds < 60 ? t.TotalSeconds.ToString("N1", Tr) + " sn" : $"{(int)t.TotalMinutes} dk {t.Seconds} sn";

    public static string Rate(long bytes, TimeSpan t) => Bytes((long)(bytes / Math.Max(0.001, t.TotalSeconds))) + "/sn";
}

/// <summary>Aktarım sonu özet satırları; konsol ve pencereli uygulama aynı metni kullanır.</summary>
static class Report
{
    public static List<string> Sender(Stats s, SendOutcome o)
    {
        var lines = new List<string>();
        var elapsed = s.Clock.Elapsed;
        long files = s.FilesDone, bytes = s.BytesDone, unwritten = o.Unwritten(s);
        string pace = $"süre {Fmt.Duration(elapsed)} | ortalama {Fmt.Rate(bytes, elapsed)}, " +
                      $"{Fmt.Count((long)(files / Math.Max(0.001, elapsed.TotalSeconds)))} dosya/sn | {o.Links} bağlantı";
        if (unwritten > 0)
        {
            // Alıcının kendi sayımı esas alınır: verisi gitmiş olsa da diske yazılamayan dosya gönderilmiş sayılmaz.
            lines.Add($"ALICI YAZAMADI: gönderilen {Fmt.Count(files)} dosyanın {Fmt.Count(unwritten)} tanesi alıcıda diske yazılamadı. Nedeni alıcının günlüğünde yazar.");
            lines.Add($"Alıcıya yazılan: {Fmt.Count(o.RemoteFiles)} dosya, {Fmt.Bytes(o.RemoteBytes)} | gönderilen veri {Fmt.Bytes(bytes)} | {pace}");
        }
        else
        {
            lines.Add($"Gönderildi: {Fmt.Count(files)} dosya, {Fmt.Bytes(bytes)} | {pace}");
        }
        if (s.FilesSkipped > 0)
            lines.Add($"Atlandı (alıcıda zaten vardı): {Fmt.Count(s.FilesSkipped)} dosya, {Fmt.Bytes(s.BytesSkipped)}");
        if (s.Errors > 0)
        {
            lines.Add($"Gönderilemeyen: {Fmt.Count(s.Errors)}");
            lines.AddRange(s.ErrorLines());
        }
        if (unwritten == 0 && o.RemoteErrors > 0)
            lines.Add($"Alıcı {Fmt.Count(o.RemoteErrors)} dosyayı yazamadı; ayrıntı alıcının ekranında.");
        if (o.Result == SendResult.Cancelled)
            lines.Add("Durduruldu. Yeniden gönderirsen tamamlanan dosyalar atlanır; yarım kalan dosya baştan gönderilir.");
        else if (o.BrokenLinks > 0)
            lines.Add($"Bağlantı koptu ({o.Failure ?? "bilinmeyen neden"}). Yeniden gönderilirse tamamlanan dosyalar atlanır.");
        return lines;
    }

    public static List<string> Receiver(Session session)
    {
        var lines = new List<string>();
        var s = session.Stats;
        var elapsed = s.Clock.Elapsed;
        lines.Add($"Alındı: {Fmt.Count(s.FilesDone)} dosya, {Fmt.Bytes(s.BytesDone)} | süre {Fmt.Duration(elapsed)} | " +
                  $"ortalama {Fmt.Rate(s.BytesDone, elapsed)}, {Fmt.Count((long)(s.FilesDone / Math.Max(0.001, elapsed.TotalSeconds)))} dosya/sn");
        if (s.FilesSkipped > 0)
            lines.Add($"Atlandı (zaten vardı): {Fmt.Count(s.FilesSkipped)} dosya, {Fmt.Bytes(s.BytesSkipped)}");
        if (s.Errors > 0)
        {
            lines.Add($"Yazılamayan: {Fmt.Count(s.Errors)}");
            lines.AddRange(s.ErrorLines());
        }
        if (session.Broken > 0)
            lines.Add("Bağlantı yarıda koptu; gönderen yeniden gönderirse kalan dosyalar tamamlanır.");
        return lines;
    }
}
