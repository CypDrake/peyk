using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Peyk;

readonly record struct FileItem(string Full, string Rel, long Size, long Mtime, bool IsDir);

enum SendResult { Ok, Partial, ConnectFailed, BadCode, Cancelled }

sealed class SendJob
{
    public required string Host { get; init; }
    public int Port { get; init; } = Wire.DefaultPort;
    public required string Code { get; init; }
    public IReadOnlyList<string> Paths { get; init; } = [];
    public int Connections { get; init; } = 8;

    /// <summary>Verilirse bağlantılar bu yerel adresten (yani o ağ arayüzünden) çıkar.</summary>
    public IPAddress? LocalAddress { get; init; }

    /// <summary>Aynı işi başka bir adrese ya da başka bir yerel arayüzden yapacak kopya (yeniden denemeler için).</summary>
    public SendJob With(string host, int port, IPAddress? local) =>
        new() { Host = host, Port = port, Code = Code, Paths = Paths, Connections = Connections, LocalAddress = local };
}

sealed class SendOutcome
{
    public SendResult Result;
    public int Links, BrokenLinks;

    /// <summary>Alıcının kendi sayımı: gerçekten diske yazdığı dosyalar. Yalnızca düzgün kapanan bağlantılardan gelir.</summary>
    public long RemoteFiles, RemoteBytes;

    public long RemoteErrors;
    public string? Failure;

    /// <summary>
    /// Gönderilip alıcıda yazılamayan dosya sayısı. Bağlantı koptuysa ya da gönderim durdurulduysa alıcının
    /// sayımı eksiktir; o durumda 0 döner (bilinmiyor) ve neyin eksik kaldığını sonraki gönderim belirler.
    /// </summary>
    public long Unwritten(Stats stats) =>
        Result is SendResult.Ok or SendResult.Partial && BrokenLinks == 0 ? Math.Max(0, Interlocked.Read(ref stats.FilesDone) - RemoteFiles) : 0;
}

sealed record SpeedResult(long Bytes, double Seconds, int Links)
{
    public double MegabytesPerSecond => Bytes / (double)(1 << 20) / Math.Max(0.001, Seconds);
}

sealed class BadCodeException : Exception;

static class Sender
{
    public static SendOutcome Run(SendJob job, Stats stats, CancellationToken ct = default)
    {
        var outcome = new SendOutcome();
        IPAddress ip;
        try
        {
            ip = Resolve(job.Host);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or InvalidOperationException)
        {
            outcome.Result = SendResult.ConnectFailed;
            outcome.Failure = Lang.T($"Adres çözülemedi: {job.Host}", $"Could not resolve the address: {job.Host}");
            return outcome;
        }

        // Tüm bağlantılar veri akmadan önce açılır; alıcı oturumun bittiğini son bağlantı kapanınca anlar.
        var session = Guid.NewGuid();
        var links = new List<Link>();
        try
        {
            links.Add(Open(ip, job, session, ct));
        }
        catch (OperationCanceledException)
        {
            outcome.Result = SendResult.Cancelled;
            return outcome;
        }
        catch (BadCodeException)
        {
            outcome.Result = SendResult.BadCode;
            return outcome;
        }
        catch (Exception ex) when (IsNetwork(ex))
        {
            outcome.Result = SendResult.ConnectFailed;
            outcome.Failure = Lang.T(
                $"Alıcıya bağlanılamadı ({ip}:{job.Port}): {ex.Message}",
                $"Could not connect to the receiver ({ip}:{job.Port}): {ex.Message}");
            return outcome;
        }

        for (int i = 1; i < job.Connections; i++)
        {
            try
            {
                links.Add(Open(ip, job, session, ct));
            }
            catch (OperationCanceledException)
            {
                links.ForEach(l => l.Dispose());
                outcome.Result = SendResult.Cancelled;
                return outcome;
            }
            catch (Exception ex) when (IsNetwork(ex) || ex is BadCodeException)
            {
                break; // eldeki bağlantılarla devam
            }
        }
        outcome.Links = links.Count;

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Dışarıdan iptalde soketler kapatılır; ağ çağrısında bekleyen iş parçacıkları böyle uyanır.
        using var closeOnCancel = ct.Register(() => links.ForEach(l => l.Dispose()));

        var queue = new BlockingCollection<FileItem>(32768);
        int alive = links.Count, brokenLinks = 0;
        long remoteFiles = 0, remoteBytes = 0, remoteErrors = 0;
        string? firstFailure = null;
        stats.Clock.Restart();
        stats.Started = true;

        var scanner = new Thread(() => Enumerate(job.Paths, queue, stats, cancel.Token)) { IsBackground = true, Name = "tarama" };
        scanner.Start();

        var workers = links.Select((link, i) => new Thread(() =>
        {
            try
            {
                var (files, bytes, errors) = Work(link, queue, stats, cancel.Token);
                Interlocked.Add(ref remoteFiles, files);
                Interlocked.Add(ref remoteBytes, bytes);
                Interlocked.Add(ref remoteErrors, errors);
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                Interlocked.Increment(ref brokenLinks);
                if (ex is not OperationCanceledException) Interlocked.CompareExchange(ref firstFailure, ex.Message, null);
            }
            finally
            {
                link.Dispose();
                // Hiç bağlantı kalmadıysa kuyruğa yazmayı bekleyen taramayı da durdur.
                if (Interlocked.Decrement(ref alive) == 0) cancel.Cancel();
            }
        }) { IsBackground = true, Name = "aktarim" + i }).ToList();

        workers.ForEach(w => w.Start());
        workers.ForEach(w => w.Join());
        scanner.Join();
        stats.Clock.Stop();

        outcome.BrokenLinks = brokenLinks;
        outcome.RemoteFiles = remoteFiles;
        outcome.RemoteBytes = remoteBytes;
        outcome.RemoteErrors = remoteErrors;
        outcome.Failure = firstFailure;
        outcome.Result = ct.IsCancellationRequested ? SendResult.Cancelled
            : stats.Errors == 0 && remoteErrors == 0 && brokenLinks == 0 ? SendResult.Ok
            : SendResult.Partial;
        return outcome;
    }

