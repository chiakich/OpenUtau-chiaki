using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using OpenUtau.Core.Agent;
using OpenUtau.Core.SignalChain.Mixing;

namespace OpenUtau.Cli {
    // The mix command and MCP tool: a rendered vocal over an instrumental, with the tested CHiAKi mix.
    static class MixCommand {
        public const string Summary = "Mix a rendered vocal over an instrumental with the tested CHiAKi mix: EQ, compression, de-essing and a convolution reverb on the vocal, "
            + "the vocal set to -14.5 LUFS and the instrumental to -13.5 LUFS, then a limiter at -1 dBFS; with no instrumental (a cappella) the vocal alone. "
            + "Writes 44.1 kHz 16-bit stereo wav. Use space hall for a song under 100 BPM, room otherwise. "
            + "Show the user the levels and choices it reports (summary) and any warning.";

        public static readonly string[] Fields = {
            "vocal: the dry vocal render (wav, mp3, flac or ogg); give the whole song as one file",
            "instrumental: the instrumental (wav, mp3, flac or ogg); leave it out for an a cappella song",
            "out: the wav file to write",
            "preset: auto (default), warm or bright; auto picks bright for an instrumental at -12 LUFS or louder, warm otherwise",
            "space: room (default) for a song at 100 BPM or faster; hall, a longer and wetter reverb, for a slower one",
        };

        public static JsonObject Run(string vocalPath, string? instrumentalPath, string? presetName, string? spaceName, string outPath) {
            VocalMixPreset? preset = null;
            if (presetName != null && presetName.ToLowerInvariant() != "auto") {
                try {
                    preset = VocalMix.ParsePreset(presetName);
                } catch (ArgumentException) {
                    throw AgentException.Usage($"--preset must be auto, warm or bright, got \"{presetName}\".");
                }
            }
            VocalMixSpace space;
            try {
                space = VocalMix.ParseSpace(spaceName ?? "room");
            } catch (ArgumentException) {
                throw AgentException.Usage($"--space must be room or hall, got \"{spaceName}\".");
            }
            string outFull = Path.GetFullPath(outPath);
            if (SameFile(outFull, vocalPath) || (instrumentalPath != null && SameFile(outFull, instrumentalPath))) {
                throw AgentException.Usage("--out must not be one of the input files.");
            }
            var warnings = new JsonArray();
            var vocal = Read(vocalPath, "Vocal", warnings);
            var instrumental = instrumentalPath == null ? null : Read(instrumentalPath, "Instrumental", warnings);

            double[][] mix;
            VocalMixResult r;
            try {
                (mix, r) = VocalMix.Mix(vocal, instrumental, preset, space);
            } catch (VocalMixException e) {
                throw new AgentException(e.Code, e.Message);
            }
            try {
                string? dir = Path.GetDirectoryName(outFull);
                if (!string.IsNullOrEmpty(dir)) {
                    Directory.CreateDirectory(dir);
                }
                WriteReplacing(outFull, mix);
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                throw new AgentException("write_failed", $"Could not write {outFull}: {e.Message}");
            }

            return new JsonObject {
                ["ok"] = true,
                ["command"] = "mix",
                ["preset"] = r.Preset.ToString().ToLowerInvariant(),
                ["preset_auto"] = r.PresetAuto,
                ["space"] = r.Space.ToString().ToLowerInvariant(),
                ["path"] = outFull,
                ["summary"] = SummaryLine(r),
                ["warning"] = r.Warning,
                ["vocal"] = new JsonObject {
                    ["path"] = Path.GetFullPath(vocalPath),
                    ["lufs"] = Round(r.VocalLufs),
                    ["gain_db"] = Round(r.VocalGainDb),
                    ["target_lufs"] = VocalMix.VocalTargetLufs,
                },
                ["instrumental"] = instrumentalPath == null ? null : new JsonObject {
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

        static string SummaryLine(VocalMixResult r) {
            var line = new StringBuilder($"vocal {Fmt(r.VocalLufs)} LUFS -> {Signed(r.VocalGainDb)} dB");
            line.Append(r.HasInstrumental
                ? $", instrumental {Fmt(r.InstrumentalLufs)} LUFS -> {Signed(r.InstrumentalGainDb)} dB"
                : ", no instrumental");
            line.Append($"; {r.Preset.ToString().ToLowerInvariant()}{(r.PresetAuto ? " (auto)" : "")}, {r.Space.ToString().ToLowerInvariant()}");
            return line.ToString();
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

        // Written beside the target and renamed over it, so a failed write leaves the previous mix,
        // and a rename never follows a link at the target into an input.
        static void WriteReplacing(string outFull, double[][] mix) {
            // A short fixed name: one built from the target's could pass the file name limit.
            string temp = Path.Combine(Path.GetDirectoryName(outFull)!, $".mix-{Guid.NewGuid():N}"[..13] + ".tmp");
            try {
                VocalMix.WriteWav16(temp, mix);
                File.Move(temp, outFull, overwrite: true);
            } finally {
                if (File.Exists(temp)) {
                    File.Delete(temp);
                }
            }
        }

        static bool SameFile(string a, string b) {
            string ca = Canonical(a), cb = Canonical(b);
            if (OperatingSystem.IsMacOS()) {
                // APFS and HFS+ match names regardless of Unicode normalization.
                ca = ca.Normalize(NormalizationForm.FormC);
                cb = cb.Normalize(NormalizationForm.FormC);
            }
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return string.Equals(ca, cb, comparison);
        }

        static readonly char[] Separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

        // The absolute path with every symbolic link resolved, walked one component at a time as the
        // OS does: ".." applies to where a link led, not to the text before it.
        static string Canonical(string path) {
            string absolute = Path.IsPathFullyQualified(path) ? path : Path.Combine(Directory.GetCurrentDirectory(), path);
            if (!Path.IsPathFullyQualified(absolute)) {
                absolute = Path.GetFullPath(path);
            }
            string current = Path.GetPathRoot(absolute)!;
            var pending = new Stack<string>();
            void Push(string p, int skip) {
                var parts = p.Substring(skip).Split(Separators, StringSplitOptions.RemoveEmptyEntries);
                for (int i = parts.Length - 1; i >= 0; i--) {
                    pending.Push(parts[i]);
                }
            }
            Push(absolute, current.Length);
            int links = 0;
            while (pending.Count > 0) {
                string part = pending.Pop();
                if (part == ".") {
                    continue;
                }
                if (part == "..") {
                    current = Path.GetDirectoryName(current) ?? current;
                    continue;
                }
                string next = Path.Combine(current, part);
                string? target = null;
                if (links < 40) {
                    try {
                        FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                        target = info.LinkTarget;
                    } catch (IOException) {
                    } catch (UnauthorizedAccessException) {
                    }
                }
                if (target == null) {
                    current = next;
                    continue;
                }
                links++;
                if (Path.IsPathRooted(target)) {
                    string root = Path.GetPathRoot(target)!;
                    current = root.Length > 0 && Path.IsPathFullyQualified(root) ? root : Path.GetPathRoot(current)!;
                    Push(target, root.Length);
                } else {
                    Push(target, 0);
                }
            }
            return current;
        }

        static double Round(double value) => Math.Round(value, 2);
        static string Fmt(double value) => value.ToString("0.0");
        static string Signed(double value) => value.ToString("+0.0;-0.0;0.0");
    }
}
