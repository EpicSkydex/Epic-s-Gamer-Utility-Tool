using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace GamerUtilityTool.Services;

/// <summary>Result of a hardware benchmark run (raw throughput + 0..n relative scores).</summary>
public sealed class BenchResult
{
    public double CpuRaw { get; init; }   // Mops/s
    public double MemRaw { get; init; }   // GB/s
    public double DiskRaw { get; init; }  // MB/s
    public int CpuScore { get; init; }
    public int MemScore { get; init; }
    public int DiskScore { get; init; }
    public int TotalScore { get; init; }
}

/// <summary>
/// A quick, self-contained CPU / memory / disk micro-benchmark (modelled on Krypt's).
/// Runs entirely on a worker thread and reports phase + progress so the UI stays live.
/// Scores are relative to a mid-range reference, so ~100 = a solid modern PC.
/// </summary>
public static class BenchmarkService
{
    private const double RefCpuMops = 60.0;
    private const double RefMemGBs = 10.0;
    private const double RefDiskMBs = 1500.0;

    public static Task<BenchResult> RunAsync(IProgress<(string phase, double pct)> progress) => Task.Run(() =>
    {
        progress.Report(("Testing CPU...", 0.03));
        double cpu = BenchCpu(frac => progress.Report(("Testing CPU...", 0.03 + frac * 0.6)));

        progress.Report(("Testing memory...", 0.66));
        double mem = BenchMemory();

        progress.Report(("Testing disk...", 0.84));
        double disk = BenchDisk();

        progress.Report(("Done", 1.0));

        int cpuScore = Score(cpu, RefCpuMops);
        int memScore = Score(mem, RefMemGBs);
        int diskScore = Score(disk, RefDiskMBs);
        return new BenchResult
        {
            CpuRaw = cpu, MemRaw = mem, DiskRaw = disk,
            CpuScore = cpuScore, MemScore = memScore, DiskScore = diskScore,
            TotalScore = (cpuScore + memScore + diskScore) / 3,
        };
    });

    private static int Score(double raw, double reference) =>
        (int)Math.Round(Math.Max(0, raw) / reference * 100.0);

    private static double BenchCpu(Action<double> onProgress)
    {
        const long budgetMs = 1500;
        const int chunk = 2_000_000;
        double acc = 1.0;
        long ops = 0;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < budgetMs)
        {
            // acc stays bounded (sqrt) so no overflow / risky casts; still data-dependent
            // so the JIT can't elide the loop.
            for (int i = 0; i < chunk; i++)
                acc = Math.Sqrt(acc + i * 1.0001) * 0.5 + (i & 7);
            ops += chunk;
            onProgress(Math.Min(1.0, sw.ElapsedMilliseconds / (double)budgetMs));
        }
        sw.Stop();
        if (acc < 0 || double.IsNaN(acc)) ops = 0;
        double ms = sw.Elapsed.TotalMilliseconds;
        return ms > 0 ? ops / 1000.0 / ms : 0;  // Mops/s
    }

    private static double BenchMemory()
    {
        const long budgetMs = 700;
        int len = 8_000_000;
        double[] src, dst;
        try { src = new double[len]; dst = new double[len]; }
        catch { len = 1_000_000; src = new double[len]; dst = new double[len]; }
        for (int i = 0; i < len; i++) src[i] = i * 1.5;

        long bytes = 0;
        long bytesPerPass = (long)len * sizeof(double);
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < budgetMs)
        {
            Array.Copy(src, dst, len);
            src[0] = dst[len - 1] + 1;
            bytes += bytesPerPass;
        }
        sw.Stop();
        return bytes / (1024.0 * 1024.0 * 1024.0) / sw.Elapsed.TotalSeconds; // GB/s
    }

    private static double BenchDisk()
    {
        const int sizeMb = 64;
        byte[] buf = new byte[sizeMb * 1024 * 1024];
        RandomNumberGenerator.Fill(buf);
        string file = Path.Combine(Path.GetTempPath(), $"gut-bench-{Guid.NewGuid():N}.bin");

        double writeMBs = 0, readMBs = 0;
        try
        {
            var sw = Stopwatch.StartNew();
            using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.WriteThrough))
            {
                fs.Write(buf, 0, buf.Length);
                fs.Flush(true);
            }
            sw.Stop();
            writeMBs = sizeMb / sw.Elapsed.TotalSeconds;

            sw.Restart();
            byte[] read = File.ReadAllBytes(file);
            sw.Stop();
            if (read.Length == buf.Length) readMBs = sizeMb / sw.Elapsed.TotalSeconds;
        }
        catch { /* disk full / locked — return whatever we measured */ }
        finally { try { File.Delete(file); } catch { } }

        return (writeMBs + readMBs) / 2.0;
    }
}
