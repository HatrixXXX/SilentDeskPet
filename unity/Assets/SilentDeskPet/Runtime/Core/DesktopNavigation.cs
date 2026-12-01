using System;
using System.Collections.Generic;

namespace SilentDeskPet.Core
{
    // Desktop coordinates are physical pixels. Position is the center of the pet's bottom edge.
    public static class DesktopPlacement
    {
        public static DesktopPoint Park(DesktopPoint foot,double width,double height,DesktopRect area)
        {
            double w=Math.Min(width,area.Width), h=Math.Min(height,area.Height);
            return new DesktopPoint(Math.Max(area.X+w/2,Math.Min(area.X+area.Width-w/2,foot.X)),
                Math.Max(area.Y+h,Math.Min(area.Y+area.Height,foot.Y)));
        }
        public static DisplayInfo Owner(DesktopPoint foot,double width,double height,IReadOnlyList<DisplayInfo> displays,string previous)
        {
            DisplayInfo best=null;double largest=-1,nearest=double.PositiveInfinity;
            foreach(var d in displays)
            {
                var r=d.Bounds;
                double overlap=Math.Max(0,Math.Min(foot.X+width/2,r.X+r.Width)-Math.Max(foot.X-width/2,r.X))*
                    Math.Max(0,Math.Min(foot.Y,r.Y+r.Height)-Math.Max(foot.Y-height,r.Y));
                var parked=Park(foot,width,height,r);
                double dx=parked.X-foot.X,dy=parked.Y-foot.Y,distance=dx*dx+dy*dy;
                if(overlap>largest || overlap==largest && (distance<nearest || distance==nearest && d.Id==previous))
                { best=d;largest=overlap;nearest=distance; }
            }
            return best;
        }
        public static DesktopPoint ClampFoot(DesktopPoint foot, double width, double height,
            IReadOnlyList<DisplayInfo> displays)
            => new FootGeometry(width, height, displays).Clamp(foot);

        public static bool FitsWorkAreas(DesktopPoint foot, double width, double height,
            IReadOnlyList<DisplayInfo> displays)
        {
            var geometry = new FootGeometry(width, height, displays);
            return geometry.Contains(foot);
        }
    }

    public sealed class PetNavigator
    {
        private const double FadeSeconds = .2;
        private FootGeometry geometry;
        private DesktopPoint destination, arrival;
        private List<DesktopPoint> path = new List<DesktopPoint>();
        private List<DesktopPoint> arrivalPath = new List<DesktopPoint>();
        private int pathIndex, fadePhase;
        private double fadeElapsed;
        private bool hasDestination, transferPending, surfaceAnchored;

        public DesktopPoint Position { get; private set; }
        public bool Moving { get; private set; }
        public bool InTransit { get; private set; }
        public double Opacity { get; private set; } = 1;

        public PetNavigator(DesktopPoint start) { Position = start; }

        public void Place(DesktopPoint point, double width, double height, IReadOnlyList<DisplayInfo> displays)
        {
            surfaceAnchored = false;
            UpdateGeometry(width, height, displays);
            Position = geometry.Clamp(point);
            Stop();
        }

        // Sitting may put the feet below a window/taskbar edge. Keep that visible
        // anchor until ordinary placement or travel explicitly resumes.
        public void AnchorToSurface(DesktopPoint point, double width, double height, IReadOnlyList<DisplayInfo> displays)
        {
            UpdateGeometry(width, height, displays);
            Stop();
            Position = point;
            surfaceAnchored = true;
        }

        public void SetDestination(DesktopPoint point, double width, double height,
            IReadOnlyList<DisplayInfo> displays)
        {
            surfaceAnchored = false;
            UpdateGeometry(width, height, displays);
            destination = geometry.Clamp(point);
            hasDestination = true;
            Plan();
        }

        public void Stop()
        {
            hasDestination = false;
            Moving = false;
            ResetRoute();
        }

