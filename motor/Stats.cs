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
        if (total > shown)
            yield return Lang.T($"  ... ve {Fmt.Count(total - shown)} hata daha", $"  ... and {Fmt.Count(total - shown)} more errors");
    }
}

/// <summary>Sayı, boyut ve süre yazımı; seçili dile göre (Türkçede ondalık virgül ve "sn", İngilizcede nokta ve "s").</summary>
static class Fmt
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR"), En = CultureInfo.GetCultureInfo("en-US");

    public static CultureInfo Culture => Lang.English ? En : Tr;

    public static string Count(long n) => n.ToString("N0", Culture);

    /// <summary>"1.250 dosya" / "1,250 files" (İngilizcede tekil: "1 file").</summary>
    public static string Files(long n) => Lang.T($"{Count(n)} dosya", n == 1 ? "1 file" : $"{Count(n)} files");

    public static string Bytes(long b) => b switch
    {
        >= 1L << 30 => (b / (double)(1L << 30)).ToString("N2", Culture) + " GB",
        >= 1L << 20 => (b / (double)(1L << 20)).ToString("N1", Culture) + " MB",
        >= 1L << 10 => (b / (double)(1L << 10)).ToString("N0", Culture) + " KB",
        _ => b + " B",
    };

    public static string Duration(TimeSpan t) =>
        t.TotalSeconds < 60
            ? t.TotalSeconds.ToString("N1", Culture) + Lang.T(" sn", " s")
            : Lang.T($"{(int)t.TotalMinutes} dk {t.Seconds} sn", $"{(int)t.TotalMinutes} min {t.Seconds} s");

    public static string Rate(long bytes, TimeSpan t) => Bytes((long)(bytes / Math.Max(0.001, t.TotalSeconds))) + PerSecond;

    /// <summary>Hız birimlerinin sonuna eklenen "/sn" ya da "/s".</summary>
    public static string PerSecond => Lang.T("/sn", "/s");

    /// <summary>"dosya/sn" ya da "files/s".</summary>
    public static string FilesPerSecond => Lang.T("dosya/sn", "files/s");
}

