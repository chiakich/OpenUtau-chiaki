using System;
using System.IO;
using System.Text.Json.Nodes;
using OpenUtau.Core.Agent;
using OpenUtau.Core.SignalChain.Mixing;

namespace OpenUtau.Cli {
    // The mix command and MCP tool: a rendered vocal over an instrumental, with the tested CHiAKi mix.
    static class MixCommand {
        public const string Summary = "Mix a rendered vocal over an instrumental with the tested CHiAKi mix: EQ, compression, de-essing and a convolution reverb on the vocal, "
            + "the vocal set to -14.5 LUFS and the instrumental to -13.5 LUFS, then a limiter at -1 dBFS. Writes 44.1 kHz 16-bit stereo wav. "
            + "Show the user the levels it reports (summary) and any warning.";

        public static readonly string[] Fields = {
            "vocal: the dry vocal render (wav, mp3, flac or ogg); give the whole song as one file",
            "instrumental: the instrumental (wav, mp3, flac or ogg)",
            "out: the wav file to write",
            "preset: warm (default) or bright; bright suits a dense, loud instrumental",
        };

        public static JsonObject Run(string vocalPath, string instrumentalPath, string? presetName, string outPath) {
            VocalMixPreset preset;
            try {
                preset = VocalMix.ParsePreset(presetName ?? "warm");
            } catch (ArgumentException) {
                throw AgentException.Usage($"--preset must be warm or bright, got \"{presetName}\".");
            }
            string outFull = Path.GetFullPath(outPath);
            if (outFull == Path.GetFullPath(vocalPath) || outFull == Path.GetFullPath(instrumentalPath)) {
                throw AgentException.Usage("--out must not be one of the input files.");
            }
            var warnings = new JsonArray();
            var vocal = Read(vocalPath, "Vocal", warnings);
            var instrumental = Read(instrumentalPath, "Instrumental", warnings);

            double[][] mix;
            VocalMixResult r;
            try {
                (mix, r) = VocalMix.Mix(vocal, instrumental, preset);
            } catch (VocalMixException e) {
                throw new AgentException(e.Code, e.Message);
            }
            try {
                string? dir = Path.GetDirectoryName(outFull);
                if (!string.IsNullOrEmpty(dir)) {
                    Directory.CreateDirectory(dir);
                }
                VocalMix.WriteWav16(outFull, mix);
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                throw new AgentException("write_failed", $"Could not write {outFull}: {e.Message}");
            }

            return new JsonObject {
                ["ok"] = true,
                ["command"] = "mix",
                ["preset"] = preset.ToString().ToLowerInvariant(),
                ["path"] = outFull,
                ["summary"] = $"vocal {Fmt(r.VocalLufs)} LUFS -> {Signed(r.VocalGainDb)} dB, instrumental {Fmt(r.InstrumentalLufs)} LUFS -> {Signed(r.InstrumentalGainDb)} dB",
                ["warning"] = r.Warning,
                ["vocal"] = new JsonObject {
                    ["path"] = Path.GetFullPath(vocalPath),
                    ["lufs"] = Round(r.VocalLufs),
                    ["gain_db"] = Round(r.VocalGainDb),
                    ["target_lufs"] = VocalMix.VocalTargetLufs,
                },
                ["instrumental"] = new JsonObject {
                    ["path"] = Path.GetFullPath(instrumentalPath),
                    ["lufs"] = Round(r.InstrumentalLufs),
                    ["peak_db"] = Round(r.InstrumentalTruePeakDb),
                    ["gain_db"] = Round(r.InstrumentalGainDb),
                    ["target_lufs"] = VocalMix.InstrumentalTargetLufs,
                },
                ["output"] = new JsonObject {
                    ["lufs"] = Round(r.MixLufs),
                    ["peak_db"] = Round(r.MixTruePeakDb),
                    ["limiter_db"] = Round(r.LimiterReductionDb),
                    ["sample_rate"] = VocalMix.SampleRate,
                    ["channels"] = 2,
                    ["bits"] = 16,
                    ["duration_ms"] = Math.Round(r.Samples * 1000.0 / VocalMix.SampleRate),
                },
                ["warnings"] = warnings,
                ["diagnostics"] = new JsonArray(),
            };
        }

        static double[][] Read(string path, string what, JsonArray warnings) {
            if (!File.Exists(path)) {
                throw new AgentException("file_not_found", $"{what} not found: {path}");
            }
            double[][] samples;
            try {
                samples = VocalMix.ReadStereo(path, out int channels);
                if (channels > 2) {
                    warnings.Add($"{what} has {channels} channels; only the first two were used.");
                }
            } catch (Exception e) {
                throw new AgentException("unreadable_audio", $"{what} could not be read as audio (wav, mp3, flac or ogg): {path}: {e.Message}");
            }
            if (samples[0].Length == 0) {
                throw new AgentException("unreadable_audio", $"{what} has no samples: {path}");
            }
            return samples;
        }

        static double Round(double value) => Math.Round(value, 2);
        static string Fmt(double value) => value.ToString("0.0");
        static string Signed(double value) => value.ToString("+0.0;-0.0;0.0");
    }
}
