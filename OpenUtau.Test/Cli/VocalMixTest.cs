#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using NAudio.Wave;
using OpenUtau.Core.SignalChain.Mixing;
using Xunit;

namespace OpenUtau.Cli {
    public class VocalMixDspTest {
        [Fact]
        public void PeakingAndShelfMatchTheirSettings() {
            Assert.Equal(4, Biquad.Peaking(44100, 3000, 1.4, 4).MagnitudeDb(44100, 3000), 6);
            Assert.Equal(-8, Biquad.Peaking(44100, 420, 0.8, -8).MagnitudeDb(44100, 420), 6);
            var shelf = Biquad.HighShelf(44100, 10000, 2);
            Assert.Equal(1, shelf.MagnitudeDb(44100, 10000), 6);
            Assert.Equal(0, shelf.MagnitudeDb(44100, 100), 2);
            Assert.Equal(-3, Biquad.HighPass(44100, 80).MagnitudeDb(44100, 80), 1);
        }

        [Fact]
        public void CompressorSettlesOnItsStaticCurve() {
            // -6 dBFS against -18 dB at 3:1 comes out at -14 dB, 8 dB down.
            var x = new[] { Enumerable.Repeat(0.5, 44100).ToArray(), Enumerable.Repeat(0.5, 44100).ToArray() };
            VocalMix.Compressor().Process(x, 0, 44100);
            double inDb = 20 * Math.Log10(0.5);
            Assert.Equal((inDb + 18) / 3 - 18 - inDb, 20 * Math.Log10(x[0][^1] / 0.5), 6);
            // Well under the knee nothing changes.
            var quiet = new[] { Enumerable.Repeat(0.01, 4410).ToArray(), Enumerable.Repeat(0.01, 4410).ToArray() };
            VocalMix.Compressor().Process(quiet, 0, 4410);
            Assert.Equal(0.01, quiet[1][^1], 12);
        }

        [Fact]
        public void LoudnessMatchesEbuTech3341() {
            // Case 1: a 1 kHz stereo sine at -23 dBFS reads -23 LUFS.
            double a = Math.Pow(10, -23 / 20.0);
            var sine = Enumerable.Range(0, 44100 * 20).Select(i => a * Math.Sin(2 * Math.PI * 1000 * i / 44100)).ToArray();
            Assert.Equal(-23, Loudness.Integrated(new[] { sine, sine }, 44100), 1);
            Assert.True(double.IsNegativeInfinity(Loudness.Integrated(new[] { new double[44100], new double[44100] }, 44100)));
        }

        [Fact]
        public void TruePeakFindsPeaksBetweenSamples() {
            // At a quarter of the rate, 45 degrees off, every sample is at 0.707 of the peak.
            // Faded in and out: a sine cut off abruptly really does overshoot.
            var x = Enumerable.Range(0, 4410).Select(i => Math.Sin(Math.PI / 2 * i + Math.PI / 4) * Math.Min(1, Math.Min(i, 4409 - i) / 400.0)).ToArray();
            Assert.Equal(-3, 20 * Math.Log10(x.Max(Math.Abs)), 1);
            Assert.Equal(0, Loudness.TruePeakDb(new[] { x }), 1);
        }

        [Fact]
        public void LimiterHoldsTheCeiling() {
            var rng = new Random(1);
            var x = Enumerable.Range(0, 44100).Select(i => (rng.NextDouble() - 0.5) * (i % 5000 < 50 ? 4 : 0.5)).ToArray();
            var y = (double[])x.Clone();
            var channels = new[] { x, y };
            double reduction = LookaheadLimiter.Process(channels, 44100, VocalMix.Ceiling);
            Assert.True(reduction < -6);
            Assert.True(Loudness.TruePeakDb(channels) <= 20 * Math.Log10(VocalMix.Ceiling) + 0.1);
        }

        [Fact]
        public void LimiterHoldsTheCeilingNearNyquist() {
            // Gain changes move inter-sample peaks; this tone overshot by 0.004 dB before the final trim.
            var x = Enumerable.Range(0, 44100).Select(n => Math.Sin(2 * Math.PI * 0.49 * n + Math.PI / 4)).ToArray();
            var channels = new[] { x, (double[])x.Clone() };
            LookaheadLimiter.Process(channels, 44100, VocalMix.Ceiling);
            Assert.True(Loudness.TruePeakDb(channels) <= 20 * Math.Log10(VocalMix.Ceiling) + 1e-9);
        }

