using System;
using System.Collections.Generic;
using System.Linq;
using SilentDeskPet.Core;
using UnityEngine;

namespace SilentDeskPet.Presentation
{
    public sealed partial class SettingsPanel : IDisposable
    {
        private static readonly string[] Categories = { "", "drag", "intro", "dance", "sit", "idle" };
        private readonly UserDocument document;
        private readonly IReadOnlyList<ActionDefinition> actions;
        private Rect workArea, actorBounds, languageButton, avoidanceEnvelope;
        private bool hasAvoidanceEnvelope;
        private float envelopeScale, envelopeActorScale;
        private Vector2 anchor, actionScroll, languageScroll;
        private int selectedTab, selectedCategory, placementSide;
        private bool languagesOpen;
        private bool draggingSizeSlider, sizeRowHovered;
        private int sizeSliderControlId;
        private double holdPlacementUntil;
        private float fittedScale = 1;

        public SettingsPanel(UserDocument document, IReadOnlyList<ActionDefinition> actions = null)
        {
            this.document = document ?? throw new ArgumentNullException(nameof(document));
            document.Settings = SettingsValidation.Normalize(document.Settings);
            this.actions = (actions ?? ActionCatalog.All).OrderBy(a => CategoryOrder(a.Category)).ToArray();
            Localization.SetLanguage(document.Settings.LanguageCode);
        }

        public bool SingleActorCatalog { get; set; }
        public bool IsOpen { get; private set; }
        public Rect Bounds { get; private set; }
        public float UiScale = 1;
        public float ActorScale = 1;
        public event Action Changed;
        public event Action Closed;
        public event Action<string> PreviewRequested;
        public event Action PreviewStopped;
        public event Action ExitRequested;
        private AppSettings Settings => document.Settings;
        private float Scale => fittedScale;
        private float NavigationWidth => Bounds.width / Scale >= 540 ? Metrics.Navigation : 0;
        private static string T(string key) => Localization.Get(key);
        private static string F(string key, params object[] args) => Localization.Format(key, args);

        public void Open(Rect area, Vector2 at) => Open(area, at, new Rect());
        public void Open(Rect area, Vector2 at, Rect avoid)
        {
            ResetSizeSlider();
            if (!IsOpen) { placementSide = 0; hasAvoidanceEnvelope = false; }
            workArea = area;
            anchor = at;
            RememberActorBounds(at, avoid);
            motionReduced = ReadReducedMotion();
            IsOpen = true;
            FitBounds();
        }

        public void Reposition(Rect area, Vector2 at, Rect avoid, bool followMovement = true)
        {
            if (!IsOpen) return;
            bool changedDisplay = area.x != workArea.x || area.y != workArea.y ||
                area.width != workArea.width || area.height != workArea.height;
            bool holdPlacement = draggingSizeSlider || sizeRowHovered || Time.realtimeSinceStartupAsDouble < holdPlacementUntil;
            if (holdPlacement && !changedDisplay)
            {
                workArea = area;
                return;
            }
            workArea = area;
            if (followMovement || changedDisplay || envelopeScale != UiScale || envelopeActorScale != ActorScale)
                anchor = at;
            RememberActorBounds(anchor, avoid);
            FitBounds();
        }

        private void RememberActorBounds(Vector2 at, Rect avoid)
        {
            if (avoid.width <= 0 || avoid.height <= 0) { actorBounds = avoid; return; }
            var relative = new Rect(avoid.x - at.x, avoid.y - at.y, avoid.width, avoid.height);
            if (!hasAvoidanceEnvelope || envelopeScale != UiScale || envelopeActorScale != ActorScale)
            {
                // Leave fixed room for gestures instead of moving the menu as their silhouette grows.
                float margin = Mathf.Max(12, ActorScale * UiScale * .25f);
                avoidanceEnvelope = new Rect(relative.x - margin, relative.y - margin,
                    relative.width + margin * 2, relative.height + margin * 2);
                hasAvoidanceEnvelope = true;
                envelopeScale = UiScale;
                envelopeActorScale = ActorScale;
            }
            // Keep the opening envelope: animated sleeves, head tilt and body sway are not travel.
            actorBounds = new Rect(at.x + avoidanceEnvelope.x, at.y + avoidanceEnvelope.y,
                avoidanceEnvelope.width, avoidanceEnvelope.height);
        }

