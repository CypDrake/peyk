using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Peyk;

/// <summary>Bir gönderimin tüm bağlantılarının paylaştığı durum.</summary>
sealed class Session(string remote, string root)
{
    public readonly string Remote = remote;

    /// <summary>Bu oturumun yazdığı kök klasör; sonu ayırıcıyla biter.</summary>
    public readonly string Root = root;

    public readonly Stats Stats = new();

    /// <summary>Klasör yolu -> bu oturumda biz mi oluşturduk. Yeni oluşturulan klasörde "dosya zaten var mı" denetimi atlanır.</summary>
    public readonly ConcurrentDictionary<string, bool> Dirs = new(StringComparer.OrdinalIgnoreCase);

    public int Connections, Broken;
    public volatile bool IsSpeedTest;

    /// <summary>Arayüzün oturuma iliştirdiği nesne (ör. konsoldaki ilerleme satırı).</summary>
    public object? Tag { get; set; }
}

/// <summary>Gelen aktarımları dinler. Olaylar arka plan iş parçacıklarından tetiklenir.</summary>
sealed class ReceiverHost(string root, string code, int port = Wire.DefaultPort) : IDisposable
{
    readonly record struct Entry(string Rel, string Full, long Size, long Mtime, byte Decision);

    sealed class LinkTotals
    {
        public long Files, Bytes;
        public int Errors;
    }

    /// <summary>Şu an yazılmakta olan bir dosya ve onu yazan bağlantı.</summary>
    sealed class WriteSlot(string path, Session session, Link link)
    {
        public readonly string Path = path;
        public readonly Session Session = session;
        public readonly Link Link = link;
        public readonly ManualResetEventSlim Released = new();
    }

    const long PreallocateFrom = 8L << 20;

    readonly Dictionary<string, WriteSlot> _writing = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Guid, Session> _sessions = [];
    readonly object _gate = new();
    int _badCodes;
    string _root = Normalize(root);
    TcpListener? _listener;
    Socket? _responder;

    public int Port { get; } = port;
    public string Code { get; set; } = code;

    /// <summary>Kayıt klasörü; değişiklik bir sonraki gönderimden itibaren geçerli olur.</summary>
    public string Root
    {
        get => _root;
        set => _root = Normalize(value);
    }

    public bool Running => _listener != null;
    public bool Discoverable => _responder != null;

    public event Action<Session>? SessionStarted;
    public event Action<Session>? SessionEnded;
    public event Action<string>? BadCodeAttempt;