        public void Tick(double deltaSeconds, double pixelsPerSecond, double width, double height,
            IReadOnlyList<DisplayInfo> displays)
        {
            bool arriving = fadePhase == 2;
            double arrivalFadeElapsed = fadeElapsed;
            if (UpdateGeometry(width, height, displays))
            {
                if (hasDestination) Plan();
                else if (!surfaceAnchored) Position = geometry.Clamp(Position);
                // Destination-monitor DPI can change physical dimensions immediately after
                // teleporting. Replan the body/path without replacing the active fade-in.
                if (arriving && geometry.Areas.Count > 0)
                {
                    fadePhase = 2;
                    fadeElapsed = arrivalFadeElapsed;
                    Opacity = arrivalFadeElapsed / FadeSeconds;
                    InTransit = true;
                    Moving = true;
                }
            }
            if (geometry.Areas.Count == 0 || !Moving || !Finite(deltaSeconds) || deltaSeconds <= 0) return;
            double remaining = deltaSeconds;
            double speed = Finite(pixelsPerSecond) ? Math.Max(0, pixelsPerSecond) : 0;
            while (Moving)
            {
                if (fadePhase != 0)
                {
                    if (remaining <= 0) return;
                    double used = Math.Min(remaining, FadeSeconds - fadeElapsed);
                    fadeElapsed += used;
                    remaining -= used;
                    Opacity = fadePhase == 1 ? 1 - fadeElapsed / FadeSeconds : fadeElapsed / FadeSeconds;
                    if (fadeElapsed < FadeSeconds - FootGeometry.Epsilon) return;
                    fadeElapsed = 0;
                    if (fadePhase == 1)
                    {
                        Position = arrival;
                        path = arrivalPath;
                        pathIndex = 0;
                        transferPending = false;
                        fadePhase = 2;
                        Opacity = 0;
                    }
                    else
                    {
                        fadePhase = 0;
                        InTransit = false;
                        Opacity = 1;
                    }
                    continue;
                }
                if (pathIndex == path.Count)
                {
                    if (!transferPending) { Stop(); return; }
                    InTransit = true;
                    fadePhase = 1;
                    continue;
                }
                var target = path[pathIndex];
                double distance = FootGeometry.Distance(Position, target);
                if (distance <= FootGeometry.Epsilon) { Position = target; pathIndex++; continue; }
                if (remaining <= 0 || speed <= 0) return;
                double duration = distance / speed;
                if (duration <= remaining)
                {
                    Position = target;
                    pathIndex++;
                    remaining -= duration;
                }
                else
                {
                    double fraction = remaining / duration;
                    Position = new DesktopPoint(Position.X + (target.X - Position.X) * fraction,
                        Position.Y + (target.Y - Position.Y) * fraction);
                    return;
                }
            }
        }

        private bool UpdateGeometry(double width, double height, IReadOnlyList<DisplayInfo> displays)
        {
            if (geometry != null && geometry.Matches(width, height, displays)) return false;
            geometry = new FootGeometry(width, height, displays);
            return true;
        }

        private void ResetRoute()
        {
            path.Clear();
            arrivalPath.Clear();
            pathIndex = 0;
            fadePhase = 0;
            fadeElapsed = 0;
            transferPending = false;
            InTransit = false;
            Opacity = 1;
        }

        private void Plan()
        {
            ResetRoute();
            Moving = hasDestination;
            // A transient empty enumeration pauses the destination until monitors return.
            if (geometry.Areas.Count == 0) return;
            Position = geometry.Clamp(Position);
            destination = geometry.Clamp(destination);
            if (geometry.Regions.Count == 0 || FootGeometry.Distance(Position, destination) <= FootGeometry.Epsilon)
            { Stop(); return; }
            if (geometry.TryRoute(Position, destination, out path)) return;

            DesktopPoint departure;
            geometry.TransferEdges(Position, destination, out departure, out arrival);
            geometry.TryRoute(Position, departure, out path);
            geometry.TryRoute(arrival, destination, out arrivalPath);
            transferPending = true;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }

    // Eroding the work-area union by the pet rectangle produces valid foot positions.
    // Splitting at vertical edge events preserves narrow corridors and exact-fit placements.
    internal sealed class FootGeometry
    {
        internal const double Epsilon = .0000001;
        internal readonly List<DesktopRect> Areas = new List<DesktopRect>();
        internal readonly List<DesktopRect> Regions = new List<DesktopRect>();
        private readonly double width, height;

        private struct Interval
        {
            internal double Min, Max;
            internal Interval(double min, double max) { Min = min; Max = max; }
        }