    /// <summary>Dosya yazmadan, belirtilen süre boyunca veri akıtıp hattın gerçek hızını ölçer.</summary>
    public static SpeedResult SpeedTest(SendJob job, int seconds, CancellationToken ct = default)
    {
        IPAddress ip = Resolve(job.Host);
        var session = Guid.NewGuid();
        var links = new List<Link>();
        try
        {
            for (int i = 0; i < job.Connections; i++) links.Add(Open(ip, job, session, ct));
            using var closeOnCancel = ct.Register(() => links.ForEach(l => l.Dispose()));

            byte[] data = new byte[Wire.Chunk];
            Random.Shared.NextBytes(data);
            long total = 0, deadline = seconds * 1000L;
            var clock = Stopwatch.StartNew();
            var threads = links.Select(link => new Thread(() =>
            {
                try
                {
                    var (r, w) = (link.R, link.W);
                    w.WriteByte(Wire.MsgSpeed);
                    while (clock.ElapsedMilliseconds < deadline)
                    {
                        Wire.WriteI32(w, data.Length);
                        w.Write(data);
                    }
                    Wire.WriteI32(w, 0);
                    w.Flush();
                    Interlocked.Add(ref total, Wire.ReadI64(r)); // alıcının gerçekten aldığı miktar
                    w.WriteByte(Wire.MsgEnd);
                    w.Flush();
                    Wire.ReadI64(r);
                    Wire.ReadI64(r);
                    Wire.ReadI32(r);
                }
                catch (Exception ex) when (IsNetwork(ex) || ex is ObjectDisposedException)
                {
                }
            }) { IsBackground = true, Name = "hiztesti" }).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
            ct.ThrowIfCancellationRequested();
            return new SpeedResult(total, clock.Elapsed.TotalSeconds, links.Count);
        }
        finally
        {
            links.ForEach(l => l.Dispose());
        }
    }

    public static bool IsNetwork(Exception ex) => ex is IOException or SocketException or TimeoutException;

    static IPAddress Resolve(string host) =>
        IPAddress.TryParse(host, out var ip)
            ? ip
            : Dns.GetHostAddresses(host).First(a => a.AddressFamily == AddressFamily.InterNetwork);

