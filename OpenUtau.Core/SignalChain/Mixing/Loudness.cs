using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUtau.Core.SignalChain.Mixing {
    // ITU-R BS.1770 / EBU R128 measurements.
    public static class Loudness {
        // Integrated loudness in LUFS, gated; -Infinity when everything is below the absolute gate.
        public static double Integrated(double[][] channels, int sampleRate) {
            int hop = sampleRate / 10;
            int length = channels.Length == 0 ? 0 : channels[0].Length;
            int hops = length / hop;
            var hopEnergy = new double[hops];
            double total = 0;
            foreach (var channel in channels) {
                var weighted = (double[])channel.Clone();
                KWeighting(weighted, sampleRate);
                foreach (double v in weighted) {
                    total += v * v;
                }
                for (int h = 0; h < hops; h++) {
                    double sum = 0;
                    for (int i = h * hop; i < (h + 1) * hop; i++) {
                        sum += weighted[i] * weighted[i];
                    }
                    hopEnergy[h] += sum;
                }
            }
            // 400 ms blocks every 100 ms.
            var blocks = new List<double>();
            for (int b = 0; b + 4 <= hops; b++) {
                blocks.Add((hopEnergy[b] + hopEnergy[b + 1] + hopEnergy[b + 2] + hopEnergy[b + 3]) / (4.0 * hop));
            }
            // A clip shorter than one block is measured whole rather than called silent.
            if (blocks.Count == 0 && length > 0) {
                blocks.Add(total / length);
            }
            double absolute = ToEnergy(-70);
            var gated = blocks.Where(z => z > absolute).ToList();
            if (gated.Count == 0) {
                return double.NegativeInfinity;
            }
            double relative = gated.Average() * Math.Pow(10, -1);
            var final = gated.Where(z => z > relative).ToList();
            return ToLufs(final.Average());
        }

        static double ToLufs(double energy) => -0.691 + 10 * Math.Log10(energy);
        static double ToEnergy(double lufs) => Math.Pow(10, (lufs + 0.691) / 10);

        // The BS.1770 pre-filter and RLB high-pass, derived for any sample rate.
        public static void KWeighting(double[] x, int sampleRate) {
            double f0 = 1681.974450955533, g = 3.999843853973347, q = 0.7071752369554196;
            double k = Math.Tan(Math.PI * f0 / sampleRate);
            double vh = Math.Pow(10, g / 20), vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1 + k / q + k * k;
            Filter(x, (vh + vb * k / q + k * k) / a0, 2 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0,
                2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
            f0 = 38.13547087602444;
            q = 0.5003270373238773;
            k = Math.Tan(Math.PI * f0 / sampleRate);
            a0 = 1 + k / q + k * k;
            Filter(x, 1, -2, 1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
        }

        static void Filter(double[] x, double b0, double b1, double b2, double a1, double a2) {
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
            for (int i = 0; i < x.Length; i++) {
                double y = b0 * x[i] + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1;
                x1 = x[i];
                y2 = y1;
                y1 = y;
                x[i] = y;
            }
        }

        // True peak in dBTP, by 4x oversampling.
        public static double TruePeakDb(double[][] channels) {
            double peak = 0;
            foreach (var channel in channels) {
                var env = TruePeakEnvelope(channel);
                foreach (double v in env) {
                    peak = Math.Max(peak, v);
                }
            }
            return 20 * Math.Log10(peak);
        }

        const int Oversample = 4;
        const int HalfTaps = 16;
        static readonly double[][] phases = MakePhases();

        static double[][] MakePhases() {
            var result = new double[Oversample][];
            for (int p = 0; p < Oversample; p++) {
                result[p] = new double[2 * HalfTaps];
                double frac = (double)p / Oversample;
                for (int j = 0; j < 2 * HalfTaps; j++) {
                    // Tap j weighs x[n - HalfTaps + 1 + j] for the point n + frac.
                    double t = j - HalfTaps + 1 - frac;
                    double sinc = t == 0 ? 1 : Math.Sin(Math.PI * t) / (Math.PI * t);
                    double r = t / HalfTaps;
                    double w = r * r < 1 ? BesselI0(6 * Math.Sqrt(1 - r * r)) / BesselI0(6) : 0;
                    result[p][j] = sinc * w;
                }
                double sum = result[p].Sum();
                for (int j = 0; j < 2 * HalfTaps; j++) {
                    result[p][j] /= sum;
                }
            }
            return result;
        }

        static double BesselI0(double x) {
            double sum = 1, term = 1;
            for (int k = 1; k < 50; k++) {
                term *= x * x / (4.0 * k * k);
                sum += term;
            }
            return sum;
        }

        // For each sample n, the largest magnitude of the signal between n and n+1.
        public static double[] TruePeakEnvelope(double[] x) {
            var env = new double[x.Length];
            for (int n = 0; n < x.Length; n++) {
                double peak = Math.Abs(x[n]);
                for (int p = 1; p < Oversample; p++) {
                    var taps = phases[p];
                    double sum = 0;
                    int first = n - HalfTaps + 1;
                    for (int j = 0; j < taps.Length; j++) {
                        int i = first + j;
                        if (i >= 0 && i < x.Length) {
                            sum += taps[j] * x[i];
                        }
                    }
                    peak = Math.Max(peak, Math.Abs(sum));
                }
                env[n] = peak;
            }
            return env;
        }
    }
}