        internal FootGeometry(double width, double height, IReadOnlyList<DisplayInfo> displays)
        {
            this.width = width;
            this.height = height;
            if (displays != null)
                foreach (var display in displays)
                    if (Usable(display)) Areas.Add(display.WorkArea);
            if (width <= 0 || height <= 0 || double.IsNaN(width) || double.IsNaN(height) ||
                double.IsInfinity(width) || double.IsInfinity(height)) return;

            var events = new List<double>();
            foreach (var area in Areas)
            {
                events.Add(area.Y);
                events.Add(area.Y + area.Height);
                events.Add(area.Y + height);
                events.Add(area.Y + area.Height + height);
            }
            SortUnique(events);
            for (int i = 0; i < events.Count; i++)
            {
                AddRegions(events[i], events[i], HorizontalCoverage(events[i]));
                if (i + 1 < events.Count)
                    AddRegions(events[i], events[i + 1], HorizontalCoverage((events[i] + events[i + 1]) / 2));
            }
        }

        internal bool Matches(double otherWidth, double otherHeight, IReadOnlyList<DisplayInfo> displays)
        {
            if (width != otherWidth || height != otherHeight) return false;
            int index = 0;
            if (displays != null)
                foreach (var display in displays)
                {
                    if (!Usable(display)) continue;
                    if (index == Areas.Count) return false;
                    var a = Areas[index++];
                    var b = display.WorkArea;
                    if (a.X != b.X || a.Y != b.Y || a.Width != b.Width || a.Height != b.Height) return false;
                }
            return index == Areas.Count;
        }

        internal bool Contains(DesktopPoint point)
        {
            foreach (var region in Regions) if (Contains(region, point)) return true;
            return false;
        }

        internal DesktopPoint Clamp(DesktopPoint point)
        {
            if (Areas.Count == 0) return point;
            double best = double.PositiveInfinity;
            DesktopPoint result = point;
            foreach (var region in Regions) Nearest(point, Project(region, point), ref best, ref result);
            if (Regions.Count == 0)
            {
                // No full fit is possible: keep the top-left visible, matching platform placement.
                foreach (var area in Areas)
                {
                    var fallback = new DesktopRect(area.X + width / 2, area.Y + height,
                        Math.Max(0, area.Width - width), Math.Max(0, area.Height - height));
                    Nearest(point, Project(fallback, point), ref best, ref result);
                }
            }
            return result;
        }

        internal bool TryRoute(DesktopPoint start, DesktopPoint end, out List<DesktopPoint> path)
        {
            path = new List<DesktopPoint>();
            int[] previous = Search(start);
            int target = -1;
            for (int i = 0; i < Regions.Count; i++)
                if (previous[i] != -2 && Contains(Regions[i], end)) { target = i; break; }
            if (target < 0) return false;
            var reverse = new List<int>();
            for (int i = target; i >= 0; i = previous[i]) reverse.Add(i);
            reverse.Reverse();
            var last = start;
            for (int i = 1; i < reverse.Count; i++)
            {
                var portal = Intersection(Regions[reverse[i - 1]], Regions[reverse[i]]);
                var next = Project(portal, end);
                if (Distance(last, next) > Epsilon) { path.Add(next); last = next; }
            }
            if (Distance(last, end) > Epsilon) path.Add(end);
            return true;
        }

        internal void TransferEdges(DesktopPoint start, DesktopPoint end,
            out DesktopPoint departure, out DesktopPoint arrival)
        {
            int[] source = Search(start), target = Search(end);
            double best = double.PositiveInfinity;
            departure = start;
            arrival = end;
            for (int i = 0; i < Regions.Count; i++)
            {
                if (source[i] == -2) continue;
                for (int j = 0; j < Regions.Count; j++)
                {
                    if (target[j] == -2) continue;
                    var a = Regions[i];
                    var b = Regions[j];
                    // Alternate projections give the closest pair of points on two rectangles.
                    var q = Project(b, Project(a, end));
                    var p = Project(a, q);
                    double distance = Distance(p, q);
                    if (distance < best - Epsilon)
                    { best = distance; departure = p; arrival = q; }
                }
            }
        }

        private int[] Search(DesktopPoint start)
        {
            var previous = new int[Regions.Count];
            var queue = new Queue<int>();
            for (int i = 0; i < Regions.Count; i++)
            {
                previous[i] = Contains(Regions[i], start) ? -1 : -2;
                if (previous[i] == -1) queue.Enqueue(i);
            }
            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                for (int i = 0; i < Regions.Count; i++)
                {
                    if (previous[i] != -2 || !Intersects(Regions[current], Regions[i])) continue;
                    previous[i] = current;
                    queue.Enqueue(i);
                }
            }
            return previous;
        }