        [Fact]
        public void LoudnessMeasuresClipsShorterThanABlock() {
            var tone = Enumerable.Range(0, 11025).Select(n => 0.2 * Math.Sin(2 * Math.PI * 1000 * n / 44100)).ToArray();
            // EBU Tech 3341: a stereo 1 kHz tone reads its peak level in dBFS, here -14.0.
            Assert.Equal(-14.0, Loudness.Integrated(new[] { tone, tone }, 44100), 1);
            var quiet = new double[11025];
            Assert.True(double.IsNegativeInfinity(Loudness.Integrated(new[] { quiet, quiet }, 44100)));
        }

        [Fact]
        public void ReadsExtensibleDoubleWav() {
            string path = Path.Combine(Path.GetTempPath(), $"ou-f64-{Guid.NewGuid():N}.wav");
            var frames = new[] { (0.25, -0.25), (0.5, -0.5), (-0.125, 0.125) };
            using (var w = new BinaryWriter(File.Create(path))) {
                int data = frames.Length * 16;
                w.Write("RIFF"u8.ToArray()); w.Write(4 + 48 + 8 + data); w.Write("WAVE"u8.ToArray());
                w.Write("fmt "u8.ToArray()); w.Write(40);
                w.Write((ushort)0xFFFE); w.Write((ushort)2); w.Write(44100); w.Write(44100 * 16); w.Write((ushort)16); w.Write((ushort)64);
                w.Write((ushort)22); w.Write((ushort)64); w.Write(3);
                w.Write(new Guid("00000003-0000-0010-8000-00aa00389b71").ToByteArray());
                w.Write("data"u8.ToArray()); w.Write(data);
                foreach (var (l, r) in frames) {
                    w.Write(l); w.Write(r);
                }
            }
            try {
                var samples = VocalMix.ReadStereo(path, out int channels);
                Assert.Equal(2, channels);
                Assert.Equal(frames.Select(f => f.Item1), samples[0].Select(v => Math.Round(v, 6)));
                Assert.Equal(frames.Select(f => f.Item2), samples[1].Select(v => Math.Round(v, 6)));
            } finally {
                File.Delete(path);
            }
        }

        [Fact]
        public void DeEsserCutsSibilantsOnly() {
            var rng = new Random(5);
            // A vowel-like tone, then a hiss-like burst whose energy is all above 5 kHz.
            var hiss = Enumerable.Range(0, 44100).Select(_ => rng.NextDouble() - 0.5).ToArray();
            Biquad.HighPass(44100, 7000).Process(hiss);
            var x = Enumerable.Range(0, 88200).Select(i => i < 44100 ? 0.3 * Math.Sin(2 * Math.PI * 440 * i / 44100) : hiss[i - 44100]).ToArray();
            var channels = new[] { (double[])x.Clone(), (double[])x.Clone() };
            new DeEsser(44100).Process(channels, 0, x.Length);
            double Rms(double[] v, int from, int to) => Math.Sqrt(v.Skip(from).Take(to - from).Sum(s => s * s) / (to - from));
            Assert.Equal(0, 20 * Math.Log10(Rms(channels[0], 22050, 44100) / Rms(x, 22050, 44100)), 1);
            Assert.InRange(20 * Math.Log10(Rms(channels[0], 66150, 88200) / Rms(x, 66150, 88200)), -8.1, -4);
        }

        [Fact]
        public void ReverbImpulseIsFfmpegsNoise() {
            var ir = ConvolutionReverb.NoiseImpulse(44100, VocalMix.ReverbPreDelayMs);
            Assert.Equal(2205 + 70560, ir[0].Length);
            Assert.All(ir[0].Take(2205), v => Assert.Equal(0, v));
            // anoisesrc=c=white:seed=1 starts -0.82898699, 0.89267273.
            Assert.Equal(-0.82898699, ir[0][2205], 7);
            Assert.Equal(0.89267273 * Math.Exp(-5.0 / 44100), ir[0][2206], 7);
            Assert.NotEqual(ir[0][3000], ir[1][3000]);
        }

