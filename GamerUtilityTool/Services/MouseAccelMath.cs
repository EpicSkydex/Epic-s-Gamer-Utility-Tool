using GamerUtilityTool.Models;

namespace GamerUtilityTool.Services;

/// <summary>
/// A faithful C# reimplementation of Raw Accel's "classic" acceleration curve — enough
/// to (a) draw the Sensitivity/Velocity/Gain charts exactly like the original and
/// (b) precompute the coefficients the kernel driver expects. Only the Off / Linear /
/// Classic modes are modelled (Linear = classic with exponent locked to 2), which are
/// the fully wired v1 set. The formulas are ported from the public Raw Accel algorithm;
/// verified against the reference charts (accel 0.02 + output cap 1.5 → knee at 12.5).
/// </summary>
public static class MouseAccelMath
{
    /// <summary>Precomputed coefficients of the classic gain curve for a given parameter set.</summary>
    public sealed class ClassicCurve
    {
        public bool Gain;
        public double Acceleration;
        public double Exponent;
        public double InputOffset;
        public double CapOutput;      // sensitivity ceiling (0 = uncapped)
        public double SensMultiplier; // flat output scale

        // classic<GAIN> coefficients (exposed so the driver interop can fill the union).
        private double _accelRaised;
        private double _capX = double.MaxValue;
        private double _capY = double.MaxValue;
        private double _constant;
        private double _sign = 1;

        public bool IsOff { get; private set; }
        public double AccelRaised => _accelRaised;
        public double CapX => _capX;
        public double CapY => _capY;
        public double Constant => _constant;
        public double Sign => _sign;
        /// <summary>Legacy-curve output-delta ceiling (classic&lt;LEGACY&gt; single cap value).</summary>
        public double LegacyCap => CapOutput > 0 ? Math.Abs(CapOutput - 1) : double.MaxValue;

        public static ClassicCurve Build(AppConfig c)
        {
            bool off = string.Equals(c.MouseAccelMode, "Off", StringComparison.OrdinalIgnoreCase);
            var curve = new ClassicCurve
            {
                Gain = c.MouseGain,
                Acceleration = off ? 0 : Math.Max(0, c.MouseAcceleration),
                Exponent = string.Equals(c.MouseAccelMode, "Classic", StringComparison.OrdinalIgnoreCase)
                    ? Math.Max(1.0001, c.MouseExponent) : 2.0,
                InputOffset = Math.Max(0, c.MouseInputOffset),
                CapOutput = Math.Max(0, c.MouseCapOutput),
                SensMultiplier = c.MouseSensMultiplier <= 0 ? 1 : c.MouseSensMultiplier,
            };
            curve.Precompute(off);
            return curve;
        }

        private void Precompute(bool off)
        {
            IsOff = off;
            if (off) { _accelRaised = 0; _capX = _capY = double.MaxValue; _constant = 0; return; }

            _accelRaised = Math.Pow(Acceleration, Exponent - 1);
            _capX = double.MaxValue;
            _capY = double.MaxValue;
            _constant = 0;
            _sign = 1;

            if (CapOutput > 0)
            {
                double capY = CapOutput - 1;
                if (capY == 0) { _capX = 0; _capY = 0; }
                else
                {
                    if (capY < 0) { capY = -capY; _sign = -_sign; }
                    _capY = capY;
                    _capX = GainInverse(capY, Acceleration, Exponent, InputOffset);
                    _constant = (BaseFn(_capX) - capY) * _capX;
                }
            }
        }

        private double BaseFn(double x) => _accelRaised * Math.Pow(x - InputOffset, Exponent) / x;

        private static double GainInverse(double y, double accel, double power, double offset)
            => (accel * offset + Math.Pow(y / power, 1 / (power - 1))) / accel;

        /// <summary>Sensitivity (ratio of output to input) at the given input speed.</summary>
        public double Sensitivity(double x)
        {
            if (Acceleration <= 0 && CapOutput <= 0) return SensMultiplier; // Off
            if (x <= InputOffset || x <= 0) return SensMultiplier;

            double output = x < _capX ? BaseFn(x) : _constant / x + _capY;
            double sens = _sign * output + 1;
            return sens * SensMultiplier;
        }
    }

    /// <summary>A single (x,y) chart point in data space.</summary>
    public readonly record struct Sample(double X, double Y);

    /// <summary>Samples the three charts over [0, maxInput]. Velocity = x·sens; Gain = dVelocity/dx.</summary>
    public static (List<Sample> sens, List<Sample> vel, List<Sample> gain) SampleCharts(
        AppConfig c, double maxInput = 30, int steps = 240)
    {
        var curve = ClassicCurve.Build(c);
        var sens = new List<Sample>(steps + 1);
        var vel = new List<Sample>(steps + 1);
        var gain = new List<Sample>(steps + 1);

        double dx = maxInput / steps;
        double prevX = 0, prevV = 0;
        bool first = true;

        for (int i = 0; i <= steps; i++)
        {
            double x = i * dx;
            double s = curve.Sensitivity(x);
            double v = x * s;
            sens.Add(new Sample(x, s));
            vel.Add(new Sample(x, v));

            if (first) { gain.Add(new Sample(x, s)); first = false; }
            else
            {
                double g = x > prevX ? (v - prevV) / (x - prevX) : s;
                gain.Add(new Sample(x, g));
            }
            prevX = x; prevV = v;
        }
        return (sens, vel, gain);
    }
}
