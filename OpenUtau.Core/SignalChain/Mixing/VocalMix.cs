using System;
using System.Collections.Generic;
using NAudio.Dsp;
using NAudio.Wave;

namespace OpenUtau.Core.SignalChain.Mixing {
    public enum VocalMixPreset { Warm, Bright }
    public enum VocalMixSpace { Room, Hall }

    public sealed class VocalMixException : Exception {
        public string Code { get; }
        public VocalMixException(string code, string message, Exception? inner = null) : base(message, inner) {
            Code = code;
        }
    }

    public sealed class VocalMixResult {
        public double VocalLufs;
        public double VocalGainDb;
        public VocalMixPreset Preset;
        public bool PresetAuto;
        public VocalMixSpace Space;
        public bool HasInstrumental;
        public double InstrumentalLufs;
        public double InstrumentalTruePeakDb;
        public double InstrumentalGainDb;
        public double MixLufs;
        public double MixTruePeakDb;
        public double LimiterReductionDb;
        public int Samples;
        public string? Warning;
    }

    // The CHiAKi mix, tuned by ear against a professional reference: EQ, compression, de-essing and a
    // filtered convolution reverb on the dry vocal, then both stems set by loudness and limited.
    // It grew out of the ffmpeg script once published in the voicebank's agent guide; the de-esser,
    // the reverb's filters and its 50 ms pre-delay were then chosen by A/B listening.
    public static class VocalMix {
        public const int SampleRate = 44100;
        public const double VocalTargetLufs = -14.5;
        public const double InstrumentalTargetLufs = -13.5;
        public const double Ceiling = 0.89;
        public const double WetGainDb = 28.5;
        public const double ReverbPreDelayMs = 50;
        public const double ReverbHighPassHz = 200;
        public const double ReverbLowPassHz = 5000;
        public const double PeakWarningDb = 14;
        // A mastered, dense instrumental is this loud or louder; under it the vocal keeps its body (warm).
        public const double BrightFromLufs = -12;
        // Hall, picked by ear on a slow orchestral song: a 3 s decay, 6 dB wetter than the room at equal
        // reverb energy, and a brighter reverb for air.
        public const double HallSeconds = 4.0;
        public static readonly double HallDecayPerSecond = Math.Log(1000) / 3.0;
        public const double HallExtraWetDb = 6;
        public const double HallLowPassHz = 9000;
        // -80 dBFS, below 16-bit dither.
        const double TailFloor = 1e-4;

        public static VocalMixSpace ParseSpace(string name) {
            return name.ToLowerInvariant() switch {
                "room" => VocalMixSpace.Room,
                "hall" => VocalMixSpace.Hall,
                _ => throw new ArgumentException($"Unknown space \"{name}\"."),
            };
        }

        public static VocalMixPreset AutoPreset(double instrumentalLufs) =>
            instrumentalLufs >= BrightFromLufs ? VocalMixPreset.Bright : VocalMixPreset.Warm;

        public static double[][] Impulse(VocalMixSpace space) => space == VocalMixSpace.Hall
            ? ConvolutionReverb.NoiseImpulse(SampleRate, ReverbPreDelayMs, HallSeconds, HallDecayPerSecond)
            : ConvolutionReverb.NoiseImpulse(SampleRate, ReverbPreDelayMs);

        // afir normalizes the impulse by its L1 norm, so a longer one comes out quieter; the hall is first
        // brought to the room's reverb energy, then made wetter.
        static readonly Lazy<double> hallWetGainDb = new Lazy<double>(() => {
            static double Ratio(double[] h) {
                double l1 = 0, l2 = 0;
                foreach (double v in h) {
                    l1 += Math.Abs(v);
                    l2 += v * v;
                }
                return Math.Sqrt(l2) / l1;
            }
            return WetGainDb + 20 * Math.Log10(Ratio(Impulse(VocalMixSpace.Room)[0]) / Ratio(Impulse(VocalMixSpace.Hall)[0])) + HallExtraWetDb;
        });

        public static double WetGainFor(VocalMixSpace space) => space == VocalMixSpace.Hall ? hallWetGainDb.Value : WetGainDb;

        public static VocalMixPreset ParsePreset(string name) {
            return name.ToLowerInvariant() switch {
                "warm" => VocalMixPreset.Warm,
                "bright" => VocalMixPreset.Bright,
                _ => throw new ArgumentException($"Unknown preset \"{name}\"."),
            };
        }