        [Fact]
        public void FftConvolutionMatchesDirect() {
            var rng = new Random(2);
            var x = Enumerable.Range(0, 70000).Select(_ => rng.NextDouble() - 0.5).ToArray();
            var h = Enumerable.Range(0, 300).Select(_ => rng.NextDouble() - 0.5).ToArray();
            var y = ConvolutionReverb.Convolve(x, h);
            Assert.Equal(x.Length, y.Length);
            foreach (int n in new[] { 0, 1, 299, 12345, 65500, 69999 }) {
                double direct = 0;
                for (int k = 0; k < h.Length && k <= n; k++) {
                    direct += h[k] * x[n - k];
                }
                Assert.Equal(direct, y[n], 9);
            }
        }
    }

    public class MixCommandTest {
        static string TempDir() {
            string dir = Path.Combine(Path.GetTempPath(), $"openutau-mix test {Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            return dir;
        }

        // A sung-like tone with gaps, and a noisy instrumental.
        internal static (string Vocal, string Instrumental) WriteInputs(string dir, int vocalRate = 44100, int vocalChannels = 2,
                double instrumentalClicks = 0) {
            string vocal = Path.Combine(dir, "vocal take.wav");
            using (var writer = new WaveFileWriter(vocal, WaveFormat.CreateIeeeFloatWaveFormat(vocalRate, vocalChannels))) {
                for (int i = 0; i < vocalRate * 4; i++) {
                    double t = (double)i / vocalRate;
                    float v = (float)((t % 1 < 0.7 ? 0.2 : 0) * Math.Sin(2 * Math.PI * 330 * t));
                    for (int c = 0; c < vocalChannels; c++) {
                        writer.WriteSample(v);
                    }
                }
            }
            string instrumental = Path.Combine(dir, "inst.wav");
            var rng = new Random(3);
            using (var writer = new WaveFileWriter(instrumental, new WaveFormat(48000, 16, 2))) {
                for (int i = 0; i < 48000 * 5; i++) {
                    float v = (float)((rng.NextDouble() - 0.5) * 0.3);
                    if (instrumentalClicks > 0) {
                        v = i % 24000 < 8 ? (float)instrumentalClicks : v * 0.05f;
                    }
                    writer.WriteSample(v);
                    writer.WriteSample(v);
                }
            }
            return (vocal, instrumental);
        }

        [Fact]
        public void MixesToTheTargetLevels() {
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir, vocalRate: 48000, vocalChannels: 1);
            string output = Path.Combine(dir, "out", "mix.wav");
            var result = CliProcess.Run("mix", vocal, instrumental, "--out", output, "--preset", "bright");
            Assert.True(result.ExitCode == 0, result.Stderr);
            var json = result.Json();
            Assert.Equal("bright", json.GetProperty("preset").GetString());
            Assert.Equal(Path.GetFullPath(output), json.GetProperty("path").GetString());
            Assert.Equal(JsonValueKind.Null, json.GetProperty("warning").ValueKind);
            Assert.StartsWith("vocal ", json.GetProperty("summary").GetString());
            var v = json.GetProperty("vocal");
            Assert.Equal(-14.5, v.GetProperty("lufs").GetDouble() + v.GetProperty("gain_db").GetDouble(), 1);
            var inst = json.GetProperty("instrumental");
            Assert.Equal(-13.5, inst.GetProperty("lufs").GetDouble() + inst.GetProperty("gain_db").GetDouble(), 1);
            Assert.True(inst.TryGetProperty("peak_db", out _));
            Assert.True(json.GetProperty("output").GetProperty("peak_db").GetDouble() <= -0.9);
            Assert.Equal(0, json.GetProperty("warnings").GetArrayLength());

            using var reader = new WaveFileReader(output);
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            // As long as the instrumental, or the vocal's reverb tail where it rings on past it.
            Assert.InRange(reader.TotalTime.TotalSeconds, 5.0, 4.0 + 0.05 + 1.6);
        }

