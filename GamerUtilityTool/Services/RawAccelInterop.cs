using System.Runtime.InteropServices;
using System.Text;
using GamerUtilityTool.Models;

namespace GamerUtilityTool.Services;

/// <summary>
/// Talks to the loaded Raw Accel driver over its DeviceIoControl channel. It builds the
/// exact byte layout the driver expects (io_base + one modifier_settings profile) and
/// pushes it live — no reboot for curve changes. Only the classic family (Off / Linear /
/// Classic) is serialised, with the accel_union coefficients precomputed in C# exactly as
/// the driver would, because the driver reads those precomputed values directly.
///
/// Safety: the driver validates the buffer length against its own struct size, so a layout
/// mismatch is REJECTED (a harmless no-op) rather than corrupting input. <see cref="Reset"/>
/// writes a 40-byte zeroed base that always restores 1:1 input — the guaranteed escape hatch.
/// </summary>
public static class RawAccelInterop
{
    // CTL_CODE(0x8888, 0x889, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const uint IOCTL_WRITE = 0x88882224;

    private const int SIZEOF_BASE = 40;
    private const int SIZEOF_MODIFIER = 5152;
    private const int TOTAL = SIZEOF_BASE + SIZEOF_MODIFIER; // 5192

    // absolute offsets into the buffer
    private const int PROF = SIZEOF_BASE;
    private const int NAME = PROF + 0;
    private const int DOMAIN = PROF + 512;
    private const int RANGE = PROF + 528;
    private const int ACCEL_X = PROF + 544;
    private const int ACCEL_Y = PROF + 544 + 2184;
    private const int SPEED_ARGS = PROF + 4912;
    private const int OUTPUT_DPI = PROF + 4952;
    private const int YX_RATIO = PROF + 4960;
    private const int ROTATION = PROF + 4984;
    private const int DATA_T = PROF + 5016;
    private const int FLAGS = DATA_T + 0;
    private const int ROT_DIR = DATA_T + 8;
    private const int UNION_X = DATA_T + 24;
    private const int UNION_Y = DATA_T + 80;

    private const double NORMALIZED_DPI = 1000.0;

