using System;
using Godot;

namespace SilentDeskPetCompanion;

public sealed class SetupBanner
{
    private CanvasLayer? layer;
    public bool Dismissed { get; private set; }

    public SetupBanner(SceneTree tree, PetBridgeClient bridge)
    {
        bool zh = OS.GetLocale().StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        layer = new CanvasLayer { Layer = 120, Name = "SilentDeskPetSetup" };
        tree.Root.AddChild(layer);
        var overlay = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(overlay);
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(384, 0),
            GrowHorizontal = Control.GrowDirection.Begin
        };
        overlay.AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        panel.OffsetLeft = -400;
        panel.OffsetRight = -16;
        panel.OffsetTop = 16;
        panel.OffsetBottom = 16;
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("#103B25"),
            BorderColor = new Color("#34A867"),
            BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2,
            CornerRadiusTopLeft = 8, CornerRadiusTopRight = 8,
            CornerRadiusBottomLeft = 8, CornerRadiusBottomRight = 8,
            ContentMarginLeft = 14, ContentMarginRight = 14,
            ContentMarginTop = 10, ContentMarginBottom = 12
        });

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 8);
        panel.AddChild(column);
        var heading = new HBoxContainer();
        column.AddChild(heading);
        var title = new Label
        {
            Text = zh ? "Silent 桌宠联动" : "Silent Desk Pet Companion",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        title.AddThemeFontSizeOverride("font_size", 18);
        heading.AddChild(title);
        var dismiss = new Button { Text = "×", TooltipText = zh ? "本次不再提示" : "Dismiss for this session" };
        heading.AddChild(dismiss);
        dismiss.Pressed += () => { Dismissed = true; Close(); };

        var message = new Label
        {
            Text = zh ? "未找到桌宠。下载并解压后，先运行一次启动桌宠.exe，再重试连接。"
                : "Pet not found. Download and extract it, run 启动桌宠.exe once, then retry.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        message.AddThemeFontSizeOverride("font_size", 16);
        column.AddChild(message);
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 8);
        column.AddChild(actions);
        var download = new Button { Text = zh ? "下载桌宠" : "Download Pet" };
        actions.AddChild(download);
        download.Pressed += () => OS.ShellOpen("https://github.com/HatrixXXX/SilentDeskPet/releases/latest");
        var retry = new Button { Text = zh ? "重试连接" : "Retry" };
        actions.AddChild(retry);
        retry.Pressed += () => { _ = bridge.TryConnectOrLaunchAsync(); };
    }

    public void Close()
    {
        if (layer == null) return;
        layer.Hide();
        layer.QueueFree();
        layer = null;
    }
}