        [Fact]
        public void AutoPresetFollowsTheInstrumentalLoudness() {
            Assert.Equal(VocalMixPreset.Bright, VocalMix.AutoPreset(-7.0));
            Assert.Equal(VocalMixPreset.Bright, VocalMix.AutoPreset(-12.0));
            Assert.Equal(VocalMixPreset.Warm, VocalMix.AutoPreset(-21.0));
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            var result = CliProcess.Run("mix", vocal, instrumental, "--out", Path.Combine(dir, "mix.wav"));
            Assert.True(result.ExitCode == 0, result.Stderr);
            var json = result.Json();
            Assert.True(json.GetProperty("preset_auto").GetBoolean());
            Assert.Equal("room", json.GetProperty("space").GetString());
            string expected = json.GetProperty("instrumental").GetProperty("lufs").GetDouble() >= VocalMix.BrightFromLufs ? "bright" : "warm";
            Assert.Equal(expected, json.GetProperty("preset").GetString());
            Assert.EndsWith($"; {expected} (auto), room", json.GetProperty("summary").GetString());
        }

        [Fact]
        public void HallKeepsALongerTail() {
            string dir = TempDir();
            var (vocal, _) = WriteInputs(dir);
            double Seconds(string space) {
                string output = Path.Combine(dir, space + ".wav");
                var result = CliProcess.Run("mix", vocal, "--space", space, "--out", output);
                Assert.True(result.ExitCode == 0, result.Stderr);
                Assert.Equal(space, result.Json().GetProperty("space").GetString());
                using var reader = new WaveFileReader(output);
                return reader.TotalTime.TotalSeconds;
            }
            double room = Seconds("room"), hall = Seconds("hall");
            // The 4 s vocal's last note ends at 3.7 s; its reverb rings on past the input.
            Assert.True(room > 4.0, $"room {room}");
            Assert.True(hall > room + 1, $"room {room}, hall {hall}");
            Assert.True(hall <= 4.0 + 0.05 + VocalMix.HallSeconds, $"hall {hall}");
        }

        [Fact]
        public void TheTailDoesNotChangeTheVocalLevel() {
            // A vocal sung to its last sample: the reverb tail past it must not count toward its loudness.
            var vocal = new[] { new double[44100 * 3], new double[44100 * 3] };
            for (int i = 0; i < vocal[0].Length; i++) {
                vocal[0][i] = vocal[1][i] = 0.2 * Math.Sin(2 * Math.PI * 440 * i / 44100.0);
            }
            var (_, r) = VocalMix.Mix(vocal, null, VocalMixPreset.Warm);
            var vox = VocalMix.ProcessVocal(vocal, VocalMixPreset.Warm);
            double sung = Loudness.Integrated(new[] { vox[0][..vocal[0].Length], vox[1][..vocal[0].Length] }, VocalMix.SampleRate);
            Assert.Equal(sung, r.VocalLufs, 6);
        }

        [Fact]
        public void KeepsTheVocalsTrailingSilence() {
            var vocal = new[] { new double[44100 * 6], new double[44100 * 6] };
            for (int i = 0; i < 44100 * 2; i++) {
                vocal[0][i] = vocal[1][i] = 0.2 * Math.Sin(2 * Math.PI * 440 * i / 44100.0);
            }
            var (mix, _) = VocalMix.Mix(vocal, null, VocalMixPreset.Warm);
            Assert.Equal(vocal[0].Length, mix[0].Length);
        }

        [Fact]
        public void MixesACappella() {
            string dir = TempDir();
            var (vocal, _) = WriteInputs(dir);
            var result = CliProcess.Run("mix", vocal, "--out", Path.Combine(dir, "mix.wav"));
            Assert.True(result.ExitCode == 0, result.Stderr);
            var json = result.Json();
            Assert.Equal(JsonValueKind.Null, json.GetProperty("instrumental").ValueKind);
            Assert.Equal("warm", json.GetProperty("preset").GetString());
            Assert.Contains("no instrumental", json.GetProperty("summary").GetString());
            Assert.InRange(json.GetProperty("output").GetProperty("lufs").GetDouble(), -14.6, -14.4);
        }

        [Fact]
        public void RejectsAnUnknownSpace() {
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            var result = CliProcess.Run("mix", vocal, instrumental, "--space", "cave", "--out", Path.Combine(dir, "mix.wav"));
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("--space must be room or hall", result.Stdout + result.Stderr);
        }

