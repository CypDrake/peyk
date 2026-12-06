using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace Peyk;

/// <summary>
/// Ağ olmadan disk hızını ölçen iç komut; darboğaz ararken kullanılır.
///   peyk-konsol olc yaz &lt;klasör&gt; &lt;adet&gt; &lt;iş parçacığı&gt; [tarih yaz: 1/0]
///   peyk-konsol olc oku &lt;klasör&gt; &lt;iş parçacığı&gt;
/// </summary>
static class Bench
{
    public static int Run(ReadOnlySpan<string> args)
    {
        if (args.Length >= 4 && args[0] is "yaz" or "write")
            return Write(args[1], int.Parse(args[2]), int.Parse(args[3]), args.Length < 5 || args[4] != "0");
        if (args.Length >= 3 && args[0] is "oku" or "read")
            return Read(args[1], int.Parse(args[2]));
        Console.WriteLine(Lang.T(
            "peyk-konsol olc yaz <klasör> <adet> <iş parçacığı> [1/0] | peyk-konsol olc oku <klasör> <iş parçacığı>",
            "peyk-konsol bench write <folder> <count> <threads> [1/0] | peyk-konsol bench read <folder> <threads>"));
        return 64;
    }

    static int Write(string root, int count, int threads, bool setTime)
    {
        var data = new byte[24 * 1024];
        new Random(1).NextBytes(data);
        var stamp = DateTime.UtcNow.AddDays(-30);
        int next = -1;
        var clock = Stopwatch.StartNew();
        Parallel(threads, () =>
        {
            string? currentDir = null;
            int i;
            while ((i = Interlocked.Increment(ref next)) < count)
            {
                string dir = Path.Combine(root, "k" + (i / 100));
                if (dir != currentDir)
                {
                    Directory.CreateDirectory(dir);
                    currentDir = dir;
                }
                using SafeFileHandle handle = File.OpenHandle(Path.Combine(dir, "d" + i + ".bin"), FileMode.Create, FileAccess.Write, FileShare.None);
                RandomAccess.Write(handle, data, 0);
                if (setTime) File.SetLastWriteTimeUtc(handle, stamp);
            }
        });
        Report(Lang.T("yazma", "write"), count, (long)count * data.Length, clock.Elapsed, threads);
        return 0;
    }

    static int Read(string root, int threads)
    {
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        int next = -1;
        long bytes = 0;
        var clock = Stopwatch.StartNew();
        Parallel(threads, () =>
        {
            var buffer = new byte[Wire.Chunk];
            int i;
            while ((i = Interlocked.Increment(ref next)) < files.Length)
            {
                using SafeFileHandle handle = File.OpenHandle(files[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
                long length = RandomAccess.GetLength(handle), offset = 0;
                while (offset < length)
                {
                    int n = RandomAccess.Read(handle, buffer, offset);
                    if (n == 0) break;
                    offset += n;
                }
                Interlocked.Add(ref bytes, offset);
            }
        });
        Report(Lang.T("okuma", "read"), files.Length, bytes, clock.Elapsed, threads);
        return 0;
    }

    static void Parallel(int threads, Action body)
    {
        var workers = Enumerable.Range(0, threads).Select(_ => new Thread(() => body())).ToList();
        workers.ForEach(t => t.Start());
        workers.ForEach(t => t.Join());
    }

    static void Report(string what, int files, long bytes, TimeSpan elapsed, int threads)
    {
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        string threadCount = Lang.T($"{threads} iş parçacığı", threads == 1 ? "1 thread" : $"{threads} threads");
        Console.WriteLine($"{what}: {threadCount} | {Fmt.Files(files)}, {Fmt.Bytes(bytes)} | {Fmt.Duration(elapsed)} | " +
                          $"{Fmt.Count((long)(files / elapsed.TotalSeconds))} {Fmt.FilesPerSecond}, {Fmt.Rate(bytes, elapsed)} | CPU {Fmt.Duration(cpu)}");
    }
}