/// <summary>Aktarım sonu özet satırları; konsol ve pencereli uygulama aynı metni kullanır.</summary>
static class Report
{
    // Özet satırının bölümleri " | " ile ayrılır; pencereli uygulama alım özetini bu ayırıcıdan satırlara böler.
    public static List<string> Sender(Stats s, SendOutcome o)
    {
        var lines = new List<string>();
        var elapsed = s.Clock.Elapsed;
        long files = s.FilesDone, bytes = s.BytesDone, unwritten = o.Unwritten(s);
        string filesPerSecond = Fmt.Count((long)(files / Math.Max(0.001, elapsed.TotalSeconds)));
        string pace = Lang.T(
            $"süre {Fmt.Duration(elapsed)} | ortalama {Fmt.Rate(bytes, elapsed)}, {filesPerSecond} dosya/sn | {o.Links} bağlantı",
            $"time {Fmt.Duration(elapsed)} | average {Fmt.Rate(bytes, elapsed)}, {filesPerSecond} files/s | {(o.Links == 1 ? "1 connection" : $"{o.Links} connections")}");
        if (unwritten > 0)
        {
            // Alıcının kendi sayımı esas alınır: verisi gitmiş olsa da diske yazılamayan dosya gönderilmiş sayılmaz.
            lines.Add(Lang.T(
                $"ALICI YAZAMADI: gönderilen {Fmt.Count(files)} dosyanın {Fmt.Count(unwritten)} tanesi alıcıda diske yazılamadı. Nedeni alıcının günlüğünde yazar.",
                $"RECEIVER COULD NOT WRITE: {Fmt.Count(unwritten)} of the {Fmt.Files(files)} sent could not be written to disk on the receiver. The receiver's log says why."));
            lines.Add(Lang.T(
                $"Alıcıya yazılan: {Fmt.Count(o.RemoteFiles)} dosya, {Fmt.Bytes(o.RemoteBytes)} | gönderilen veri {Fmt.Bytes(bytes)} | {pace}",
                $"Written by the receiver: {Fmt.Files(o.RemoteFiles)}, {Fmt.Bytes(o.RemoteBytes)} | data sent {Fmt.Bytes(bytes)} | {pace}"));
        }
        else
        {
            lines.Add(Lang.T($"Gönderildi: {Fmt.Count(files)} dosya, {Fmt.Bytes(bytes)} | {pace}", $"Sent: {Fmt.Files(files)}, {Fmt.Bytes(bytes)} | {pace}"));
        }
        if (s.FilesSkipped > 0)
            lines.Add(Lang.T(
                $"Atlandı (alıcıda zaten vardı): {Fmt.Count(s.FilesSkipped)} dosya, {Fmt.Bytes(s.BytesSkipped)}",
                $"Skipped (already on the receiver): {Fmt.Files(s.FilesSkipped)}, {Fmt.Bytes(s.BytesSkipped)}"));
        if (s.Errors > 0)
        {
            lines.Add(Lang.T($"Gönderilemeyen: {Fmt.Count(s.Errors)}", $"Could not be sent: {Fmt.Count(s.Errors)}"));
            lines.AddRange(s.ErrorLines());
        }
        if (unwritten == 0 && o.RemoteErrors > 0)
            lines.Add(Lang.T(
                $"Alıcı {Fmt.Count(o.RemoteErrors)} dosyayı yazamadı; ayrıntı alıcının ekranında.",
                $"The receiver could not write {Fmt.Files(o.RemoteErrors)}; details are on the receiver's screen."));
        if (o.Result == SendResult.Cancelled)
            lines.Add(Lang.T(
                "Durduruldu. Yeniden gönderirsen tamamlanan dosyalar atlanır; yarım kalan dosya baştan gönderilir.",
                "Stopped. If you send again, completed files are skipped; the unfinished file is sent from the start."));
        else if (o.BrokenLinks > 0)
            lines.Add(Lang.T(
                $"Bağlantı koptu ({o.Failure ?? "bilinmeyen neden"}). Yeniden gönderilirse tamamlanan dosyalar atlanır.",
                $"Connection lost ({o.Failure ?? "unknown reason"}). If you send again, completed files are skipped."));
        return lines;
    }

    public static List<string> Receiver(Session session)
    {
        var lines = new List<string>();
        var s = session.Stats;
        var elapsed = s.Clock.Elapsed;
        string filesPerSecond = Fmt.Count((long)(s.FilesDone / Math.Max(0.001, elapsed.TotalSeconds)));
        lines.Add(Lang.T(
            $"Alındı: {Fmt.Count(s.FilesDone)} dosya, {Fmt.Bytes(s.BytesDone)} | süre {Fmt.Duration(elapsed)} | ortalama {Fmt.Rate(s.BytesDone, elapsed)}, {filesPerSecond} dosya/sn",
            $"Received: {Fmt.Files(s.FilesDone)}, {Fmt.Bytes(s.BytesDone)} | time {Fmt.Duration(elapsed)} | average {Fmt.Rate(s.BytesDone, elapsed)}, {filesPerSecond} files/s"));
        if (s.FilesSkipped > 0)
            lines.Add(Lang.T(
                $"Atlandı (zaten vardı): {Fmt.Count(s.FilesSkipped)} dosya, {Fmt.Bytes(s.BytesSkipped)}",
                $"Skipped (already here): {Fmt.Files(s.FilesSkipped)}, {Fmt.Bytes(s.BytesSkipped)}"));
        if (s.Errors > 0)
        {
            lines.Add(Lang.T($"Yazılamayan: {Fmt.Count(s.Errors)}", $"Could not be written: {Fmt.Count(s.Errors)}"));
            lines.AddRange(s.ErrorLines());
        }
        if (session.Broken > 0)
            lines.Add(Lang.T(
                "Bağlantı yarıda koptu; gönderen yeniden gönderirse kalan dosyalar tamamlanır.",
                "The connection dropped midway; the remaining files are completed when the sender sends again."));
        return lines;
    }
}