        [Fact]
        public void ReadsExtensibleWav() {
            // What ffmpeg writes for 24-bit files: the same noise must read as it does from a plain wav.
            string dir = TempDir();
            var (vocal, _) = WriteInputs(dir);
            string plain = Path.Combine(dir, "inst 16.wav"), extensible = Path.Combine(dir, "inst 24.wav");
            using (var w16 = new WaveFileWriter(plain, new WaveFormat(48000, 16, 2)))
            using (var w24 = new WaveFileWriter(extensible, new WaveFormatExtensible(48000, 24, 2))) {
                var rng = new Random(4);
                var frame = new byte[6];
                for (int i = 0; i < 48000 * 3; i++) {
                    int v = (int)((rng.NextDouble() - 0.5) * 0.3 * 32767);
                    w16.WriteSample(v / 32768f);
                    w16.WriteSample(v / 32768f);
                    int v24 = v << 8;
                    for (int c = 0; c < 2; c++) {
                        frame[c * 3] = (byte)v24;
                        frame[c * 3 + 1] = (byte)(v24 >> 8);
                        frame[c * 3 + 2] = (byte)(v24 >> 16);
                    }
                    w24.Write(frame, 0, 6);
                }
            }
            double Lufs(string instrumental) {
                var result = CliProcess.Run("mix", vocal, instrumental, "--out", Path.Combine(dir, "mix.wav"));
                Assert.True(result.ExitCode == 0, result.Stderr);
                return result.Json().GetProperty("instrumental").GetProperty("lufs").GetDouble();
            }
            Assert.Equal(Lufs(plain), Lufs(extensible), 2);
        }

        [Fact]
        public void WarnsWhenTheInstrumentalPeaksAreHigh() {
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir, instrumentalClicks: 0.9);
            var result = CliProcess.Run("mix", vocal, instrumental, "--out", Path.Combine(dir, "mix.wav"));
            Assert.True(result.ExitCode == 0, result.Stderr);
            Assert.Contains("peaks", result.Json().GetProperty("warning").GetString());
        }

        [Theory]
        [InlineData("--preset", "loud")]
        [InlineData("--reverb", "1")]
        public void BadOptionsAreUsageErrors(params string[] extra) {
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            var result = CliProcess.Run(new[] { "mix", vocal, instrumental, "--out", Path.Combine(dir, "mix.wav") }.Concat(extra).ToArray());
            Assert.Equal(2, result.ExitCode);
            Assert.Equal(string.Empty, result.Stdout);
            Assert.Equal("usage", result.Error().GetProperty("code").GetString());
        }

        [Fact]
        public void MissingAndUnreadableInputsFailCleanly() {
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            var missing = CliProcess.Run("mix", vocal, Path.Combine(dir, "nope.wav"), "--out", Path.Combine(dir, "mix.wav"));
            Assert.Equal(1, missing.ExitCode);
            Assert.Equal(string.Empty, missing.Stdout);
            Assert.Equal("file_not_found", missing.Error().GetProperty("code").GetString());

            string bogus = Path.Combine(dir, "bogus.wav");
            File.WriteAllText(bogus, "not audio");
            var unreadable = CliProcess.Run("mix", bogus, instrumental, "--out", Path.Combine(dir, "mix.wav"));
            Assert.Equal(1, unreadable.ExitCode);
            Assert.Equal("unreadable_audio", unreadable.Error().GetProperty("code").GetString());

            var overwrite = CliProcess.Run("mix", vocal, instrumental, "--out", vocal);
            Assert.Equal(2, overwrite.ExitCode);
        }

        [Fact]
        public void OutputThroughALinkToAnInputIsRefused() {
            if (OperatingSystem.IsWindows()) {
                return;
            }
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            byte[] before = File.ReadAllBytes(vocal);
            string linkDir = Path.Combine(dir, "alias");
            Directory.CreateSymbolicLink(linkDir, dir);
            var viaDir = CliProcess.Run("mix", vocal, instrumental, "--out", Path.Combine(linkDir, Path.GetFileName(vocal)));
            Assert.Equal(2, viaDir.ExitCode);
            string link = Path.Combine(dir, "link.wav");
            File.CreateSymbolicLink(link, vocal);
            var viaFile = CliProcess.Run("mix", vocal, instrumental, "--out", link);
            Assert.Equal(2, viaFile.ExitCode);
            Assert.Equal(before, File.ReadAllBytes(vocal));

            // ".." after a link climbs from where the link led, as the OS reads it.
            string far = Path.Combine(dir, "far");
            Directory.CreateDirectory(Path.Combine(far, "x"));
            string farVocal = Path.Combine(far, "vocal.wav");
            File.Copy(vocal, farVocal);
            Directory.CreateSymbolicLink(Path.Combine(dir, "lx"), Path.Combine(far, "x"));
            var viaDotDot = CliProcess.Run("mix", Path.Combine(dir, "lx", "..", "vocal.wav"), instrumental, "--out", farVocal);
            Assert.Equal(2, viaDotDot.ExitCode);
            Assert.Equal(before, File.ReadAllBytes(farVocal));
        }