        public static Biquad[] Equalizer(VocalMixPreset preset, int sampleRate = SampleRate) {
            if (preset == VocalMixPreset.Bright) {
                return new[] {
                    Biquad.HighPass(sampleRate, 80),
                    Biquad.Peaking(sampleRate, 420, 0.8, -8),
                    Biquad.Peaking(sampleRate, 1250, 1, 2),
                    Biquad.Peaking(sampleRate, 3000, 1.4, 2),
                    Biquad.Peaking(sampleRate, 6000, 1.4, 4),
                    Biquad.HighShelf(sampleRate, 5000, 2),
                    Biquad.HighShelf(sampleRate, 10000, 1),
                };
            }
            return new[] {
                Biquad.HighPass(sampleRate, 80),
                Biquad.Peaking(sampleRate, 300, 1, -2),
                Biquad.Peaking(sampleRate, 3000, 1.4, 4),
                Biquad.Peaking(sampleRate, 6000, 1.4, 3),
                Biquad.HighShelf(sampleRate, 10000, 2),
            };
        }

        public static KneeCompressor Compressor(int sampleRate = SampleRate) => new KneeCompressor(sampleRate, -18, 3, 5, 120);

        // EQ, compression and de-essing, then dry plus reverb. Stereo, 44.1 kHz, longer than the input by
        // the impulse, so the reverb's tail is kept.
        public static double[][] ProcessVocal(double[][] vocal, VocalMixPreset preset, VocalMixSpace space = VocalMixSpace.Room,
                double[][]? impulse = null) {
            var ir = impulse ?? Impulse(space);
            int length = vocal[0].Length + ir[0].Length;
            var dry = new[] { new double[length], new double[length] };
            Array.Copy(vocal[0], dry[0], vocal[0].Length);
            Array.Copy(vocal[1], dry[1], vocal[1].Length);
            foreach (var filter in Equalizer(preset)) {
                filter.Process(dry[0]);
                filter.Process(dry[1]);
            }
            Compressor().Process(dry, 0, dry[0].Length);
            new DeEsser(SampleRate).Process(dry, 0, dry[0].Length);
            ir = new[] { (double[])ir[0].Clone(), (double[])ir[Math.Min(1, ir.Length - 1)].Clone() };
            ConvolutionReverb.NormalizeL1(ir);
            var wet = ConvolutionReverb.Convolve(dry, ir);
            foreach (var channel in wet) {
                Biquad.HighPass(SampleRate, ReverbHighPassHz).Process(channel);
                Biquad.LowPass(SampleRate, space == VocalMixSpace.Hall ? HallLowPassHz : ReverbLowPassHz).Process(channel);
            }
            double wetGain = Math.Pow(10, WetGainFor(space) / 20);
            for (int c = 0; c < 2; c++) {
                for (int i = 0; i < dry[c].Length; i++) {
                    dry[c][i] += wet[c][i] * wetGain;
                }
            }
            return dry;
        }

        // With no instrumental (a cappella) the processed vocal alone is set to the vocal target and limited.
        // A null preset is chosen from the instrumental's loudness.
        public static (double[][] Mix, VocalMixResult Result) Mix(double[][] vocal, double[][]? instrumental,
                VocalMixPreset? preset, VocalMixSpace space = VocalMixSpace.Room, double[][]? impulse = null) {
            var result = new VocalMixResult { Space = space, HasInstrumental = instrumental != null };
            instrumental ??= new[] { Array.Empty<double>(), Array.Empty<double>() };
            if (result.HasInstrumental) {
                result.InstrumentalLufs = Loudness.Integrated(instrumental, SampleRate);
                if (double.IsNegativeInfinity(result.InstrumentalLufs)) {
                    throw new VocalMixException("silent_input", "The instrumental is silent (below -70 LUFS throughout).");
                }
                result.InstrumentalTruePeakDb = Loudness.TruePeakDb(instrumental);
                result.InstrumentalGainDb = InstrumentalTargetLufs - result.InstrumentalLufs;
                double crest = result.InstrumentalTruePeakDb - result.InstrumentalLufs;
                if (crest > PeakWarningDb) {
                    result.Warning = $"The instrumental's peaks are {crest:0.0} dB above its loudness; the limiter will squash the mix. Turn down the kick and percussion and mix again.";
                }
            }
            result.PresetAuto = preset == null;
            result.Preset = preset ?? (result.HasInstrumental ? AutoPreset(result.InstrumentalLufs) : VocalMixPreset.Warm);

            var vox = ProcessVocal(vocal, result.Preset, space, impulse);
            // Measured over the vocal's own length, as before the tail was kept, so room mixes keep their levels.
            int sung = vocal[0].Length;
            result.VocalLufs = Loudness.Integrated(new[] { vox[0][..sung], vox[1][..sung] }, SampleRate);
            if (double.IsNegativeInfinity(result.VocalLufs)) {
                throw new VocalMixException("silent_input", "The vocal is silent (below -70 LUFS throughout).");
            }
            result.VocalGainDb = VocalTargetLufs - result.VocalLufs;

            int length = Math.Max(vox[0].Length, instrumental[0].Length);
            double gv = Math.Pow(10, result.VocalGainDb / 20), gi = Math.Pow(10, result.InstrumentalGainDb / 20);
            var mix = new[] { new double[length], new double[length] };
            for (int c = 0; c < 2; c++) {
                for (int i = 0; i < vox[c].Length; i++) {
                    mix[c][i] += vox[c][i] * gv;
                }
                for (int i = 0; i < instrumental[c].Length; i++) {
                    mix[c][i] += instrumental[c][i] * gi;
                }
            }
            result.LimiterReductionDb = LookaheadLimiter.Process(mix, SampleRate, Ceiling);
            // The reverb tail is kept only as long as it is audible, and never cuts either input short.
            int end = length, floor = Math.Max(instrumental[0].Length, vocal[0].Length);
            while (end > floor && Math.Abs(mix[0][end - 1]) < TailFloor && Math.Abs(mix[1][end - 1]) < TailFloor) {
                end--;
            }
            if (end < length) {
                Array.Resize(ref mix[0], end);
                Array.Resize(ref mix[1], end);
                length = end;
            }
            result.MixLufs = Loudness.Integrated(mix, SampleRate);
            result.MixTruePeakDb = Loudness.TruePeakDb(mix);
            result.Samples = length;
            return (mix, result);
        }

