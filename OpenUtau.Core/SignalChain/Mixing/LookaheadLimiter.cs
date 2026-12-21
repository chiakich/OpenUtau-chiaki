using System;
using System.Collections.Generic;

namespace OpenUtau.Core.SignalChain.Mixing {
    // Offline true-peak limiter: the gain is already down when a peak arrives, so nothing
    // passes the ceiling, and nothing is added back afterwards (as alimiter level=0).
    public static class LookaheadLimiter {
        // Returns the largest gain reduction in dB (0 or negative).
        public static double Process(double[][] channels, int sampleRate, double ceiling,
                double lookaheadMs = 5, double releaseMs = 50) {
            int length = channels[0].Length;
            var required = new double[length];
            Array.Fill(required, 1.0);
            foreach (var channel in channels) {
                var env = Loudness.TruePeakEnvelope(channel);
                for (int i = 0; i < length; i++) {
                    if (env[i] > ceiling) {
                        required[i] = Math.Min(required[i], ceiling / env[i]);
                    }
                }
            }
            int window = Math.Max(1, (int)Math.Round(lookaheadMs * sampleRate / 1000));
            // Minimum of required[i .. i + window - 1], by a monotonic deque.
            var held = new double[length];
            var deque = new LinkedList<int>();
            for (int i = length - 1; i >= 0; i--) {
                while (deque.Count > 0 && required[deque.Last!.Value] >= required[i]) {
                    deque.RemoveLast();
                }
                deque.AddLast(i);
                while (deque.First!.Value > i + window - 1) {
                    deque.RemoveFirst();
                }
                held[i] = required[deque.First.Value];
            }
            // Release toward unity, never above what is held.
            double release = 1 - Math.Exp(-1 / (releaseMs * sampleRate / 1000));
            double env1 = 1;
            for (int i = 0; i < length; i++) {
                env1 += (1 - env1) * release;
                env1 = Math.Min(env1, held[i]);
                held[i] = env1;
            }
            // A moving average over the window keeps the gain at or under required[i]: every
            // value averaged was held across i.
            double minGain = 1;
            var queue = new double[window];
            // Before the start counts as held[0], which covers the first window.
            double first = length > 0 ? held[0] : 1;
            Array.Fill(queue, first);
            double sum = first * window;
            for (int i = 0; i < length; i++) {
                sum += held[i] - queue[i % window];
                queue[i % window] = held[i];
                double gain = Math.Min(1, sum / window);
                minGain = Math.Min(minGain, gain);
                foreach (var channel in channels) {
                    channel[i] *= gain;
                }
            }
            // Gain changes shift the inter-sample peaks slightly; trim any overshoot that is left.
            double peak = 0;
            foreach (var channel in channels) {
                foreach (double v in Loudness.TruePeakEnvelope(channel)) {
                    peak = Math.Max(peak, v);
                }
            }
            if (peak > ceiling) {
                double trim = ceiling / peak;
                foreach (var channel in channels) {
                    for (int i = 0; i < length; i++) {
                        channel[i] *= trim;
                    }
                }
                minGain *= trim;
            }
            return 20 * Math.Log10(minGain);
        }
    }
}
