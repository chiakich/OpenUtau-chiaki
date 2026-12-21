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
            // Live pitch runs off the UI thread; note commands change the part under this lock.
            List<(int start, int end, double scale, int[] toneChanges)> spans;
            lock (part) {
                spans = part.notes
                    .Where(n => n.Extends == null && n.vibratoScale is float s && s != 1)
                    .Select(n => {
                        var changes = new List<int>();
                        for (var next = n.Next; next != null && next.Extends == n; next = next.Next) {
                            if (next.tone != next.Prev!.tone) {
                                changes.Add(next.position);
                            }
                        }
                        return (n.position, n.position + n.ExtendedDuration, (double)n.vibratoScale!.Value, changes.ToArray());
                    })
                    .ToList();
            }
            if (spans.Count == 0 || points.Count == 0) {
                return points;
            }
            double Ms(int x) => project.timeAxis.TickPosToMsPos(x + part.position);
            var order = Enumerable.Range(0, points.Count).OrderBy(i => points[i].x).ToArray();
            var ms = order.Select(i => Ms(points[i].x)).ToArray();
            var ys = points.Select(p => p.y).ToArray();
            foreach (var (startTick, endTick, rawScale, toneChanges) in spans) {
                double start = Ms(startTick), end = Ms(endTick);
                // A glide between tones held under one syllable is eased past like the span's ends.
                var edges = toneChanges.Select(Ms).Append(start).Append(end).ToArray();
                double scale = Math.Clamp(rawScale, Min, Max);
                int lo = 0;
                for (int k = 0; k < order.Length; k++) {
                    if (ms[k] < start || ms[k] > end) {
                        continue;
                    }
                    while (ms[lo] < ms[k] - WindowMs) {
                        lo++;
                    }
                    double sum = 0;
                    int count = 0;
                    for (int j = lo; j < order.Length && ms[j] <= ms[k] + WindowMs; j++) {
                        sum += points[order[j]].y;
                        count++;
                    }
                    double mean = sum / count;
                    double ramp = Math.Clamp(edges.Min(e => Math.Abs(ms[k] - e)) / RampMs, 0, 1);
                    double s = 1 + (scale - 1) * ramp;
                    ys[order[k]] = (int)Math.Round(mean + (points[order[k]].y - mean) * s);
                }
            }
            var byX = new Dictionary<int, int>();
            for (int i = 0; i < points.Count; i++) {
                byX[points[i].x] = ys[i];
            }
            // Each point's line starts where the point before it now ends.
            return points.Select((p, i) => (p.x, ys[i], p.lastX,
                i > 0 && points[i - 1].x == p.lastX ? ys[i - 1]
                : p.lastX == p.x ? ys[i]
                : byX.TryGetValue(p.lastX, out int lastY) ? lastY : p.lastY)).ToList();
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