    /// <exception cref="OperationCanceledException">Bağlanırken ya da el sıkışırken <paramref name="ct"/> iptal edildi.</exception>
    static Link Open(IPAddress ip, SendJob job, Guid session, CancellationToken ct)
    {
        var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (job.LocalAddress != null) socket.Bind(new IPEndPoint(job.LocalAddress, 0));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(5000);
            socket.ConnectAsync(new IPEndPoint(ip, job.Port), timeout.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            socket.Dispose();
            ct.ThrowIfCancellationRequested(); // süre dolmadı, kullanıcı durdurdu
            throw new TimeoutException(Lang.T("bağlantı zaman aşımına uğradı", "the connection timed out"));
        }
        catch (SocketException ex) when (job.LocalAddress != null &&
            ex.SocketErrorCode is SocketError.AddressNotAvailable or SocketError.NetworkUnreachable or SocketError.HostUnreachable)
        {
            socket.Dispose();
            throw new IOException(Lang.T(
                $"seçili ağdan ({job.LocalAddress}) bu adrese ulaşılamıyor; alıcı başka bir ağda olabilir",
                $"this address cannot be reached from the selected network ({job.LocalAddress}); the receiver may be on another network"));
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        var link = new Link(socket, readBuffer: 64 << 10, writeBuffer: 1 << 20);
        // El sıkışma sırasında durdurulursa, yanıt bekleyen okuma bağlantı kapatılarak uyandırılır.
        using var closeOnCancel = ct.Register(link.Dispose);
        try
        {
            socket.ReceiveTimeout = 15_000;
            var (r, w) = (link.R, link.W);
            w.Write(Wire.Magic);
            w.WriteByte(Wire.Version);
            w.Write(session.ToByteArray());
            w.Flush();

            Span<byte> nonce = stackalloc byte[16];
            r.ReadExactly(nonce);
            w.Write(Wire.Proof(job.Code, nonce, session));
            w.Flush();

            byte status = Wire.ReadU8(r);
            if (status == Wire.AuthBadCode) throw new BadCodeException();
            if (status != Wire.AuthOk)
                throw new IOException(Lang.T("alıcı bağlantıyı kabul etmedi (sürümler farklı olabilir)", "the receiver refused the connection (the versions may differ)"));
            socket.ReceiveTimeout = 120_000;
            return link;
        }
        catch (Exception ex) when (ct.IsCancellationRequested && (IsNetwork(ex) || ex is ObjectDisposedException or BadCodeException))
        {
            link.Dispose();
            throw new OperationCanceledException(ct);
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    static void Enumerate(IReadOnlyList<string> paths, BlockingCollection<FileItem> queue, Stats stats, CancellationToken ct)
    {
        void Add(FileItem item)
        {
            if (item.Rel.Length > Wire.MaxPathChars)
            {
                stats.Error($"{item.Rel[..80]}...: " + Lang.T("yol çok uzun", "the path is too long"));
                return;
            }
            if (!item.IsDir)
            {
                Interlocked.Increment(ref stats.FilesFound);
                Interlocked.Add(ref stats.BytesFound, item.Size);
            }
            queue.Add(item, ct);
        }

        try
        {
            foreach (string raw in paths)
            {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
                if (File.Exists(full))
                {
                    var fi = new FileInfo(full);
                    Add(new FileItem(full, fi.Name, fi.Length, fi.LastWriteTimeUtc.Ticks, false));
                    continue;
                }
                if (!Directory.Exists(full))
                {
                    stats.Error($"{raw}: " + Lang.T("bulunamadı", "not found"));
                    continue;
                }

                // Göreli yollar seçilen klasörün üst klasörüne göre hesaplanır; klasörün kendi adı korunur.
                var dir = new DirectoryInfo(full);
                string? parent = dir.Parent?.FullName;
                int cut = parent == null ? full.Length : parent.Length + (Path.EndsInDirectorySeparator(parent) ? 0 : 1);
                string prefix = parent == null ? full[..1] + "/" : ""; // sürücü kökü: "D:\" -> "D/..."
                if (parent != null) Add(new FileItem(full, dir.Name, -1, dir.LastWriteTimeUtc.Ticks, true));

                var entries = new FileSystemEnumerable<FileItem>(
                    full,
                    (ref FileSystemEntry e) =>
                    {
                        string path = e.ToFullPath();
                        return new FileItem(path, prefix + path[cut..].Replace('\\', '/'),
                            e.IsDirectory ? -1 : e.Length, e.LastWriteTimeUtc.UtcTicks, e.IsDirectory);
                    },
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                {
                    // Bağlantı noktalarının (junction/symlink) içine girilmez; sonsuz döngüyü önler.
                    ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0,
                };
                foreach (var item in entries) Add(item);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stats.Error(Lang.T($"tarama durdu: {ex.Message}", $"the scan stopped: {ex.Message}"));
        }
        finally
        {
            stats.EnumDone = true;
            queue.CompleteAdding();
        }
    }

    /// <returns>Alıcının bu bağlantı için bildirdiği sayım: yazdığı dosya ve bayt, yazamadığı dosya.</returns>
    static (long Files, long Bytes, int Errors) Work(Link link, BlockingCollection<FileItem> queue, Stats stats, CancellationToken ct)
    {
        var (r, w) = (link.R, link.W);
        var batch = new List<FileItem>(Wire.MaxBatchFiles);
        var decisions = new byte[Wire.MaxBatchFiles];
        var pathBuffer = new byte[Wire.MaxPathBytes];
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Wire.Chunk);
        try
        {
            while (queue.TryTake(out var item, Timeout.Infinite, ct))
            {
                batch.Clear();
                batch.Add(item);
                long batchBytes = Math.Max(0, item.Size);
                while (batch.Count < Wire.MaxBatchFiles && batchBytes < Wire.MaxBatchBytes && queue.TryTake(out item))
                {
                    batch.Add(item);
                    batchBytes += Math.Max(0, item.Size);
                }

                w.WriteByte(Wire.MsgBatch);
                Wire.WriteI32(w, batch.Count);
                foreach (var f in batch)
                {
                    int n = Encoding.UTF8.GetBytes(f.Rel, pathBuffer);
                    Wire.WriteU16(w, n);
                    w.Write(pathBuffer, 0, n);
                    Wire.WriteI64(w, f.IsDir ? -1 : f.Size);
                    Wire.WriteI64(w, f.Mtime);
                }
                w.Flush();
                r.ReadExactly(decisions, 0, batch.Count);

                for (int i = 0; i < batch.Count; i++)
                {
                    var f = batch[i];
                    switch (decisions[i])
                    {
                        case Wire.Send:
                            SendFile(w, f, buffer, stats);
                            break;
                        case Wire.Skip:
                            Interlocked.Increment(ref stats.FilesSkipped);
                            Interlocked.Add(ref stats.BytesSkipped, f.Size);
                            break;
                        case Wire.Rejected:
                            stats.Error($"{f.Rel}: " + Lang.T("alıcı bu yolu kabul etmedi", "the receiver rejected this path"));
                            break;
                        case Wire.DirOk:
                            break;
                        default:
                            throw new InvalidDataException(Lang.T("alıcıdan beklenmeyen yanıt", "unexpected reply from the receiver"));
                    }
                }
            }

            w.WriteByte(Wire.MsgEnd);
            w.Flush();
            long files = Wire.ReadI64(r), bytes = Wire.ReadI64(r);
            return (files, bytes, Wire.ReadI32(r));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    static void SendFile(Stream w, in FileItem f, byte[] buffer, Stats stats)
    {
        SafeFileHandle handle;
        long length;
        try
        {
            handle = File.OpenHandle(f.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
            length = RandomAccess.GetLength(handle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            w.WriteByte(0);
            stats.Error($"{f.Rel}: {ex.Message}");
            return;
        }

        using (handle)
        {
            w.WriteByte(1);
            long offset = 0;
            while (offset < length)
            {
                int n;
                try
                {
                    n = RandomAccess.Read(handle, buffer.AsSpan(0, (int)Math.Min(buffer.Length, length - offset)), offset);
                }
                catch (IOException ex)
                {
                    Wire.WriteI32(w, Wire.EndAbort);
                    stats.Error($"{f.Rel}: {ex.Message}");
                    return;
                }
                if (n == 0) break; // dosya bu sırada kısalmış; elimizdekiyle bitir
                Wire.WriteI32(w, n);
                w.Write(buffer, 0, n);
                offset += n;
                Interlocked.Add(ref stats.BytesDone, n);
            }
            Wire.WriteI32(w, Wire.EndOk);
            Interlocked.Increment(ref stats.FilesDone);
        }
    }
}