        public void Close()
        {
            if (!IsOpen) return;
            ResetSizeSlider();
            IsOpen = false;
            languagesOpen = false;
            PreviewStopped?.Invoke();
            Closed?.Invoke();
        }

        private void ResetSizeSlider()
        {
            if (draggingSizeSlider && GUIUtility.hotControl == sizeSliderControlId) GUIUtility.hotControl = 0;
            draggingSizeSlider = false;
            sizeRowHovered = false;
            holdPlacementUntil = 0;
        }

        public bool HitTest(Vector2 mouse)
        {
            return IsOpen && (Bounds.Contains(mouse) || languagesOpen && PopupScreenBounds().Contains(mouse));
        }

        public void Draw(string notice)
        {
            if (!IsOpen) return;
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Event.current.Use();
                Close();
                return;
            }
            EnsureTheme(GUI.skin);
            FitBounds();
            var originalSkin = GUI.skin;
            var originalMatrix = GUI.matrix;
            GUI.skin = theme;
            GUI.matrix = originalMatrix * Matrix4x4.TRS(new Vector3(Bounds.x, Bounds.y, 0),
                Quaternion.identity, new Vector3(Scale, Scale, 1));
            try
            {
                var window = new Rect(0, 0, Bounds.width / Scale, Bounds.height / Scale);
                Surface(window, Palette.Window, true);
                float nav = NavigationWidth;
                Rect body;
                if (nav > 0)
                {
                    Surface(new Rect(0, 0, nav, window.height), Palette.Navigation, true);
                    DrawNavigation(new Rect(16, Metrics.Padding, nav - 32, 88), true);
                    body = new Rect(nav + Metrics.Padding, Metrics.Padding,
                        window.width - nav - Metrics.Padding * 2, window.height - Metrics.Padding * 2);
                }
                else
                {
                    DrawNavigation(new Rect(Metrics.Padding, 16, window.width - Metrics.Padding * 2, 36), false);
                    body = new Rect(Metrics.Padding, 68, window.width - Metrics.Padding * 2, window.height - 92);
                }
                if (selectedTab == 0) DrawGeneral(body);
                else DrawActions(body);
                if (!string.IsNullOrEmpty(notice))
                    GUI.Label(new Rect(body.x, window.height - 30, body.width, 24), notice, captionStyle);
                if (languagesOpen) DrawLanguagePopup();
            }
            finally
            {
                GUI.skin = originalSkin;
                GUI.matrix = originalMatrix;
            }
        }

        private void DrawNavigation(Rect area, bool vertical)
        {
            string[] labels = { T("tabs.general"), T("tabs.actions") };
            for (int i = 0; i < labels.Length; i++)
            {
                var rect = vertical
                    ? new Rect(area.x, area.y + i * 46, area.width, 38)
                    : new Rect(area.x + i * (area.width + 8) / 2, area.y, (area.width - 8) / 2, 36);
                if (!Button("settings.tab." + i, rect, labels[i], ButtonKind.Navigation, selectedTab == i)) continue;
                if (selectedTab == i) continue;
                if (selectedTab == 1) PreviewStopped?.Invoke();
                selectedTab = i;
                ResetSizeSlider();
                languagesOpen = false;
                actionScroll = Vector2.zero;
                FitBounds();
                GUIUtility.ExitGUI();
            }
        }

