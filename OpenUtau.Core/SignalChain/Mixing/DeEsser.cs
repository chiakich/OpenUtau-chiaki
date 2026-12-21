using System;

namespace OpenUtau.Core.SignalChain.Mixing {
    // Split-band de-esser: only the band above the crossover is turned down, and only while it is
    // loud relative to the whole voice, so sibilants are caught and bright vowels are left alone.
    public sealed class DeEsser {
        readonly Biquad lowPass, highPass;
        readonly Biquad.State[,] lowState, highState;
        readonly double attack, release, smooth;
        readonly double thresholdDb, ratio, maxCutDb;
        double highEnv, fullEnv, gain = 1;

        public DeEsser(int sampleRate, int channels = 2, double crossover = 5000, double thresholdDb = -6,
                double ratio = 4, double maxCutDb = 8) {
            // Linkwitz-Riley 4th order: the two bands sum flat, so a cut on the top band is only a cut.
            lowPass = Biquad.LowPass(sampleRate, crossover, 0.7071);
            highPass = Biquad.HighPass(sampleRate, crossover, 0.7071);
            lowState = new Biquad.State[channels, 2];
            highState = new Biquad.State[channels, 2];
            attack = 1 - Math.Exp(-1 / (0.001 * sampleRate));
            release = 1 - Math.Exp(-1 / (0.060 * sampleRate));
            smooth = 1 - Math.Exp(-1 / (0.002 * sampleRate));
            this.thresholdDb = thresholdDb;
            this.ratio = ratio;
            this.maxCutDb = maxCutDb;
        }

        // Planar channels, processed in place.
        public void Process(double[][] channels, int offset, int count) {
            int n = channels.Length;
            Span<double> low = stackalloc double[n];
            Span<double> high = stackalloc double[n];
            for (int i = offset; i < offset + count; i++) {
                double highPower = 0, fullPower = 0;
                for (int c = 0; c < n; c++) {
                    double x = channels[c][i];
                    low[c] = lowPass.Process(ref lowState[c, 1], lowPass.Process(ref lowState[c, 0], x));
                    high[c] = highPass.Process(ref highState[c, 1], highPass.Process(ref highState[c, 0], x));
                    highPower += high[c] * high[c];
                    fullPower += x * x;
                }
                highPower /= n;
                fullPower /= n;
                highEnv += (highPower - highEnv) * (highPower > highEnv ? attack : release);
                fullEnv += (fullPower - fullEnv) * (fullPower > fullEnv ? attack : release);
                double cut = 0;
                // Below -60 dB the top band is noise, not a sibilant.
                if (highEnv > 1e-6) {
                    double over = 10 * Math.Log10((highEnv + 1e-12) / (fullEnv + 1e-12)) - thresholdDb;
                    if (over > 0) {
                        cut = Math.Min(maxCutDb, over * (1 - 1 / ratio));
                    }
                }
                gain += (Math.Pow(10, -cut / 20) - gain) * smooth;
                for (int c = 0; c < n; c++) {
                    channels[c][i] = low[c] + high[c] * gain;
                }
            }
        }
    }
}
