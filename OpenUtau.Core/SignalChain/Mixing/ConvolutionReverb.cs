using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using FftFlat;

namespace OpenUtau.Core.SignalChain.Mixing {
    public static class ConvolutionReverb {
        // Decaying stereo noise after a pre-delay, as ffmpeg's anoisesrc (seeds 1 and 2) times
        // exp(-5t); the same every run. Unfiltered: the original script's highpass and lowpass here
        // never ran (aeval's output layout names no channels), so filter the wet signal instead.
        public static double[][] NoiseImpulse(int sampleRate = 44100, double preDelayMs = 20, double seconds = 1.6,
                double decayPerSecond = 5.0) {
            int length = (int)Math.Round(seconds * sampleRate);
            int delay = (int)Math.Round(preDelayMs * sampleRate / 1000);
            var ir = new double[2][];
            for (int c = 0; c < 2; c++) {
                var rng = new Lfg((uint)(c + 1));
                var x = new double[length];
                for (int i = 0; i < length; i++) {
                    double white = 2 * ((double)rng.Next() / 0xffffffff) - 1;
                    x[i] = white * Math.Exp(-decayPerSecond * i / sampleRate);
                }
                ir[c] = new double[delay + length];
                Array.Copy(x, 0, ir[c], delay, length);
            }
            return ir;
        }

        // ffmpeg afir's default irnorm=1, irlink=1: every channel divided by the largest L1 norm.
        public static void NormalizeL1(double[][] ir) {
            double norm = 0;
            foreach (var channel in ir) {
                double sum = 0;
                foreach (double v in channel) {
                    sum += Math.Abs(v);
                }
                norm = Math.Max(norm, sum);
            }
            if (norm > 0) {
                foreach (var channel in ir) {
                    for (int i = 0; i < channel.Length; i++) {
                        channel[i] /= norm;
                    }
                }
            }
        }

        // Channel c convolved with IR channel c; the tail past the input's end is dropped, as afir does.
        public static double[][] Convolve(double[][] input, double[][] ir) {
            var output = new double[input.Length][];
            for (int c = 0; c < input.Length; c++) {
                output[c] = Convolve(input[c], ir[Math.Min(c, ir.Length - 1)]);
            }
            return output;
        }

        // Overlap-add by FFT.
        public static double[] Convolve(double[] x, double[] h) {
            var y = new double[x.Length];
            if (x.Length == 0 || h.Length == 0) {
                return y;
            }
            int n = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(4 * h.Length, 1 << 16));
            int block = n - h.Length + 1;
            var fft = new FastFourierTransform(n);
            var kernel = new Complex[n];
            for (int i = 0; i < h.Length; i++) {
                kernel[i] = h[i];
            }
            fft.Forward(kernel);
            var buffer = new Complex[n];
            for (int start = 0; start < x.Length; start += block) {
                int count = Math.Min(block, x.Length - start);
                Array.Clear(buffer);
                for (int i = 0; i < count; i++) {
                    buffer[i] = x[start + i];
                }
                fft.Forward(buffer);
                for (int i = 0; i < n; i++) {
                    buffer[i] *= kernel[i];
                }
                fft.Inverse(buffer);
                int end = Math.Min(x.Length, start + n);
                for (int i = start; i < end; i++) {
                    y[i] += buffer[i - start].Real;
                }
            }
            return y;
        }

        // ffmpeg's av_lfg: an additive lagged Fibonacci generator seeded through MD5.
        sealed class Lfg {
            readonly uint[] state = new uint[64];
            int index;

            public Lfg(uint seed) {
                var tmp = new byte[16];
                for (int i = 8; i < 64; i += 4) {
                    BinaryPrimitives.WriteUInt32LittleEndian(tmp, seed);
                    tmp[4] = (byte)i;
                    tmp = MD5.HashData(tmp);
                    for (int j = 0; j < 4; j++) {
                        state[i + j] = BinaryPrimitives.ReadUInt32LittleEndian(tmp.AsSpan(4 * j));
                    }
                }
            }

            public uint Next() {
                uint a = state[index & 63] = state[(index - 24) & 63] + state[(index - 55) & 63];
                index++;
                return a;
            }
        }
    }
}
