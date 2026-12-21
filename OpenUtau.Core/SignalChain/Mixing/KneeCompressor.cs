using System;

namespace OpenUtau.Core.SignalChain.Mixing {
    // A port of ffmpeg's acompressor (af_sidechaincompress.c) with its defaults: RMS detection,
    // channels linked by their average, a 2.83x (9 dB) knee and no makeup gain.
    public sealed class KneeCompressor {
        readonly double thres, ratio, knee, kneeStart, kneeStop, compressedKneeStop, adjKneeStart;
        readonly double attackCoeff, releaseCoeff, makeup;
        double linSlope;

        public KneeCompressor(double sampleRate, double thresholdDb, double ratio, double attackMs, double releaseMs,
                double knee = 2.82843, double makeup = 1) {
            double threshold = Math.Pow(10, thresholdDb / 20);
            this.ratio = ratio;
            this.knee = knee;
            this.makeup = makeup;
            thres = Math.Log(threshold);
            double linKneeStart = threshold / Math.Sqrt(knee);
            double linKneeStop = threshold * Math.Sqrt(knee);
            adjKneeStart = linKneeStart * linKneeStart;
            kneeStart = Math.Log(linKneeStart);
            kneeStop = Math.Log(linKneeStop);
            compressedKneeStop = (kneeStop - thres) / ratio + thres;
            attackCoeff = Math.Min(1, 1 / (attackMs * sampleRate / 4000));
            releaseCoeff = Math.Min(1, 1 / (releaseMs * sampleRate / 4000));
        }

        public void Reset() => linSlope = 0;

        // Planar channels, processed in place.
        public void Process(double[][] channels, int offset, int count) {
            int n = channels.Length;
            for (int i = offset; i < offset + count; i++) {
                double abs = 0;
                for (int c = 0; c < n; c++) {
                    abs += Math.Abs(channels[c][i]);
                }
                abs /= n;
                abs *= abs;
                linSlope += (abs - linSlope) * (abs > linSlope ? attackCoeff : releaseCoeff);
                double gain = 1;
                if (linSlope > 0 && linSlope > adjKneeStart) {
                    gain = OutputGain(linSlope);
                }
                gain *= makeup;
                for (int c = 0; c < n; c++) {
                    channels[c][i] *= gain;
                }
            }
        }

        double OutputGain(double lin) {
            double slope = Math.Log(lin) * 0.5;
            double gain = (slope - thres) / ratio + thres;
            double delta = 1 / ratio;
            if (knee > 1 && slope < kneeStop) {
                gain = Hermite(slope, kneeStart, kneeStop, kneeStart, compressedKneeStop, 1, delta);
            }
            return Math.Exp(gain - slope);
        }

        static double Hermite(double x, double x0, double x1, double p0, double p1, double m0, double m1) {
            double width = x1 - x0;
            double t = (x - x0) / width;
            m0 *= width;
            m1 *= width;
            double t2 = t * t, t3 = t2 * t;
            double ct2 = -3 * p0 - 2 * m0 + 3 * p1 - m1;
            double ct3 = 2 * p0 + m0 - 2 * p1 + m1;
            return ct3 * t3 + ct2 * t2 + m0 * t + p0;
        }
    }
}
