using System.Runtime.InteropServices;

namespace GamerUtilityTool.Services;

/// <summary>
/// Per-logical-core CPU usage via <c>NtQuerySystemInformation</c> — no PerformanceCounter
/// dependency and very light, which suits the lean Server OSD. Usage is computed from the
/// idle/kernel/user time deltas between two <see cref="Sample"/> calls.
/// </summary>
public sealed class CpuCoreSampler
{
    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcPerfInfo
    {
        public long IdleTime;
        public long KernelTime;   // includes IdleTime
        public long UserTime;
        public long DpcTime;
        public long InterruptTime;
        public uint InterruptCount;
    }

    private const int SystemProcessorPerformanceInformation = 8;

    public int CoreCount { get; } = Math.Max(1, Environment.ProcessorCount);

    private readonly long[] _prevIdle;
    private readonly long[] _prevTotal;

    public CpuCoreSampler()
    {
        _prevIdle = new long[CoreCount];
        _prevTotal = new long[CoreCount];
    }

    /// <summary>Per-core usage 0–100. The first call seeds the baseline and returns zeros.</summary>
    public double[] Sample()
    {
        var result = new double[CoreCount];
        int size = Marshal.SizeOf<ProcPerfInfo>();
        IntPtr buffer = Marshal.AllocHGlobal(size * CoreCount);
        try
        {
            if (NtQuerySystemInformation(SystemProcessorPerformanceInformation, buffer, size * CoreCount, out _) != 0)
                return result;

            for (int i = 0; i < CoreCount; i++)
            {
                ProcPerfInfo info = Marshal.PtrToStructure<ProcPerfInfo>(buffer + i * size);
                long idle = info.IdleTime;
                long total = info.KernelTime + info.UserTime; // KernelTime already includes idle

                long idleDelta = idle - _prevIdle[i];
                long totalDelta = total - _prevTotal[i];
                _prevIdle[i] = idle;
                _prevTotal[i] = total;

                if (totalDelta > 0)
                    result[i] = Math.Clamp((1.0 - (double)idleDelta / totalDelta) * 100.0, 0, 100);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return result;
    }
}