        private List<Interval> HorizontalCoverage(double footY)
        {
            double top = footY - height;
            var events = new List<double> { top, footY };
            foreach (var area in Areas)
            {
                if (area.Y > top && area.Y < footY) events.Add(area.Y);
                double bottom = area.Y + area.Height;
                if (bottom > top && bottom < footY) events.Add(bottom);
            }
            SortUnique(events);
            List<Interval> common = null;
            for (int i = 1; i < events.Count; i++)
            {
                double y = (events[i - 1] + events[i]) / 2;
                var slice = new List<Interval>();
                foreach (var area in Areas)
                    if (y >= area.Y && y < area.Y + area.Height)
                        slice.Add(new Interval(area.X, area.X + area.Width));
                slice = Merge(slice);
                if (common == null) common = slice;
                else
                {
                    var overlap = new List<Interval>();
                    foreach (var a in common)
                        foreach (var b in slice)
                        {
                            double min = Math.Max(a.Min, b.Min), max = Math.Min(a.Max, b.Max);
                            if (max >= min) overlap.Add(new Interval(min, max));
                        }
                    common = overlap;
                }
                if (common.Count == 0) break;
            }
            return common ?? new List<Interval>();
        }

        private void AddRegions(double top, double bottom, List<Interval> intervals)
        {
            foreach (var interval in intervals)
            {
                double available = interval.Max - interval.Min - width;
                if (available < -Epsilon) continue;
                double x = interval.Min + width / 2;
                available = Math.Max(0, available);
                bool merged = false;
                for (int i = 0; i < Regions.Count; i++)
                {
                    var old = Regions[i];
                    if (old.X == x && old.Width == available && Math.Abs(old.Y + old.Height - top) < Epsilon)
                    {
                        Regions[i] = new DesktopRect(x, old.Y, available, bottom - old.Y);
                        merged = true;
                        break;
                    }
                }
                if (!merged) Regions.Add(new DesktopRect(x, top, available, bottom - top));
            }
        }

        private static List<Interval> Merge(List<Interval> intervals)
        {
            intervals.Sort((a, b) => a.Min.CompareTo(b.Min));
            var result = new List<Interval>();
            foreach (var interval in intervals)
            {
                if (result.Count == 0 || interval.Min > result[result.Count - 1].Max + Epsilon)
                    result.Add(interval);
                else
                {
                    var old = result[result.Count - 1];
                    result[result.Count - 1] = new Interval(old.Min, Math.Max(old.Max, interval.Max));
                }
            }
            return result;
        }

        private static void SortUnique(List<double> values)
        {
            values.Sort();
            for (int i = values.Count - 1; i > 0; i--)
                if (values[i] == values[i - 1]) values.RemoveAt(i);
        }

        private static bool Usable(DisplayInfo display)
            => display != null && display.WorkArea.Width > 0 && display.WorkArea.Height > 0;

        private static void Nearest(DesktopPoint from, DesktopPoint candidate, ref double best, ref DesktopPoint result)
        {
            double distance = Distance(from, candidate);
            if (distance < best - Epsilon) { best = distance; result = candidate; }
        }

        private static bool Contains(DesktopRect r, DesktopPoint p)
            => p.X >= r.X - Epsilon && p.X <= r.X + r.Width + Epsilon &&
               p.Y >= r.Y - Epsilon && p.Y <= r.Y + r.Height + Epsilon;

        private static bool Intersects(DesktopRect a, DesktopRect b)
            => Math.Max(a.X, b.X) <= Math.Min(a.X + a.Width, b.X + b.Width) + Epsilon &&
               Math.Max(a.Y, b.Y) <= Math.Min(a.Y + a.Height, b.Y + b.Height) + Epsilon;

        private static DesktopRect Intersection(DesktopRect a, DesktopRect b)
        {
            double x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y);
            return new DesktopRect(x, y, Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - x),
                Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - y));
        }

        private static DesktopPoint Project(DesktopRect r, DesktopPoint p)
            => new DesktopPoint(Math.Max(r.X, Math.Min(r.X + r.Width, p.X)),
                Math.Max(r.Y, Math.Min(r.Y + r.Height, p.Y)));

        internal static double Distance(DesktopPoint a, DesktopPoint b)
        {
            double x = a.X - b.X, y = a.Y - b.Y;
            return Math.Sqrt(x * x + y * y);
        }
    }
}
