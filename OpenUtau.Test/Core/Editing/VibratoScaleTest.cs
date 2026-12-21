using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUtau.Cli;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Core.Editing {
    public class VibratoScaleTest {
        // 120 BPM, a vibrato of ±100 cents at 6 Hz drawn every 5 ticks; one note from tick 480 held by a + note to 3360.
        static (UProject, UVoicePart, List<(int x, int y, int lastX, int lastY)>) Setup(float? scale) {
            var project = new UProject();
            project.tempos.Add(new UTempo(0, 120));
            project.timeSignatures.Add(new UTimeSignature(0, 4, 4));
            project.timeAxis.BuildSegments(project);
            var part = new UVoicePart { position = 0 };
            var head = project.CreateNote(64, 480, 1920);
            head.lyric = "a";
            head.vibratoScale = scale;
            var held = project.CreateNote(64, 2400, 960);
            held.lyric = "+";
            part.notes.Add(head);
            part.notes.Add(held);
            held.Extends = head;
            head.Next = held;
            held.Prev = head;
            head.ExtendedDuration = 2880;
            var points = new List<(int, int, int, int)>();
            for (int x = 0, last = 0; x <= 4320; last = x, x += 5) {
                points.Add((x, Y(x), last, Y(last)));
            }
            return (project, part, points);
        }

        static int Y(int tick) => (int)Math.Round(100 * Math.Sin(2 * Math.PI * 6 * tick / 960.0));

        static double Swing(IEnumerable<(int x, int y, int lastX, int lastY)> points, int from, int to) {
            var ys = points.Where(p => p.x >= from && p.x <= to).Select(p => p.y).ToArray();
            return ys.Max() - ys.Min();
        }

        [Fact]
        public void WidensTheHeldNoteOnly() {
            var (project, part, points) = Setup(1.5f);
            var scaled = VibratoScale.Apply(project, part, points);
            Assert.InRange(Swing(scaled, 960, 2300), 290, 310);
            // The + note carries on the head's scale.
            Assert.InRange(Swing(scaled, 2400, 3100), 290, 310);
            // Outside the note and its ramps nothing moves.
            Assert.Equal(points.Where(p => p.x < 480 || p.x > 3360), scaled.Where(p => p.x < 480 || p.x > 3360));
            // Each segment still starts where the previous point ended.
            for (int i = 1; i < scaled.Count; i++) {
                Assert.Equal(scaled[i - 1].y, scaled[i].lastY);
            }
        }

        [Fact]
        public void HalfNarrowsIt() {
            var (project, part, points) = Setup(0.5f);
            Assert.InRange(Swing(VibratoScale.Apply(project, part, points), 960, 2300), 95, 105);
        }

        [Fact]
        public void EasesPastAToneChangeUnderOneSyllable() {
            var (project, part, points) = Setup(1.5f);
            part.notes.Last().tone = 67;
            // A 100-cent step where the + note changes tone must come through unscaled.
            points = points.Select(p => (p.x, p.y + (p.x >= 2400 ? 100 : 0), p.lastX, p.lastY + (p.lastX >= 2400 ? 100 : 0))).ToList();
            var scaled = VibratoScale.Apply(project, part, points);
            int at = points.FindIndex(p => p.x == 2400);
            Assert.Equal(points[at].y, scaled[at].y);
            Assert.InRange(Swing(scaled, 960, 2100), 290, 310);
        }

        [Fact]
        public void KeepsPointsThatShareATick() {
            var (project, part, points) = Setup(1.5f);
            int at = points.FindIndex(p => p.x == 2200);
            points.Insert(at + 1, (2200, points[at].y + 50, 2200, points[at].y + 50));
            var scaled = VibratoScale.Apply(project, part, points);
            // Both scaled from the same average: the 50-cent gap between them grows to 75.
            Assert.InRange(scaled[at + 1].y - scaled[at].y, 74, 76);
        }

        [Fact]
        public void LeavesNotesWithoutAScaleAlone() {
            var (project, part, points) = Setup(null);
            Assert.Equal(points, VibratoScale.Apply(project, part, points));
        }

        [Fact]
        public void TheScoreKeepsItInTheProject() {
            string dir = Path.Combine(Path.GetTempPath(), "vibrato-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string score = Path.Combine(dir, "score.json"), ustx = Path.Combine(dir, "song.ustx");
            File.WriteAllText(score, "{\"singer\":\"nobody\",\"phonemizer\":\"OpenUtau.Core.DefaultPhonemizer\",\"notes\":[[\"la\",\"C4\",\"1/4\"],{\"lyric\":\"la\",\"tone\":\"E4\",\"duration\":\"1/1\",\"vibrato\":1.5}]}");
            var result = CliProcess.Run("ustx", score, "--out", ustx);
            Assert.True(result.ExitCode == 0, result.Stderr);
            Assert.Single(File.ReadAllLines(ustx), l => l.Trim() == "vibrato_scale: 1.5");

            File.WriteAllText(score, "{\"singer\":\"nobody\",\"phonemizer\":\"OpenUtau.Core.DefaultPhonemizer\",\"notes\":[{\"lyric\":\"la\",\"tone\":\"E4\",\"duration\":\"1/1\",\"vibrato\":0}]}");
            result = CliProcess.Run("ustx", score, "--out", ustx);
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("vibrato must be a number from 0.5 to 1.6", result.Stdout + result.Stderr);
        }

        [Fact]
        public void EditNotesSetsAndClearsIt() {
            string dir = Path.Combine(Path.GetTempPath(), "vibrato-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string set = Path.Combine(dir, "set.ustx"), cleared = Path.Combine(dir, "cleared.ustx");
            var result = CliProcess.RunWithInput(string.Join("\n",
                "{\"op\":\"add_notes\",\"notes\":[[\"la\",\"C4\",\"1/2\"]]}",
                "{\"op\":\"edit_notes\",\"notes\":[{\"id\":1,\"vibrato\":1.2}]}",
                $"{{\"op\":\"save\",\"path\":{System.Text.Json.JsonSerializer.Serialize(set)}}}",
                "{\"op\":\"edit_notes\",\"notes\":[{\"id\":1,\"vibrato\":null}]}",
                $"{{\"op\":\"save\",\"path\":{System.Text.Json.JsonSerializer.Serialize(cleared)}}}") + "\n", "serve");
            Assert.True(result.ExitCode == 0, result.Stderr);
            Assert.DoesNotContain("\"ok\":false", result.Stdout);
            Assert.Contains("vibrato_scale: 1.2", File.ReadAllText(set));
            Assert.Contains("\"vibrato\":1.2", result.Stdout);
            Assert.DoesNotContain("vibrato_scale", File.ReadAllText(cleared));
        }
    }
}
