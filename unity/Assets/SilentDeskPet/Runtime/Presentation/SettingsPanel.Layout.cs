using UnityEngine;

namespace SilentDeskPet.Presentation
{
    public sealed partial class SettingsPanel
    {
        private float GeneralHeight(float width)
        {
            float navigation = width >= 540 ? Metrics.Navigation : 0;
            float contentWidth = Mathf.Max(1, width - navigation - Metrics.Padding * 2);
            float height = navigation > 0 ? Metrics.Padding : 68;
            if (!SingleActorCatalog)
            {
                height += RowHeight(contentWidth, T("settings.cloneLimit"), 150) + Metrics.RowGap;
                height += RowHeight(contentWidth, T("settings.keyboard"), 44) + Metrics.RowGap;
                height += RowHeight(contentWidth, T("settings.audio"), 44) + Metrics.RowGap;
            }
            height += RowHeight(contentWidth, T("settings.size"), 216) + Metrics.RowGap;
            height += RowHeight(contentWidth, T("settings.frameRate"), 216) + Metrics.RowGap;
            height += RowHeight(contentWidth, T("settings.fixedPosition"), 44) + Metrics.RowGap;
            height += RowHeight(contentWidth, T("settings.startup"), 44) + Metrics.RowGap;
            height += RowHeight(contentWidth, T("settings.language"), 164) + Metrics.RowGap;
            return Mathf.Ceil(height + 4 + Metrics.Control + Metrics.Padding);
        }

        private void FitBounds()
        {
            float requested = float.IsNaN(UiScale) || float.IsInfinity(UiScale) ? 1 : Mathf.Clamp(UiScale, .5f, 4);
            fittedScale = Mathf.Min(requested, Mathf.Max(.5f, workArea.width / 320f), Mathf.Max(.5f, workArea.height / 320f));
            if (selectedTab == 0)
            {
                float height = GeneralHeight(Mathf.Min(580, workArea.width / fittedScale));
                if (height * fittedScale > workArea.height)
                    fittedScale *= workArea.height / (height * fittedScale);
            }
            if (actorBounds.width <= 0 || actorBounds.height <= 0)
            {
                Bounds = RectangleFor(workArea, 0);
                return;
            }
            float gap = 16 * fittedScale;
            var spaces = new[] {
                new Rect(actorBounds.xMax + gap, workArea.y, Mathf.Max(0, workArea.xMax - actorBounds.xMax - gap), workArea.height),
                new Rect(workArea.x, workArea.y, Mathf.Max(0, actorBounds.xMin - workArea.x - gap), workArea.height),
                new Rect(workArea.x, workArea.y, workArea.width, Mathf.Max(0, actorBounds.yMin - workArea.y - gap)),
                new Rect(workArea.x, actorBounds.yMax + gap, workArea.width, Mathf.Max(0, workArea.yMax - actorBounds.yMax - gap))
            };
            if (placementSide > 0 && Fits(spaces[placementSide - 1]))
            {
                Bounds = RectangleFor(spaces[placementSide - 1], placementSide);
                return;
            }
            int best = -1;
            float bestScore = -1;
            for (int i = 0; i < spaces.Length; i++)
            {
                if (!Fits(spaces[i])) continue;
                float score = Mathf.Min(spaces[i].width / fittedScale, selectedTab == 0 ? 580 : 760) *
                    Mathf.Min(spaces[i].height / fittedScale, selectedTab == 0 ? 320 : 560);
                if (score <= bestScore) continue;
                best = i;
                bestScore = score;
            }
            if (best >= 0)
            {
                placementSide = best + 1;
                Bounds = RectangleFor(spaces[best], placementSide);
                return;
            }
            // A work area smaller than both the character and the panel has no disjoint placement.
            placementSide = 0;
            Bounds = RectangleFor(workArea, 0);
        }

        private bool Fits(Rect area)
        {
            if (area.width / fittedScale < 300) return false;
            float width = Mathf.Min(selectedTab == 0 ? 580 : 760, area.width / fittedScale);
            float minimumHeight = selectedTab == 0 ? GeneralHeight(width) : 340;
            return area.height >= minimumHeight * fittedScale;
        }

        private Rect RectangleFor(Rect area, int side)
        {
            float width = Mathf.Min((selectedTab == 0 ? 580 : 760) * fittedScale, Mathf.Max(1, area.width));
            float requestedHeight = selectedTab == 0 ? GeneralHeight(width / fittedScale) * fittedScale : 560 * fittedScale;
            float height = Mathf.Min(requestedHeight, Mathf.Max(1, area.height));
            float x = anchor.x, y = anchor.y;
            if (side == 1 || side == 2)
            {
                x = side == 1 ? area.x : area.xMax - width;
                y = actorBounds.center.y - height / 2;
            }
            else if (side == 3 || side == 4)
            {
                x = actorBounds.center.x - width / 2;
                y = side == 3 ? area.yMax - height : area.y;
            }
            return new Rect(Mathf.Clamp(x, area.x, area.xMax - width),
                Mathf.Clamp(y, area.y, area.yMax - height), width, height);
        }
    }
}