        private void DrawGeneral(Rect body)
        {
            float y = body.y;
            if (!SingleActorCatalog)
            {
                Rect control = Row(body, ref y, T("settings.cloneLimit"), 150);
                int limit = Settings.CloneLimit;
                for (int i = 1; i <= 6; i++)
                    if (Button("settings.cloneLimit." + i, Segment(control, i - 1, 6), i.ToString(), ButtonKind.Secondary, limit == i))
                    { Settings.CloneLimit = i; Changed?.Invoke(); }
                DrawSettingToggle(body, ref y, "settings.keyboard", T("settings.keyboard"), Settings.KeyboardEnabled,
                    value => Settings.KeyboardEnabled = value);
                DrawSettingToggle(body, ref y, "settings.audio", T("settings.audio"), Settings.AudioEnabled,
                    value => Settings.AudioEnabled = value);
            }
            float sizeRowTop = y;
            Rect sizeControl = Row(body, ref y, T("settings.size"), 216);
            Rect sizeRow = new Rect(body.x, sizeRowTop, body.width, Mathf.Max(Metrics.Control, y - Metrics.RowGap - sizeRowTop));
            var evt = Event.current;
            bool sizeScroll = evt.type == EventType.ScrollWheel && Mathf.Abs(evt.delta.y) > .001f;
            float nextSize = SizeSlider("settings.size", sizeRow, sizeControl, Settings.SizeDip, 150f, 400f,
                1f, !languagesOpen, ref draggingSizeSlider, out sizeRowHovered, out bool sizeChanged);
            if (sizeChanged || sizeScroll && sizeRowHovered)
                holdPlacementUntil = Time.realtimeSinceStartupAsDouble + .8;
            if (sizeChanged)
            {
                Settings.SizeDip = nextSize;
                Changed?.Invoke();
            }
            Rect rate = Row(body, ref y, T("settings.frameRate"), 216);
            int[] rates = { 15, 30, 60 };
            for (int i = 0; i < rates.Length; i++)
            {
                if (Button("settings.frameRate." + rates[i], Segment(rate, i, 3), rates[i] + " FPS",
                    ButtonKind.Secondary, Settings.FrameRate == rates[i]) && Settings.FrameRate != rates[i])
                { Settings.FrameRate = rates[i]; Changed?.Invoke(); }
            }
            DrawSettingToggle(body, ref y, "settings.fixedPosition", T("settings.fixedPosition"), !Settings.MovementEnabled,
                value => Settings.MovementEnabled = !value);
            DrawSettingToggle(body, ref y, "settings.launchAtLogin", T("settings.startup"), Settings.LaunchAtLogin,
                value => Settings.LaunchAtLogin = value);
            languageButton = Row(body, ref y, T("settings.language"), 164);
            int language = LanguageIndex();
            if (Button("settings.languageMenu", languageButton, Localization.AvailableNames[language] + "  ▾"))
                languagesOpen = !languagesOpen;
            y += 4;
            if (Button("settings.exit", new Rect(body.xMax - 104, y, 104, Metrics.Control), T("tray.exit"), ButtonKind.Primary))
                ExitRequested?.Invoke();
        }

        private void DrawSettingToggle(Rect body, ref float y, string id, string label, bool value, Action<bool> setter)
        {
            float height = RowHeight(body.width, label, 44);
            Rect row = new Rect(body.x, y, body.width, height);
            bool next = Toggle(id, row, label, value);
            if (next != value) { setter(next); Changed?.Invoke(); }
            y += height + Metrics.RowGap;
        }

        private Rect Row(Rect body, ref float y, string label, float controlWidth)
        {
            bool stack = body.width - controlWidth - Metrics.RowGap < 108;
            float height = RowHeight(body.width, label, controlWidth);
            Rect control;
            if (stack)
            {
                GUI.Label(new Rect(body.x, y, body.width, height - Metrics.Control - 8), label, labelStyle);
                control = new Rect(body.x, y + height - Metrics.Control, body.width, Metrics.Control);
            }
            else
            {
                GUI.Label(new Rect(body.x, y, body.width - controlWidth - Metrics.RowGap, height), label, labelStyle);
                control = new Rect(body.xMax - controlWidth, y + (height - Metrics.Control) / 2, controlWidth, Metrics.Control);
            }
            y += height + Metrics.RowGap;
            return control;
        }