        [Fact]
        public void OutputDifferingOnlyInUnicodeNormalizationIsRefusedOnMac() {
            if (!OperatingSystem.IsMacOS()) {
                return;
            }
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            string nfc = Path.Combine(dir, "caf\u00e9.wav");
            File.Move(vocal, nfc);
            var result = CliProcess.Run("mix", nfc, instrumental, "--out", Path.Combine(dir, "cafe\u0301.wav"));
            Assert.Equal(2, result.ExitCode);
        }

        [Fact]
        public void WritesAnOutputWithALongName() {
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            string output = Path.Combine(dir, new string('m', 230) + ".wav");
            var result = CliProcess.Run("mix", vocal, instrumental, "--out", output);
            Assert.True(result.ExitCode == 0, result.Stderr);
            Assert.True(File.Exists(output));
        }

        [Fact]
        public void ReplacesAnExistingOutputAndLeavesNoTempFile() {
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            string output = Path.Combine(dir, "out", "mix.wav");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, "old");
            var result = CliProcess.Run("mix", vocal, instrumental, "--out", output);
            Assert.True(result.ExitCode == 0, result.Stderr);
            using (var reader = new WaveFileReader(output)) {
                Assert.Equal(44100, reader.WaveFormat.SampleRate);
            }
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(output)!));
        }

        [Fact]
        public void McpMixRunsWithoutASession() {
            string dir = TempDir();
            var (vocal, instrumental) = WriteInputs(dir);
            string output = Path.Combine(dir, "mix.wav");
            // No session listens on this socket: mix must not need one.
            string socket = Path.Combine(OperatingSystem.IsWindows() ? Path.GetTempPath() : "/tmp", $"ou-{Guid.NewGuid():N}.sock");
            string Call(int id, object arguments) => JsonSerializer.Serialize(new {
                jsonrpc = "2.0", id, method = "tools/call", @params = new { name = "mix", arguments },
            });
            string input = string.Join("\n",
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}",
                Call(2, new { vocal, instrumental, @out = output }),
                Call(3, new { vocal, instrumental = Path.Combine(dir, "nope.wav"), @out = output }),
                Call(4, new { vocal, instrumental = "", space = "hall", @out = Path.Combine(dir, "a cappella.wav") })) + "\n";
            var result = CliProcess.RunWithInput(input, "mcp", "--socket", socket);
            Assert.True(result.ExitCode == 0, result.Stderr);
            var replies = result.Stdout.Split('\n').Where(l => l.Trim().Length > 0)
                .Select(l => JsonDocument.Parse(l).RootElement)
                .ToDictionary(r => r.GetProperty("id").GetInt32());
            var tool = replies[1].GetProperty("result").GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "mix");
            Assert.Contains("LUFS", tool.GetProperty("description").GetString());

            var mixed = replies[2].GetProperty("result");
            Assert.False(mixed.GetProperty("isError").GetBoolean(), mixed.ToString());
            Assert.True(File.Exists(output));
            Assert.Contains("\"vocal\"", tool.GetProperty("inputSchema").GetProperty("required").ToString());
            Assert.DoesNotContain("instrumental", tool.GetProperty("inputSchema").GetProperty("required").ToString());
            var acappella = replies[4].GetProperty("result");
            Assert.False(acappella.GetProperty("isError").GetBoolean(), acappella.ToString());
            Assert.Contains("no instrumental; warm (auto), hall", acappella.ToString());
            var failed = replies[3].GetProperty("result");
            Assert.True(failed.GetProperty("isError").GetBoolean());
            Assert.Contains("file_not_found", failed.GetProperty("content")[0].GetProperty("text").GetString());
        }
    }
}
