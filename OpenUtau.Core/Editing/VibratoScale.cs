using System;
using System.Collections.Generic;
using System.Linq;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Core.Editing {
    // Fork-only: a note's vibrato_scale widens or narrows the vibrato the pitch model sang on it, when its
    // pitch is loaded. Only the fast swing around a moving average is scaled, so glides and the note's
    // pitch stay where the model put them.
    public static class VibratoScale {
        // Below half her vibrato, or held straight, a long note sounds pitch-corrected; past 1.6 it wobbles.
        public const float Min = 0.5f;
        public const float Max = 1.6f;
        // Several cycles of a 5-7 Hz vibrato on each side.
        const double WindowMs = 250;
        // Eased in and out at the note's ends, so the glide into it and out of it is left alone.
        const double RampMs = 150;

        public static bool Valid(double scale) => scale >= Min && scale <= Max;

        // points are what LoadRenderedPitch draws into PITD, in part ticks.
        public static List<(int x, int y, int lastX, int lastY)> Apply(UProject project, UVoicePart part,
                List<(int x, int y, int lastX, int lastY)> points) {
            var heads = part.notes.Where(n => n.Extends == null && n.vibratoScale is float s && s != 1).ToList();
            if (heads.Count == 0 || points.Count == 0) {
                return points;
            }
            var sorted = points.Select(p => (p.x, p.y)).Distinct().OrderBy(p => p.x).ToArray();
            double Ms(int x) => project.timeAxis.TickPosToMsPos(x + part.position);
            var ms = sorted.Select(p => Ms(p.x)).ToArray();
            var scaled = new Dictionary<int, int>();
            foreach (var note in heads) {
                double start = Ms(note.position), end = Ms(note.position + note.ExtendedDuration);
                double scale = Math.Clamp(note.vibratoScale!.Value, Min, Max);
                int lo = 0;
                for (int i = 0; i < sorted.Length; i++) {
                    if (ms[i] < start || ms[i] > end) {
                        continue;
                    }
                    while (ms[lo] < ms[i] - WindowMs) {
                        lo++;
                    }
                    double sum = 0;
                    int count = 0;
                    for (int j = lo; j < sorted.Length && ms[j] <= ms[i] + WindowMs; j++) {
                        sum += sorted[j].y;
                        count++;
                    }
                    double mean = sum / count;
                    double ramp = Math.Clamp(Math.Min(ms[i] - start, end - ms[i]) / RampMs, 0, 1);
                    double s = 1 + (scale - 1) * ramp;
                    scaled[sorted[i].x] = (int)Math.Round(mean + (sorted[i].y - mean) * s);
                }
            }
            return points.Select(p => (p.x,
                scaled.TryGetValue(p.x, out int y) ? y : p.y,
                p.lastX,
                scaled.TryGetValue(p.lastX, out int lastY) ? lastY : p.lastY)).ToList();
        }
    }

    public class ChangeNoteVibratoScaleCommand : NoteCommand {
        readonly float? newScale;
        readonly float? oldScale;
        public ChangeNoteVibratoScaleCommand(UVoicePart part, UNote note, float? scale) : base(part, note) {
            newScale = scale;
            oldScale = note.vibratoScale;
        }
        public override string ToString() => "Change note vibrato scale";
        public override void Execute() {
            lock (Part) {
                Notes[0].vibratoScale = newScale;
            }
        }
        public override void Unexecute() {
            lock (Part) {
                Notes[0].vibratoScale = oldScale;
            }
        }
    }
}