        private void DrawActions(Rect body)
        {
            float y = body.y;
            string countLabel = F("actions.count", actions.Count(a => !Disabled(a.Id)), actions.Count);
            float countHeight = Mathf.Max(28, captionStyle.CalcHeight(new GUIContent(countLabel), Mathf.Max(1, body.width)));
            GUI.Label(new Rect(body.x, y, body.width, countHeight), countLabel, captionStyle);
            y += countHeight + 8;
            float batchWidth = (body.width - 8) / 2;
            float topHeight = Mathf.Max(34, buttonStyle.CalcHeight(new GUIContent(T("actions.restore")), batchWidth),
                buttonStyle.CalcHeight(new GUIContent(T("actions.disableAll")), batchWidth));
            bool restoreEnabled = Settings.DisabledActionIds.Count > 0;
            if (Button("actions.restore", new Rect(body.x, y, batchWidth, topHeight), T("actions.restore"),
                ButtonKind.Secondary, false, restoreEnabled))
                SetAllActionsEnabled(true);
            if (Button("actions.disableAll", new Rect(body.x + batchWidth + 8, y, batchWidth, topHeight),
                T("actions.disableAll"), ButtonKind.Secondary, false, actions.Any(a => !Disabled(a.Id))))
                SetAllActionsEnabled(false);
            y += topHeight + Metrics.RowGap;
            int columns = body.width >= 420 ? 3 : 2;
            float chipWidth = (body.width - (columns - 1) * 8) / columns;
            for (int i = 0; i < Categories.Length; i++)
            {
                Rect chip = new Rect(body.x + i % columns * (chipWidth + 8), y + i / columns * 40, chipWidth, 32);
                string label = i == 0 ? T("common.all") : T("category." + Categories[i]);
                if (Button("actions.category." + Categories[i], chip, label, ButtonKind.Secondary, selectedCategory == i))
                { selectedCategory = i; actionScroll = Vector2.zero; }
            }
            y += Mathf.CeilToInt((float)Categories.Length / columns) * 40 + 4;
            y += 8;
            var filtered = actions.Where(Matches).ToArray();
            float contentWidth = Mathf.Max(1, body.width - 14);
            float contentHeight = filtered.Sum(a => ActionHeight(a, contentWidth) + 1);
            Rect viewport = new Rect(body.x, y, body.width, Mathf.Max(1, body.yMax - y));
            actionScroll = GUI.BeginScrollView(viewport, actionScroll, new Rect(0, 0, contentWidth, contentHeight),
                false, false, GUIStyle.none, theme.verticalScrollbar);
            float rowY = 0;
            foreach (var action in filtered)
            {
                float height = ActionHeight(action, contentWidth);
                Rect row = new Rect(0, rowY, contentWidth, height);
                if (row.Contains(Event.current.mousePosition)) Surface(row, Palette.Surface);
                bool enabled = !Disabled(action.Id);
                Rect toggle = new Rect(8, rowY, Mathf.Max(1, contentWidth - 92), height);
                bool next = Toggle("action.enabled." + action.Id, toggle, ActionLabel(action), enabled);
                if (next != enabled)
                {
                    if (next) Settings.DisabledActionIds.RemoveAll(id => string.Equals(id, action.Id, StringComparison.Ordinal));
                    else Settings.DisabledActionIds.Add(action.Id);
                    Changed?.Invoke();
                }
                if (Button("action.preview." + action.Id,
                    new Rect(contentWidth - 74, rowY + (height - 32) / 2, 70, 32), T("common.preview")))
                    PreviewRequested?.Invoke(action.Id);
                Line(new Rect(8, rowY + height, Mathf.Max(1, contentWidth - 16), 1));
                rowY += height + 1;
            }
            if (filtered.Length == 0) GUI.Label(new Rect(8, 8, Mathf.Max(1, contentWidth - 16), 44), T("actions.empty"), captionStyle);
            GUI.EndScrollView();
        }

