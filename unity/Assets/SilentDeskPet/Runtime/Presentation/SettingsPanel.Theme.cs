using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace SilentDeskPet.Presentation
{
    public sealed partial class SettingsPanel
    {
        private static class Palette
        {
            internal static readonly Color Window = Rgb(0x17191C), Navigation = Rgb(0x131518),
                Surface = Rgb(0x1E2125), Control = Rgb(0x25292E), Hover = Rgb(0x2D3238),
                Line = Rgb(0x343A42), Text = Rgb(0xE8EBEF), Secondary = Rgb(0xA6AEB8),
                Muted = Rgb(0x89939F), Accent = Rgb(0x95CBB5), AccentHover = Rgb(0xACDAC7),
                AccentText = Rgb(0x17251F), Danger = Rgb(0xE59A9A);
            private static Color Rgb(int value)
                => new Color((value >> 16 & 255) / 255f, (value >> 8 & 255) / 255f, (value & 255) / 255f, 1);
        }
        private static class Metrics
        {
            internal const float Padding = 24, Navigation = 164, Control = 36, RowGap = 14, Transition = .15f;
            internal const int BodyFont = 14, CaptionFont = 12;
        }
        private enum ButtonKind { Secondary, Primary, Navigation, MenuItem }
        private sealed class BlendValue
        {
            internal float Value, From, Target;
            internal double Started;
            internal void Update(float target, double now, bool reduceMotion)
            {
                if (Target != target) { From = Value; Target = target; Started = now; }
                Value = reduceMotion ? target : Mathf.Lerp(From, Target, Mathf.Clamp01((float)((now - Started) / Metrics.Transition)));
            }
        }
        private sealed class Interaction
        {
            internal readonly BlendValue Hover = new BlendValue(), Selection = new BlendValue(), Focus = new BlendValue();
        }
        private readonly List<Texture2D> themeTextures = new List<Texture2D>();
        private readonly Dictionary<string, Interaction> interactions = new Dictionary<string, Interaction>();
        private GUISkin theme;
        private GUIStyle labelStyle, captionStyle, errorStyle, buttonStyle, navigationStyle, toggleHitStyle;
        private GUIStyle valueLabelStyle;
        private GUIStyle surfaceStyle, windowStyle, outlineStyle;
        private Texture2D white, circle;
        private bool motionReduced;

        private void EnsureTheme(GUISkin source)
        {
            if (theme != null) { theme.font = source.font; return; }
            motionReduced = ReadReducedMotion();
            theme = UnityEngine.Object.Instantiate(source);
            theme.font = source.font;
            white = RoundedTexture(2, 0, false);
            circle = RoundedTexture(32, 16, false);
            surfaceStyle = new GUIStyle(GUIStyle.none) {
                border = new RectOffset(9, 9, 9, 9), padding = new RectOffset(), margin = new RectOffset()
            };
            surfaceStyle.normal.background = RoundedTexture(32, 8, false);
            windowStyle = new GUIStyle(surfaceStyle) { border = new RectOffset(13, 13, 13, 13) };
            windowStyle.normal.background = RoundedTexture(48, 12, false);
            outlineStyle = new GUIStyle(surfaceStyle);
            outlineStyle.normal.background = RoundedTexture(32, 8, true);
            labelStyle = new GUIStyle(source.label) {
                fontSize = Metrics.BodyFont, wordWrap = true, alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(), margin = new RectOffset()
            };
            SetText(labelStyle, Palette.Text);
            valueLabelStyle = new GUIStyle(labelStyle) { alignment = TextAnchor.MiddleRight, wordWrap = false };
            SetText(valueLabelStyle, Color.white);
            captionStyle = new GUIStyle(labelStyle) { fontSize = Metrics.CaptionFont };
            SetText(captionStyle, Palette.Secondary);
            errorStyle = new GUIStyle(captionStyle);
            SetText(errorStyle, Palette.Danger);
            buttonStyle = new GUIStyle(GUIStyle.none) {
                fontSize = Metrics.BodyFont, wordWrap = true, alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(10, 10, 4, 4), margin = new RectOffset()
            };
            SetText(buttonStyle, Color.white);
            navigationStyle = new GUIStyle(buttonStyle) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(12, 10, 4, 4) };
            toggleHitStyle = new GUIStyle(GUIStyle.none) { padding = new RectOffset(), margin = new RectOffset() };
            PaintScrollbar(theme.verticalScrollbar, RoundedTexture(32, 8, false), Palette.Navigation);
            PaintScrollbar(theme.verticalScrollbarThumb, RoundedTexture(32, 8, false), Palette.Line);
            theme.verticalScrollbar.fixedWidth = 8;
            theme.verticalScrollbar.margin = new RectOffset(4, 0, 0, 0);
            theme.verticalScrollbarThumb.hover.textColor = Palette.Secondary;
            theme.verticalScrollbarThumb.hover.background = TintTexture(surfaceStyle.normal.background, Palette.Secondary);
            foreach (var style in new[] { theme.verticalScrollbarUpButton, theme.verticalScrollbarDownButton })
            { style.fixedHeight = 0; style.normal.background = null; }
        }

        private void PaintScrollbar(GUIStyle style, Texture2D shape, Color color)
        {
            style.border = new RectOffset(8, 8, 8, 8);
            var texture = TintTexture(shape, color);
            foreach (var state in States(style)) { state.background = texture; state.textColor = color; }
        }
        private Texture2D TintTexture(Texture2D shape, Color color)
        {
            var pixels = shape.GetPixels();
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color(color.r, color.g, color.b, pixels[i].a);
            return StoreTexture(shape.width, shape.height, pixels);
        }
        private Texture2D RoundedTexture(int size, float radius, bool outline)
        {
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float qx = Mathf.Abs(x + .5f - size / 2f) - (size / 2f - radius);
                    float qy = Mathf.Abs(y + .5f - size / 2f) - (size / 2f - radius);
                    float distance = Mathf.Sqrt(Mathf.Max(qx, 0) * Mathf.Max(qx, 0) + Mathf.Max(qy, 0) * Mathf.Max(qy, 0)) +
                        Mathf.Min(Mathf.Max(qx, qy), 0) - radius;
                    float alpha = Mathf.Clamp01(.5f - distance);
                    if (outline) alpha *= Mathf.Clamp01(distance + 1.5f);
                    pixels[y * size + x] = new Color(1, 1, 1, alpha);
                }
            }
            return StoreTexture(size, size, pixels);
        }
        private Texture2D StoreTexture(int width, int height, Color[] pixels)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true) {
                hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear
            };
            texture.SetPixels(pixels);
            texture.Apply();
            themeTextures.Add(texture);
            return texture;
        }
        private static GUIStyleState[] States(GUIStyle style)
            => new[] { style.normal, style.hover, style.active, style.focused, style.onNormal, style.onHover, style.onActive, style.onFocused };
        private static void SetText(GUIStyle style, Color color)
        { foreach (var state in States(style)) state.textColor = color.gamma; }
        private Interaction GetInteraction(string id, Rect rect, bool selected)
        {
            if (!interactions.TryGetValue(id, out var state)) { state = new Interaction(); interactions.Add(id, state); }
            double now = Time.realtimeSinceStartupAsDouble;
            state.Hover.Update(GUI.enabled && rect.Contains(Event.current.mousePosition) ? 1 : 0, now, motionReduced);
            state.Selection.Update(selected ? 1 : 0, now, motionReduced);
            state.Focus.Update(GUI.GetNameOfFocusedControl() == id ? 1 : 0, now, motionReduced);
            return state;
        }
        private void Surface(Rect rect, Color color, bool large = false)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.Box(rect, GUIContent.none, large ? windowStyle : surfaceStyle);
            GUI.color = previous;
        }
        private void Line(Rect rect)
        {
            Color previous = GUI.color;
            GUI.color = Palette.Line;
            GUI.DrawTexture(rect, white);
            GUI.color = previous;
        }
        private void DrawPill(Rect rect, Color color)
        {
            if (rect.width <= 0 || rect.height <= 0) return;
            float h = rect.height;
            Color previous = GUI.color;
            GUI.color = color;
            if (rect.width <= h)
                GUI.DrawTexture(rect, circle);
            else
            {
                GUI.DrawTexture(new Rect(rect.x, rect.y, h, h), circle);
                GUI.DrawTexture(new Rect(rect.xMax - h, rect.y, h, h), circle);
                GUI.DrawTexture(new Rect(rect.x + h * .5f, rect.y, rect.width - h, h), white);
            }
            GUI.color = previous;
        }

        private float SizeSlider(string id, Rect rowRect, Rect controlRect, float currentDip, float minDip, float maxDip,
            float pixelScale, bool interactive, ref bool dragging, out bool hovered, out bool changed)
        {
            changed = false;
            float safeScale = float.IsNaN(pixelScale) || float.IsInfinity(pixelScale) || pixelScale <= 0 ? 1f : pixelScale;
            const float valueWidth = 64f, gap = 8f;
            var valueRect = new Rect(controlRect.xMax - valueWidth, controlRect.y, valueWidth, controlRect.height);
            var trackHit = new Rect(controlRect.x, controlRect.y, Mathf.Max(32f, controlRect.width - valueWidth - gap), controlRect.height);
            const float trackHeight = 6f, knobSize = 16f, knobRadius = knobSize * .5f;
            float knobMinX = trackHit.x + knobRadius;
            float knobMaxX = Mathf.Max(knobMinX, trackHit.xMax - knobRadius);
            var trackRect = new Rect(trackHit.x, trackHit.y + (trackHit.height - trackHeight) * .5f, trackHit.width, trackHeight);

            var evt = Event.current;
            int controlId = GUIUtility.GetControlID(id.GetHashCode(), FocusType.Passive, trackHit);
            hovered = interactive && rowRect.Contains(evt.mousePosition);
            bool trackHovered = interactive && trackHit.Contains(evt.mousePosition);
            bool pressed = evt.type == EventType.MouseDown && evt.button == 0 && trackHovered;
            bool ownsControl = GUIUtility.hotControl == controlId;
            if (dragging && (!interactive || (evt.type == EventType.Repaint && !Input.GetMouseButton(0))))
            {
                dragging = false;
                if (ownsControl) GUIUtility.hotControl = 0;
            }

            float SnapDip(float rawDip)
            {
                float clamped = Mathf.Clamp(rawDip, minDip, maxDip);
                float px = Mathf.Round(clamped * safeScale);
                return Mathf.Clamp(px / safeScale, minDip, maxDip);
            }

            if (interactive)
            {
                float next = currentDip;
                if (pressed || (evt.type == EventType.MouseDrag && dragging && ownsControl))
                {
                    if (pressed)
                    {
                        dragging = true;
                        sizeSliderControlId = controlId;
                        GUIUtility.hotControl = controlId;
                    }
                    float t = Mathf.InverseLerp(knobMinX, knobMaxX, evt.mousePosition.x);
                    next = SnapDip(Mathf.Lerp(minDip, maxDip, t));
                    evt.Use();
                }
                else if (evt.type == EventType.MouseUp && dragging && (ownsControl || evt.button == 0))
                {
                    dragging = false;
                    if (ownsControl) GUIUtility.hotControl = 0;
                    evt.Use();
                }
                else if (evt.type == EventType.ScrollWheel && hovered && Mathf.Abs(evt.delta.y) > .001f)
                {
                    float deltaY = evt.delta.y;
                    float dipDelta = (-deltaY / 3f) * 12f;
                    if (Mathf.Abs(dipDelta * safeScale) < 1f) dipDelta = Mathf.Sign(-deltaY) / safeScale;
                    next = SnapDip(currentDip + dipDelta);
                    evt.Use();
                }
                if (Mathf.Abs(next - currentDip) > .001f)
                {
                    currentDip = next;
                    changed = true;
                }
            }

            var state = GetInteraction(id, rowRect, dragging);
            float highlight = Mathf.Max(state.Hover.Value, dragging ? 1f : 0f);
            if (evt.type == EventType.Repaint)
            {
                float norm = Mathf.InverseLerp(minDip, maxDip, currentDip);
                float knobX = Mathf.Lerp(knobMinX, knobMaxX, norm);
                DrawPill(trackRect, Palette.Line);
                var fillRect = new Rect(trackRect.x, trackRect.y,
                    Mathf.Max(trackHeight, knobX - trackRect.x + trackHeight * .5f), trackHeight);
                DrawPill(fillRect, Color.Lerp(Palette.Accent, Palette.AccentHover, highlight));
                if (highlight > 0)
                {
                    Color halo = Palette.Accent;
                    halo.a = .32f * highlight;
                    DrawPill(new Rect(knobX - 10f, trackHit.center.y - 10f, 20f, 20f), halo);
                }
                var knobRect = new Rect(knobX - knobRadius, trackHit.center.y - knobRadius, knobSize, knobSize);
                DrawPill(knobRect, Color.Lerp(Palette.Text, Color.white, highlight));
            }

            int displayPx = Mathf.RoundToInt(currentDip * safeScale);
            Color previous = GUI.contentColor;
            GUI.contentColor = Color.Lerp(Palette.Text, Palette.Accent, highlight).gamma;
            GUI.Label(valueRect, displayPx + " px", valueLabelStyle);
            GUI.contentColor = previous;
            return currentDip;
        }

        private void FocusBorder(Rect rect, float amount)
        {
            if (amount <= .001f) return;
            Color previous = GUI.color;
            var color = Palette.Accent; color.a = amount;
            GUI.color = color;
            GUI.Box(rect, GUIContent.none, outlineStyle);
            GUI.color = previous;
        }
        private bool Button(string id, Rect rect, string text, ButtonKind kind = ButtonKind.Secondary,
            bool selected = false, bool enabled = true)
        {
            bool originalEnabled = GUI.enabled;
            GUI.enabled = originalEnabled && enabled;
            var state = GetInteraction(id, rect, selected);
            Color background = kind == ButtonKind.Primary ? Palette.Accent :
                kind == ButtonKind.Navigation ? Palette.Navigation : kind == ButtonKind.MenuItem ? Palette.Surface : Palette.Control;
            Color hovered = kind == ButtonKind.Primary ? Palette.AccentHover : Palette.Hover;
            background = Color.Lerp(background, hovered, state.Hover.Value);
            background = Color.Lerp(background, Color.Lerp(Palette.Control, Palette.Accent, .17f), state.Selection.Value);
            if (GUI.enabled && rect.Contains(Event.current.mousePosition) && Input.GetMouseButton(0))
                background = Color.Lerp(background, Color.black, .15f);
            if (!GUI.enabled) background.a = .45f;
            Surface(rect, background);
            FocusBorder(rect, state.Focus.Value);
            Color previous = GUI.contentColor;
            GUI.contentColor = (kind == ButtonKind.Primary ? Palette.AccentText : selected ? Palette.Accent : Palette.Text).gamma;
            GUI.SetNextControlName(id);
            bool clicked = GUI.Button(rect, text,
                kind == ButtonKind.Navigation || kind == ButtonKind.MenuItem ? navigationStyle : buttonStyle);
            GUI.contentColor = previous;
            GUI.enabled = originalEnabled;
            return clicked;
        }
        private bool Toggle(string id, Rect rect, string label, bool value)
        {
            var state = GetInteraction(id, rect, value);
            GUI.Label(new Rect(rect.x, rect.y, Mathf.Max(1, rect.width - 58), rect.height), label, labelStyle);
            Rect track = new Rect(rect.xMax - 40, rect.y + (rect.height - 22) / 2, 40, 22);
            Surface(track, Color.Lerp(Palette.Line, Palette.Accent, state.Selection.Value));
            Color previous = GUI.color;
            GUI.color = value ? Palette.AccentText : Palette.Text;
            GUI.DrawTexture(new Rect(track.x + 3 + state.Selection.Value * 18, track.y + 3, 16, 16), circle);
            GUI.color = previous;
            FocusBorder(new Rect(track.x - 2, track.y - 2, track.width + 4, track.height + 4), state.Focus.Value);
            GUI.SetNextControlName(id);
            return GUI.Toggle(rect, value, GUIContent.none, toggleHitStyle);
        }
        private float LabelHeight(string text, float width)
            => labelStyle == null ? 20 : labelStyle.CalcHeight(new GUIContent(text), Mathf.Max(1, width));
        private float RowHeight(float width, string label, float controlWidth)
        {
            bool stack = width - controlWidth - Metrics.RowGap < 108;
            return stack ? LabelHeight(label, width) + 8 + Metrics.Control :
                Mathf.Max(Metrics.Control, LabelHeight(label, width - controlWidth - Metrics.RowGap));
        }
        private static Rect Segment(Rect rect, int index, int count)
        {
            float width = (rect.width - (count - 1) * 4) / count;
            return new Rect(rect.x + index * (width + 4), rect.y, width, rect.height);
        }

        private static bool ReadReducedMotion()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            return SystemParametersInfo(0x1042, 0, out bool animate, 0) && !animate;
#else
            return false;
#endif
        }
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint action, uint parameter,
            [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);
    }
}
