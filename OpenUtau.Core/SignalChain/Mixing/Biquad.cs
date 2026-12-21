using System;

namespace OpenUtau.Core.SignalChain.Mixing {
    // RBJ cookbook biquad in double precision, with the defaults of ffmpeg's biquad filters.
    public sealed class Biquad {
        public struct State {
            public double X1, X2, Y1, Y2;
        }

        readonly double b0, b1, b2, a1, a2;

        Biquad(double b0, double b1, double b2, double a0, double a1, double a2) {
            this.b0 = b0 / a0;
            this.b1 = b1 / a0;
            this.b2 = b2 / a0;
            this.a1 = a1 / a0;
            this.a2 = a2 / a0;
        }

        public static Biquad Peaking(double sampleRate, double freq, double q, double gainDb) {
            double a = Math.Pow(10, gainDb / 40);
            double w0 = 2 * Math.PI * freq / sampleRate;
            double cos = Math.Cos(w0);
            double alpha = Math.Sin(w0) / (2 * q);
            return new Biquad(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
        }

        // ffmpeg's highshelf defaults to Q 0.5, not the cookbook's 0.707.
        public static Biquad HighShelf(double sampleRate, double freq, double gainDb, double q = 0.5) {
            double a = Math.Pow(10, gainDb / 40);
            double w0 = 2 * Math.PI * freq / sampleRate;
            double cos = Math.Cos(w0);
            double beta = 2 * Math.Sqrt(a) * Math.Sin(w0) / (2 * q);
            return new Biquad(
                a * ((a + 1) + (a - 1) * cos + beta),
                -2 * a * ((a - 1) + (a + 1) * cos),
                a * ((a + 1) + (a - 1) * cos - beta),
                (a + 1) - (a - 1) * cos + beta,
                2 * ((a - 1) - (a + 1) * cos),
                (a + 1) - (a - 1) * cos - beta);
        }

        public static Biquad HighPass(double sampleRate, double freq, double q = 0.707) {
            double w0 = 2 * Math.PI * freq / sampleRate;
            double cos = Math.Cos(w0);
            double alpha = Math.Sin(w0) / (2 * q);
            return new Biquad((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
        }

        public static Biquad LowPass(double sampleRate, double freq, double q = 0.707) {
            double w0 = 2 * Math.PI * freq / sampleRate;
            double cos = Math.Cos(w0);
            double alpha = Math.Sin(w0) / (2 * q);
            return new Biquad((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
        }

        public double Process(ref State s, double x) {
            double y = b0 * x + b1 * s.X1 + b2 * s.X2 - a1 * s.Y1 - a2 * s.Y2;
            s.X2 = s.X1;
            s.X1 = x;
            s.Y2 = s.Y1;
            s.Y1 = y;
            return y;
        }

        public void Process(double[] samples) {
            var state = new State();
            for (int i = 0; i < samples.Length; i++) {
                samples[i] = Process(ref state, samples[i]);
            }
        }

        public double MagnitudeDb(double sampleRate, double freq) {
            double w = 2 * Math.PI * freq / sampleRate;
            double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
            double nr = b0 + b1 * c1 + b2 * c2, ni = b1 * s1 + b2 * s2;
            double dr = 1 + a1 * c1 + a2 * c2, di = a1 * s1 + a2 * s2;
            return 10 * Math.Log10((nr * nr + ni * ni) / (dr * dr + di * di));
        }
    }
}
