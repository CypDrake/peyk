namespace Peyk;

/// <summary>Konsolda tek satırlık canlı ilerleme. Çıktı yönlendirilmişse sessiz kalır.</summary>
sealed class ConsoleProgress : IDisposable
{
    readonly Stats _s;
    readonly bool _showTotals;
    readonly Thread? _thread;
    readonly ManualResetEventSlim _stop = new();

    public ConsoleProgress(Stats stats, bool showTotals)
    {
        _s = stats;
        _showTotals = showTotals;
        if (Console.IsOutputRedirected) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "ilerleme" };
        _thread.Start();
    }

    void Loop()
    {
        long lastBytes = 0, lastFiles = 0;
        double lastT = 0, byteRate = 0, fileRate = 0;
        while (!_stop.Wait(500))
        {
            double t = _s.Clock.Elapsed.TotalSeconds;
            long bytes = Interlocked.Read(ref _s.BytesDone), files = Interlocked.Read(ref _s.FilesDone);
            double dt = Math.Max(0.001, t - lastT);
            double curBytes = (bytes - lastBytes) / dt, curFiles = (files - lastFiles) / dt;
            byteRate = lastT == 0 ? curBytes : (byteRate + curBytes) / 2;
            fileRate = lastT == 0 ? curFiles : (fileRate + curFiles) / 2;
            (lastBytes, lastFiles, lastT) = (bytes, files, t);

            string line;
            if (_showTotals)
            {
                long handled = files + Interlocked.Read(ref _s.FilesSkipped);
                long handledBytes = bytes + Interlocked.Read(ref _s.BytesSkipped);
                string plus = _s.EnumDone ? "" : "+";
                line = $"  {Fmt.Count(handled)}/{Fmt.Count(Interlocked.Read(ref _s.FilesFound))}{plus} {Lang.T("dosya", "files")} | " +
                       $"{Fmt.Bytes(handledBytes)}/{Fmt.Bytes(Interlocked.Read(ref _s.BytesFound))}{plus} | " +
                       $"{Fmt.Bytes((long)byteRate)}{Fmt.PerSecond} | {Fmt.Count((long)fileRate)} {Fmt.FilesPerSecond}";
            }
            else
            {
                line = $"  {Fmt.Files(files)} | {Fmt.Bytes(bytes)} | {Fmt.Bytes((long)byteRate)}{Fmt.PerSecond} | {Fmt.Count((long)fileRate)} {Fmt.FilesPerSecond}";
            }
            Write(line);
        }
    }

    static void Write(string line)
    {
        int width = 100;
        try
        {
            width = Math.Max(20, Console.WindowWidth - 1);
        }
        catch (IOException)
        {
        }
        if (line.Length > width) line = line[..width];
        Console.Write("\r" + line.PadRight(width));
    }

    public void Dispose()
    {
        _stop.Set();
        if (_thread == null) return;
        _thread.Join();
        Write("");
        Console.Write("\r");
    }
}