    /// <summary>Pushes the current curve to the driver. Returns null on success, else a message.</summary>
    public static string? Apply(AppConfig c)
    {
        try
        {
            if (!RawAccelDriverService.DeviceReachable())
                return "Driver is not loaded yet (a restart is required after install).";

            byte[] buf = BuildBuffer(c);
            return IoWrite(buf);
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Clears the driver back to 1:1 input (safe, minimal 40-byte write).</summary>
    public static string? Reset()
    {
        try
        {
            if (!RawAccelDriverService.DeviceReachable()) return null;
            return IoWrite(new byte[SIZEOF_BASE]); // modifier_data_size = 0 → driver clears everything
        }
        catch (Exception ex) { return ex.Message; }
    }

    // ------------------------------------------------------------------ buffer

    private static byte[] BuildBuffer(AppConfig c)
    {
        var b = new byte[TOTAL];

        // io_base: one modifier profile, no per-device overrides.
        BitConverter.GetBytes(1u).CopyTo(b, 32); // modifier_data_size
        BitConverter.GetBytes(0u).CopyTo(b, 36); // device_data_size

        // profile.name = "default"
        byte[] name = Encoding.Unicode.GetBytes("default");
        Array.Copy(name, 0, b, NAME, name.Length);

        // anisotropy weights
        PutD(b, DOMAIN, c.MouseDomainX); PutD(b, DOMAIN + 8, c.MouseDomainY);
        PutD(b, RANGE, c.MouseRangeX); PutD(b, RANGE + 8, c.MouseRangeY);

        var curve = MouseAccelMath.ClassicCurve.Build(c);
        bool off = curve.IsOff;

        FillAccelArgs(b, ACCEL_X, c, off);
        FillAccelArgs(b, ACCEL_Y, c, off);

        // speed_args
        b[SPEED_ARGS] = (byte)(c.MouseWhole ? 1 : 0);
        PutD(b, SPEED_ARGS + 8, c.MouseLpNorm);

        // output dpi = sens multiplier * normalized; y/x ratio
        PutD(b, OUTPUT_DPI, c.MouseSensMultiplier * NORMALIZED_DPI);
        PutD(b, YX_RATIO, c.MouseYxRatio);
        PutD(b, YX_RATIO + 8, 1.0); // lr_output_dpi_ratio
        PutD(b, YX_RATIO + 16, 1.0); // ud_output_dpi_ratio
        PutD(b, ROTATION, c.MouseRotation);

        // modifier_flags
        bool applyRotate = c.MouseRotation != 0;
        bool dirWeight = c.MouseWhole && c.MouseRangeX != c.MouseRangeY;
        b[FLAGS + 0] = (byte)(applyRotate ? 1 : 0);
        b[FLAGS + 1] = (byte)(dirWeight ? 1 : 0); // compute_ref_angle
        b[FLAGS + 4] = (byte)(dirWeight ? 1 : 0); // apply_directional_weight

        // rot_direction = { cos, sin }
        double rad = c.MouseRotation * Math.PI / 180.0;
        PutD(b, ROT_DIR, Math.Cos(rad)); PutD(b, ROT_DIR + 8, Math.Sin(rad));

        // accel_union coefficients (classic), precomputed exactly like the driver expects
        if (!off)
        {
            FillClassicUnion(b, UNION_X, c, curve);
            FillClassicUnion(b, UNION_Y, c, curve);
        }
        return b;
    }

    private static void FillAccelArgs(byte[] b, int o, AppConfig c, bool off)
    {
        // mode: classic = 0, noaccel = 6
        BitConverter.GetBytes(off ? 6 : 0).CopyTo(b, o + 0);
        b[o + 4] = (byte)(c.MouseGain ? 1 : 0);
        PutD(b, o + 8, c.MouseInputOffset);   // input_offset
        PutD(b, o + 24, c.MouseAcceleration); // acceleration
        PutD(b, o + 40, 1.0);                 // gamma
        PutD(b, o + 48, 1.5);                 // motivity
        PutD(b, o + 56, string.Equals(c.MouseAccelMode, "Classic", StringComparison.OrdinalIgnoreCase)
            ? Math.Max(1.0001, c.MouseExponent) : 2.0); // exponent_classic
        PutD(b, o + 64, 1.0);                 // scale
        PutD(b, o + 104, 0.0);                // cap.x
        PutD(b, o + 112, c.MouseCapOutput);   // cap.y (output cap)
        BitConverter.GetBytes(2).CopyTo(b, o + 120); // cap_mode = out
    }

    private static void FillClassicUnion(byte[] b, int o, AppConfig c, MouseAccelMath.ClassicCurve curve)
    {
        if (c.MouseGain)
        {
            // classic<GAIN>: accel_raised, cap{x,y}, constant, sign
            PutD(b, o + 0, curve.AccelRaised);
            PutD(b, o + 8, Clamp(curve.CapX));
            PutD(b, o + 16, Clamp(curve.CapY));
            PutD(b, o + 24, curve.Constant);
            PutD(b, o + 32, curve.Sign);
        }
        else
        {
            // classic<LEGACY>: accel_raised, cap, sign
            PutD(b, o + 0, curve.AccelRaised);
            PutD(b, o + 8, Clamp(curve.LegacyCap));
            PutD(b, o + 16, curve.Sign);
        }
    }

    private static double Clamp(double v) => double.IsInfinity(v) || v == double.MaxValue ? double.MaxValue : v;

    private static void PutD(byte[] b, int offset, double value) => BitConverter.GetBytes(value).CopyTo(b, offset);

    // ------------------------------------------------------------------ io

    private static string? IoWrite(byte[] buffer)
    {
        IntPtr h = CreateFileW(@"\\.\rawaccel", 0, 0, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0, IntPtr.Zero);
        if (h == new IntPtr(-1)) return "Could not open the driver handle.";
        try
        {
            bool ok = DeviceIoControl(h, IOCTL_WRITE, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
            return ok ? null : $"DeviceIoControl failed ({Marshal.GetLastWin32Error()}).";
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr device, uint code, byte[] inBuf, uint inSize,
        IntPtr outBuf, uint outSize, out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