        // Any file Wave.OpenFile reads, as 44.1 kHz stereo: mono is doubled, beyond two channels
        // the first two are kept.
        public static double[][] ReadStereo(string path, out int sourceChannels) {
            using var stream = Format.Wave.OpenFile(path);
            ISampleProvider provider = Plain(stream).ToSampleProvider();
            sourceChannels = provider.WaveFormat.Channels;
            if (provider.WaveFormat.SampleRate != SampleRate) {
                provider = new SincResampler(provider, SampleRate);
            }
            int channels = provider.WaveFormat.Channels;
            var left = new List<double>();
            var right = new List<double>();
            var buffer = new float[SampleRate * channels];
            int read;
            while ((read = provider.Read(buffer, 0, buffer.Length)) > 0) {
                for (int i = 0; i + channels <= read; i += channels) {
                    left.Add(buffer[i]);
                    right.Add(channels > 1 ? buffer[i + 1] : buffer[i]);
                }
            }
            return new[] { left.ToArray(), right.ToArray() };
        }

        // NAudio converts no WAVE_FORMAT_EXTENSIBLE, which ffmpeg writes for 24-bit and multichannel files.
        static WaveStream Plain(WaveStream stream) {
            var format = stream.WaveFormat;
            if (format.Encoding != WaveFormatEncoding.Extensible) {
                return stream;
            }
            // The sub-format GUID starts with the plain format tag, after 6 bytes of the extension.
            bool isFloat = format is WaveFormatExtraData extra && extra.ExtraData.Length >= 8
                && (extra.ExtraData[6] | extra.ExtraData[7] << 8) == (int)WaveFormatEncoding.IeeeFloat;
            return new RawSourceWaveStream(stream, isFloat
                ? WaveFormat.CreateCustomFormat(WaveFormatEncoding.IeeeFloat, format.SampleRate, format.Channels,
                    format.AverageBytesPerSecond, format.BlockAlign, format.BitsPerSample)
                : new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels));
        }

        public static void WriteWav16(string path, double[][] channels) {
            int length = channels[0].Length;
            var pcm = new byte[length * 4];
            for (int i = 0; i < length; i++) {
                for (int c = 0; c < 2; c++) {
                    double v = Math.Round(channels[c][i] * 32768);
                    short s = (short)Math.Clamp(v, short.MinValue, short.MaxValue);
                    pcm[i * 4 + c * 2] = (byte)(s & 0xFF);
                    pcm[i * 4 + c * 2 + 1] = (byte)((s >> 8) & 0xFF);
                }
            }
            using var writer = new WaveFileWriter(path, new WaveFormat(SampleRate, 16, 2));
            writer.Write(pcm, 0, pcm.Length);
        }

        // WdlResamplingSampleProvider in sinc mode: its default IIR mode rolls off the top octave,
        // which reads 0.3 LU low on a mastered 48 kHz instrumental.
        sealed class SincResampler : ISampleProvider {
            readonly ISampleProvider source;
            readonly WdlResampler resampler = new WdlResampler();
            public WaveFormat WaveFormat { get; }

            public SincResampler(ISampleProvider source, int sampleRate) {
                this.source = source;
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, source.WaveFormat.Channels);
                resampler.SetMode(true, 0, true, 64, 32);
                resampler.SetFeedMode(false);
                resampler.SetRates(source.WaveFormat.SampleRate, sampleRate);
            }

            public int Read(float[] buffer, int offset, int count) {
                int channels = WaveFormat.Channels;
                int frames = count / channels;
                int needed = resampler.ResamplePrepare(frames, channels, out float[] input, out int inputOffset);
                int available = source.Read(input, inputOffset, needed * channels) / channels;
                return resampler.ResampleOut(buffer, offset, available, frames, channels) * channels;
            }
        }
    }
}
