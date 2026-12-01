using System;
using System.Collections.Generic;
using SilentDeskPet.Core;

namespace SilentDeskPet.Platform
{
    // All coordinates are physical desktop pixels, X rightwards and Y downwards.
    public static class DesktopGeometry
    {
        // EnumWindows returns topmost windows first. A support span must fit between
        // the occluding rectangles, including popups which are not themselves anchors.
        public static bool VisibleSupport(IReadOnlyList<DesktopSurface> windows,int index,double lo,double hi,
            double y,double width,double preferred,out double center)
        {
            center=0;
            var cuts=new List<DesktopRect>();
            for(int i=0;i<index;i++)
            {
                var r=windows[i].Bounds;
                if(y>=r.Y && y<r.Y+r.Height && r.X<hi && r.X+r.Width>lo)cuts.Add(r);
            }
            cuts.Sort((a,b)=>a.X.CompareTo(b.X));
            double start=lo,best=double.PositiveInfinity;
            for(int i=0;i<=cuts.Count;i++)
            {
                double end=i==cuts.Count?hi:Math.Min(hi,cuts[i].X);
                if(end-start>=width)
                {
                    double x=Math.Max(start+width/2,Math.Min(end-width/2,preferred));
                    double d=Math.Abs(x-preferred);
                    if(d<best){center=x;best=d;}
                }
                if(i<cuts.Count)start=Math.Max(start,cuts[i].X+cuts[i].Width);
            }
            return !double.IsInfinity(best);
        }
        public static DesktopRect Union(IReadOnlyList<DisplayInfo> displays)
        {
            if (displays == null || displays.Count == 0) return default(DesktopRect);
            double left = double.PositiveInfinity, top = double.PositiveInfinity;
            double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
            foreach (var display in displays)
            {
                left = Math.Min(left, display.Bounds.X);
                top = Math.Min(top, display.Bounds.Y);
                right = Math.Max(right, display.Bounds.X + display.Bounds.Width);
                bottom = Math.Max(bottom, display.Bounds.Y + display.Bounds.Height);
            }
            return new DesktopRect(left, top, right - left, bottom - top);
        }

        public static DisplayInfo FindDisplay(DesktopPoint point, IReadOnlyList<DisplayInfo> displays)
        {
            if (displays == null) return null;
            foreach (var display in displays)
                if (display.Bounds.Contains(point.X, point.Y)) return display;
            return null;
        }

        public static DisplayInfo NearestDisplay(DesktopPoint point, IReadOnlyList<DisplayInfo> displays)
        {
            if (displays == null) return null;
            DisplayInfo nearest = null;
            double best = double.PositiveInfinity;
            foreach (var display in displays)
            {
                var area = display.WorkArea;
                double dx = Math.Max(Math.Max(area.X - point.X, point.X - area.X - area.Width), 0);
                double dy = Math.Max(Math.Max(area.Y - point.Y, point.Y - area.Y - area.Height), 0);
                double distance = dx * dx + dy * dy;
                if (distance < best || (distance == best && display.Primary))
                { best = distance; nearest = display; }
            }
            return nearest;
        }

        public static DesktopRect ClampToWorkAreas(DesktopRect rect, IReadOnlyList<DisplayInfo> displays)
        {
            if (displays == null || displays.Count == 0) return rect;
            double best = double.PositiveInfinity;
            DesktopRect result = rect;
            foreach (var display in displays)
            {
                var area = display.WorkArea;
                // Oversized objects keep their top-left visible rather than being
                // placed above/left of the work area by an inverted clamp interval.
                double x = Clamp(rect.X, area.X, Math.Max(area.X, area.X + area.Width - rect.Width));
                double y = Clamp(rect.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - rect.Height));
                double dx = x - rect.X, dy = y - rect.Y;
                double distance = dx * dx + dy * dy;
                if (distance < best || (distance == best && display.Primary))
                { best = distance; result = new DesktopRect(x, y, rect.Width, rect.Height); }
            }
            return result;
        }

        public static bool AreAdjacent(DesktopRect a, DesktopRect b, double tolerance = 1)
        {
            double overlapY = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
            double overlapX = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
            return (overlapY > 0 && (Math.Abs(a.X + a.Width - b.X) <= tolerance ||
                                      Math.Abs(b.X + b.Width - a.X) <= tolerance)) ||
                   (overlapX > 0 && (Math.Abs(a.Y + a.Height - b.Y) <= tolerance ||
                                      Math.Abs(b.Y + b.Height - a.Y) <= tolerance));
        }

        public static DesktopPoint DesktopToClient(DesktopPoint point, DesktopRect virtualBounds)
            => new DesktopPoint(point.X - virtualBounds.X, point.Y - virtualBounds.Y);

        public static DesktopPoint ClientToDesktop(DesktopPoint point, DesktopRect virtualBounds)
            => new DesktopPoint(point.X + virtualBounds.X, point.Y + virtualBounds.Y);

        private static double Clamp(double value, double min, double max)
            => Math.Max(min, Math.Min(max, value));
    }
}