    static string Normalize(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;

    /// <exception cref="SocketException">Port kullanımdaysa.</exception>
    public void Start(IPAddress bind)
    {
        Directory.CreateDirectory(_root);
        var listener = new TcpListener(bind, Port);
        listener.Start(64);
        _listener = listener;
        _responder = Discovery.StartResponder(bind, Port);
        new Thread(() =>
        {
            while (true)
            {
                Socket socket;
                try
                {
                    socket = listener.AcceptSocket();
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    return; // Stop çağrıldı
                }
                new Thread(() => Handle(socket)) { IsBackground = true, Name = "alim" }.Start();
            }
        }) { IsBackground = true, Name = "kabul" }.Start();
    }

    public void Stop()
    {
        _listener?.Stop();
        _listener = null;
        _responder?.Dispose();
        _responder = null;
    }

    public void Dispose() => Stop();

    void Handle(Socket socket)
    {
        string remote = (socket.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
        using var link = new Link(socket, readBuffer: 1 << 20, writeBuffer: 64 << 10);
        Session? session = null;
        Guid id = default;
        bool clean = false;
        try
        {
            socket.ReceiveTimeout = 10_000; // kimliği doğrulanmamış bağlantı uzun süre açık tutulmaz
            if (!Authenticate(link, remote, out id)) return;
            socket.ReceiveTimeout = 120_000;

            session = Join(id, remote);
            Serve(session, link);
            clean = true;
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException or ObjectDisposedException)
        {
            // ObjectDisposedException: bağlantıyı, aynı dosyayı yeniden gönderen yeni bir oturum kapattı (bkz. Acquire).
        }
        finally
        {
            if (session != null) Leave(id, session, clean);
        }
    }

    bool Authenticate(Link link, string remote, out Guid session)
    {
        var (r, w) = (link.R, link.W);
        Span<byte> hello = stackalloc byte[4 + 1 + 16];
        r.ReadExactly(hello);
        session = new Guid(hello[5..]);
        if (!hello[..4].SequenceEqual(Wire.Magic)) return false;

        Span<byte> nonce = stackalloc byte[16];
        RandomNumberGenerator.Fill(nonce);
        w.Write(nonce);
        w.Flush();

        Span<byte> proof = stackalloc byte[32];
        r.ReadExactly(proof);
        byte status = hello[4] != Wire.Version ? Wire.AuthBadVersion
            : CryptographicOperations.FixedTimeEquals(proof, Wire.Proof(Code, nonce, session)) ? Wire.AuthOk
            : Wire.AuthBadCode;

        if (status == Wire.AuthBadCode)
        {
            // Her yanlış denemede yanıt gecikir; kod tahminini yavaşlatır.
            Thread.Sleep(Math.Min(5000, 250 * Interlocked.Increment(ref _badCodes)));
            BadCodeAttempt?.Invoke(remote);
        }
        w.WriteByte(status);
        w.Flush();
        return status == Wire.AuthOk;
    }

    Session Join(Guid id, string remote)
    {
        Session? created = null;
        Session session;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out session!))
            {
                session = created = new Session(remote, _root);
                _sessions[id] = session;
            }
            session.Connections++;
        }
        if (created != null)
        {
            Directory.CreateDirectory(created.Root);
            SessionStarted?.Invoke(created);
        }
        return session;
    }

    void Leave(Guid id, Session session, bool clean)
    {
        lock (_gate)
        {
            if (!clean) session.Broken++;
            if (--session.Connections > 0) return;
            _sessions.Remove(id);
        }
        session.Stats.Clock.Stop();
        SessionEnded?.Invoke(session);
    }

    void Serve(Session session, Link link)
    {
        var (r, w) = (link.R, link.W);
        var totals = new LinkTotals();
        var entries = new Entry[Wire.MaxBatchFiles];
        var decisions = new byte[Wire.MaxBatchFiles];
        var pathBuffer = new byte[Wire.MaxPathBytes];
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Wire.Chunk);
        try
        {
            while (true)
            {
                byte message = Wire.ReadU8(r);
                if (message == Wire.MsgEnd)
                {
                    Wire.WriteI64(w, totals.Files);
                    Wire.WriteI64(w, totals.Bytes);
                    Wire.WriteI32(w, totals.Errors);
                    w.Flush();
                    return;
                }
                if (message == Wire.MsgSpeed)
                {
                    session.IsSpeedTest = true;
                    long received = 0;
                    while (true)
                    {
                        int n = Wire.ReadI32(r);
                        if (n <= 0) break;
                        if (n > Wire.Chunk) throw new InvalidDataException();
                        r.ReadExactly(buffer, 0, n);
                        received += n;
                    }
                    Wire.WriteI64(w, received);
                    w.Flush();
                    continue;
                }
                if (message != Wire.MsgBatch) throw new InvalidDataException();

                int count = Wire.ReadI32(r);
                if (count <= 0 || count > Wire.MaxBatchFiles) throw new InvalidDataException();
                for (int i = 0; i < count; i++)
                {
                    int pathLength = Wire.ReadU16(r);
                    if (pathLength > Wire.MaxPathBytes) throw new InvalidDataException();
                    r.ReadExactly(pathBuffer, 0, pathLength);
                    string rel = Encoding.UTF8.GetString(pathBuffer, 0, pathLength);
                    long size = Wire.ReadI64(r), mtime = Wire.ReadI64(r);
                    entries[i] = Decide(session, rel, size, mtime, totals);
                    decisions[i] = entries[i].Decision;
                }
                w.Write(decisions, 0, count);
                w.Flush();

                for (int i = 0; i < count; i++)
                    if (decisions[i] == Wire.Send)
                        ReceiveFile(session, link, entries[i], buffer, totals);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    static Entry Decide(Session session, string rel, long size, long mtime, LinkTotals totals)
    {
        if (mtime < 0 || mtime > DateTime.MaxValue.Ticks) mtime = DateTime.UtcNow.Ticks;

        if (!PathGuard.TryResolve(session.Root, rel, out string full))
        {
            totals.Errors++;
            session.Stats.Error($"{rel}: " + Lang.T("geçersiz yol, reddedildi", "invalid path, rejected"));
            return new Entry(rel, "", size, mtime, Wire.Rejected);
        }

        try
        {
            if (size < 0)
            {
                EnsureDirectory(session, full);
                return new Entry(rel, full, size, mtime, Wire.DirOk);
            }

            bool freshDirectory = EnsureDirectory(session, Path.GetDirectoryName(full)!);
            if (!freshDirectory)
            {
                // Boyutu ve değiştirilme tarihi aynı olan dosya yeniden istenmez (yarıda kalan aktarıma devam).
                var existing = new FileInfo(full);
                if (existing.Exists && existing.Length == size &&
                    Math.Abs(existing.LastWriteTimeUtc.Ticks - mtime) <= 2 * TimeSpan.TicksPerSecond)
                {
                    Interlocked.Increment(ref session.Stats.FilesSkipped);
                    Interlocked.Add(ref session.Stats.BytesSkipped, size);
                    return new Entry(rel, full, size, mtime, Wire.Skip);
                }
            }
            return new Entry(rel, full, size, mtime, Wire.Send);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            totals.Errors++;
            session.Stats.Error($"{rel}: {ex.Message}");
            return new Entry(rel, full, size, mtime, Wire.Rejected);
        }
    }

    /// <returns>Klasör bu oturumda yeni oluşturulduysa true.</returns>
    static bool EnsureDirectory(Session session, string directory)
    {
        if (session.Dirs.TryGetValue(directory, out bool fresh)) return fresh;
        if (Directory.Exists(directory))
        {
            session.Dirs[directory] = false;
            return false;
        }
        string? parent = Path.GetDirectoryName(directory);
        if (parent != null && parent.Length >= session.Root.Length - 1) EnsureDirectory(session, parent);
        Directory.CreateDirectory(directory);
        session.Dirs[directory] = true;
        return true;
    }

    /// <summary>
    /// Dosyayı yazma sırasını alır. Dosyayı aynı gönderenin başka bir oturumu tutuyorsa o bağlantı kapatılır ve
    /// dosyayı bırakması beklenir: gönderen bağlantısı koptuğu için yeniden deniyordur, alıcı ise eski bağlantının
    /// öldüğünü henüz fark etmemiştir. Böyle yapılmazsa yeni gönderim "dosya kullanımda" hatasıyla boşa akar.
    /// </summary>
    /// <returns>Sıra alınamadıysa null; neden <paramref name="error"/> içindedir.</returns>
    WriteSlot? Acquire(string path, Session session, Link link, out string? error)
    {
        error = null;
        var mine = new WriteSlot(path, session, link);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            WriteSlot? holder;
            lock (_writing)
            {
                if (!_writing.TryGetValue(path, out holder))
                {
                    _writing[path] = mine;
                    return mine;
                }
            }
            if (holder.Session == session || holder.Session.Remote != session.Remote)
            {
                error = Lang.T("aynı dosya şu an başka bir gönderim tarafından yazılıyor", "another transfer is writing the same file right now");
                return null;
            }
            holder.Link.Dispose(); // eski bağlantının okuması hata verir; yarım dosyasını silip sırayı bırakır
            if (!holder.Released.Wait(10_000)) break;
        }
        error = Lang.T("önceki yarım aktarım dosyayı bırakmadı", "the previous unfinished transfer did not release the file");
        return null;
    }

    void Release(WriteSlot slot)
    {
        lock (_writing)
        {
            if (_writing.TryGetValue(slot.Path, out var current) && current == slot) _writing.Remove(slot.Path);
        }
        slot.Released.Set();
    }

    void ReceiveFile(Session session, Link link, in Entry e, byte[] buffer, LinkTotals totals)
    {
        var r = link.R;
        if (Wire.ReadU8(r) == 0) return; // gönderen dosyayı açamadı; hatayı kendi tarafında bildirir

        // Sıra, dosya kapatılıp (gerekiyorsa) silindikten sonra bırakılır; yerine geçen oturum ancak o zaman dosyayı oluşturur.
        WriteSlot? slot = Acquire(e.Full, session, link, out string? error);
        SafeFileHandle? handle = null;
        bool created = false;
        try
        {
            if (slot != null)
            {
                try
                {
                    // Ön tahsis yalnızca büyük dosyalarda: küçük dosyada fazladan bir çekirdek çağrısı demek.
                    long preallocate = e.Size >= PreallocateFrom ? e.Size : 0;
                    handle = File.OpenHandle(e.Full, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.None, preallocate);
                    created = true;
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    error = ex.Message;
                }
            }

            // Dosya açılamasa da veri akıştan okunup atılmalı; yoksa bağlantı hizasını kaybeder.
            long offset = 0;
            int end;
            while (true)
            {
                int n = Wire.ReadI32(r);
                if (n <= 0)
                {
                    end = n;
                    break;
                }
                if (n > Wire.Chunk) throw new InvalidDataException();
                r.ReadExactly(buffer, 0, n);
                if (handle != null)
                {
                    try
                    {
                        RandomAccess.Write(handle, buffer.AsSpan(0, n), offset);
                    }
                    catch (IOException ex)
                    {
                        error = ex.Message;
                        handle.Dispose();
                        handle = null;
                    }
                }
                offset += n;
                Interlocked.Add(ref session.Stats.BytesDone, n);
            }

            if (handle != null && end == Wire.EndOk)
            {
                // Tarih en son yazılır: yarıda kalan dosyanın tarihi tutmaz, sonraki denemede yeniden gönderilir.
                try
                {
                    File.SetLastWriteTimeUtc(handle, new DateTime(e.Mtime, DateTimeKind.Utc));
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                }
                handle.Dispose();
                handle = null;
                Interlocked.Increment(ref session.Stats.FilesDone);
                totals.Files++;
                totals.Bytes += offset;
                return;
            }

            handle?.Dispose();
            handle = null;
            if (created) TryDelete(e.Full);
            if (error != null)
            {
                totals.Errors++;
                session.Stats.Error($"{e.Rel}: {error}");
            }
        }
        catch
        {
            handle?.Dispose();
            if (created) TryDelete(e.Full);
            throw;
        }
        finally
        {
            if (slot != null) Release(slot);
        }
    }

    static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
        }
    }
}