        private bool Matches(ActionDefinition action)
        {
            return selectedCategory == 0 || DisplayCategory(action.Category) == Categories[selectedCategory];
        }

        private float ActionHeight(ActionDefinition action, float width)
            => Mathf.Max(48, LabelHeight(ActionLabel(action), Mathf.Max(1, width - 156)) + 20);
        private bool Disabled(string id) => Settings.DisabledActionIds.Contains(id);
        internal void SetAllActionsEnabled(bool enabled)
        {
            if (enabled) Settings.DisabledActionIds.Clear();
            else
            {
                foreach (var action in actions)
                    if (!Disabled(action.Id)) Settings.DisabledActionIds.Add(action.Id);
                PreviewStopped?.Invoke();
            }
            Changed?.Invoke();
        }
        private static string DisplayCategory(string category)
            => category == "drag" || category == "intro" || category == "dance" ? category :
               category == "sit" || category == "sleep" ? "sit" : "idle";
        private static int CategoryOrder(string category)
        { int index = Array.IndexOf(Categories, DisplayCategory(category)); return index < 0 ? Categories.Length : index; }
        private static string ActionLabel(ActionDefinition action)
            => Localization.CurrentLanguage == "zh" || Localization.CurrentLanguage == "zh-TW" ? action.Name :
                T("category." + DisplayCategory(action.Category)) + " · " + action.Id.Substring(action.Id.LastIndexOf('.') + 1) + " · " + action.Name;
        private int LanguageIndex()
        {
            for (int i = 0; i < Localization.AvailableCodes.Count; i++)
                if (Localization.AvailableCodes[i] == Localization.CurrentLanguage) return i;
            return 0;
        }

        private Rect PopupLocalBounds()
        {
            float height = Mathf.Min(Localization.AvailableCodes.Count * 34 + 12, Mathf.Max(46, workArea.height / Scale - 24));
            float x = languageButton.xMax - Mathf.Max(180, languageButton.width);
            float y = languageButton.yMax + 6;
            if (Bounds.y + (y + height) * Scale > workArea.yMax - 8) y = languageButton.y - height - 6;
            y = Mathf.Max((workArea.y - Bounds.y + 8) / Scale, y);
            return new Rect(x, y, Mathf.Max(180, languageButton.width), height);
        }
        private Rect PopupScreenBounds()
        {
            var local = PopupLocalBounds();
            return new Rect(Bounds.x + local.x * Scale, Bounds.y + local.y * Scale, local.width * Scale, local.height * Scale);
        }
        private void DrawLanguagePopup()
        {
            Rect popup = PopupLocalBounds();
            if (Event.current.type == EventType.MouseDown && !popup.Contains(Event.current.mousePosition) &&
                !languageButton.Contains(Event.current.mousePosition))
            { languagesOpen = false; return; }
            Surface(popup, Palette.Surface, true);
            languageScroll = GUI.BeginScrollView(new Rect(popup.x + 6, popup.y + 6, popup.width - 12, popup.height - 12),
                languageScroll, new Rect(0, 0, popup.width - 26, Localization.AvailableCodes.Count * 34),
                false, false, GUIStyle.none, theme.verticalScrollbar);
            for (int i = 0; i < Localization.AvailableCodes.Count; i++)
            {
                string code = Localization.AvailableCodes[i];
                if (!Button("settings.language." + code, new Rect(0, i * 34, popup.width - 26, 32),
                    Localization.AvailableNames[i], ButtonKind.MenuItem, Localization.CurrentLanguage == code)) continue;
                languagesOpen = false;
                if (code != Settings.LanguageCode)
                { Settings.LanguageCode = code; Localization.SetLanguage(code); Changed?.Invoke(); }
            }
            GUI.EndScrollView();
        }

        public void Dispose()
        {
            Close();
            foreach (var texture in themeTextures) UnityEngine.Object.Destroy(texture);
            themeTextures.Clear();
            interactions.Clear();
            if (theme != null) UnityEngine.Object.Destroy(theme);
            theme = null;
        }
    }
}
