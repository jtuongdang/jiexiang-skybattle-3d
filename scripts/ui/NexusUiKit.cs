using System.Collections.Generic;
using Godot;

namespace SkyBattle3D.UI;

/// <summary>
/// Shared Texture-Based UI & Layer-06 Dynamic Effects kit for SkyBattle Nexus:
/// - Loads and caches Retina UI chrome PNGs from res://assets/ui/nexus_kit/
/// - Builds crisp 9-patch StyleBoxTexture instances for panels, CTA buttons, sidebar nav, and cards
/// - Attaches subtle GPU light-sweep shaders and responsive micro-tweens.
/// </summary>
internal static class NexusUiKit
{
    private static readonly Dictionary<string, Texture2D?> Cache = new();
    private static Shader? _shimmerShader;

    public static readonly Color GoldBright = new("FFE29A");
    public static readonly Color GoldWarm = new("F6C465");
    public static readonly Color CyanAccent = new("5EE2FF");
    public static readonly Color PearlText = new("F6F8FC");
    public static readonly Color MutedSlate = new("A7B9CE");

    public static Texture2D? Tex(string kitFileName)
    {
        if (Cache.TryGetValue(kitFileName, out Texture2D? cached)) return cached;
        string path = kitFileName.StartsWith("res://") ? kitFileName : $"res://assets/ui/nexus_kit/{kitFileName}";
        Texture2D? loaded = LoginSceneController.LoadUiTexture(path);
        Cache[kitFileName] = loaded;
        return loaded;
    }

    public static Texture2D? LoadAircraftThumb(string codeId) =>
        Tex($"res://assets/ui/aircraft_thumbs/{codeId}.png");

    public static void InvalidateAircraftThumbCache()
    {
        var keys = new List<string>();
        foreach (string k in Cache.Keys)
            if (k.StartsWith("res://assets/ui/aircraft_thumbs/")) keys.Add(k);
        foreach (string k in keys) Cache.Remove(k);
    }

    public static StyleBoxTexture NinePatch(
        string kitFileName,
        float marginLeft, float marginTop, float marginRight, float marginBottom,
        float contentLeft = -1, float contentTop = -1, float contentRight = -1, float contentBottom = -1,
        Color? modulate = null)
    {
        var style = new StyleBoxTexture
        {
            Texture = Tex(kitFileName),
            TextureMarginLeft = marginLeft,
            TextureMarginTop = marginTop,
            TextureMarginRight = marginRight,
            TextureMarginBottom = marginBottom,
            AxisStretchHorizontal = StyleBoxTexture.AxisStretchMode.Stretch,
            AxisStretchVertical = StyleBoxTexture.AxisStretchMode.Stretch,
            ModulateColor = modulate ?? Colors.White
        };
        if (contentLeft >= 0) style.ContentMarginLeft = contentLeft;
        if (contentTop >= 0) style.ContentMarginTop = contentTop;
        if (contentRight >= 0) style.ContentMarginRight = contentRight;
        if (contentBottom >= 0) style.ContentMarginBottom = contentBottom;
        return style;
    }

    public static StyleBoxTexture PanelGlassGold(float padH = 24, float padV = 22) =>
        NinePatch("panel_glass_gold.png", 48, 48, 48, 48, padH, padV, padH, padV);

    public static StyleBoxTexture BannerGoldPlaque(float padH = 26, float padV = 10) =>
        NinePatch("banner_gold_plaque.png", 44, 34, 44, 34, padH, padV, padH, padV);

    public static StyleBoxTexture DockFleetTray(float padH = 18, float padV = 14) =>
        NinePatch("dock_fleet_tray.png", 42, 42, 42, 42, padH, padV, padH, padV);

    public static void StylePrimaryCtaButton(Button button, int fontSize = 26, bool attachShimmer = true)
    {
        var normal = NinePatch("cta_gold_normal.png", 58, 20, 58, 20, 30, 10, 30, 10);
        var hover = NinePatch("cta_gold_hover.png", 58, 20, 58, 20, 30, 10, 30, 10);
        var pressed = NinePatch("cta_gold_pressed.png", 58, 20, 58, 20, 30, 11, 30, 9);
        var disabled = NinePatch("cta_gold_pressed.png", 58, 20, 58, 20, 30, 10, 30, 10, new Color(0.55f, 0.55f, 0.58f, 0.72f));

        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", hover);
        button.AddThemeStyleboxOverride("disabled", disabled);
        button.AddThemeStyleboxOverride("focus", hover);

        button.AddThemeFontSizeOverride("font_size", fontSize);
        button.AddThemeColorOverride("font_color", Colors.White);
        button.AddThemeColorOverride("font_hover_color", new Color("FFFDF5"));
        button.AddThemeColorOverride("font_pressed_color", new Color("FFE9B5"));
        button.AddThemeColorOverride("font_disabled_color", new Color(0.75f, 0.75f, 0.78f, 0.8f));
        button.AddThemeColorOverride("font_outline_color", new Color("3A1E04"));
        button.AddThemeConstantOverride("outline_size", 4);
        button.MouseDefaultCursorShape = Control.CursorShape.PointingHand;

        if (attachShimmer) AttachShimmerSweep(button, cycleSeconds: 3.6f);
        AttachHoverMicroTween(button, hoverScale: 1.022f);
    }

    public static void StyleNavButton(Button button, int fontSize = 18)
    {
        var idle = NinePatch("nav_idle.png", 26, 22, 26, 22, 20, 8, 16, 8);
        var hover = NinePatch("nav_hover.png", 26, 22, 26, 22, 20, 8, 16, 8);
        var active = NinePatch("nav_active.png", 26, 22, 26, 22, 20, 8, 16, 8);

        button.AddThemeStyleboxOverride("normal", idle);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", active);
        button.AddThemeStyleboxOverride("hover_pressed", active);
        button.AddThemeStyleboxOverride("focus", hover);

        button.AddThemeFontSizeOverride("font_size", fontSize);
        button.AddThemeColorOverride("font_color", new Color("DCE8F5"));
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_hover_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_outline_color", new Color("08111D"));
        button.AddThemeConstantOverride("outline_size", 3);
        button.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
        AttachHoverMicroTween(button, hoverScale: 1.018f);
    }

    public static void StyleAircraftCardButton(Button button)
    {
        var idle = NinePatch("card_aircraft_idle.png", 26, 26, 26, 26, 10, 8, 10, 8);
        var hover = NinePatch("card_aircraft_idle.png", 26, 26, 26, 26, 10, 8, 10, 8, new Color(1.25f, 1.22f, 1.15f, 1f));
        var selected = NinePatch("card_aircraft_selected.png", 28, 28, 28, 28, 10, 8, 10, 8);

        button.AddThemeStyleboxOverride("normal", idle);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", selected);
        button.AddThemeStyleboxOverride("hover_pressed", selected);
        button.AddThemeStyleboxOverride("focus", hover);
        button.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
    }

    public static void AttachShimmerSweep(Control target, float cycleSeconds = 4.0f)
    {
        if (target.GetNodeOrNull<ColorRect>("NexusShimmerSweep") != null) return;
        _shimmerShader ??= GD.Load<Shader>("res://shaders/NexusShimmer.gdshader");
        if (_shimmerShader == null) return;

        var mat = new ShaderMaterial { Shader = _shimmerShader };
        mat.SetShaderParameter("cycle_seconds", cycleSeconds);
        var rect = new ColorRect
        {
            Name = "NexusShimmerSweep",
            Material = mat,
            Color = Colors.White,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        rect.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        target.AddChild(rect);
    }

    public static void AttachHoverMicroTween(Control target, float hoverScale = 1.02f)
    {
        target.Resized += () => target.PivotOffset = target.Size * 0.5f;
        target.MouseEntered += () =>
        {
            if (!GodotObject.IsInstanceValid(target) || !target.IsInsideTree()) return;
            target.PivotOffset = target.Size * 0.5f;
            Tween tween = target.CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
            tween.TweenProperty(target, "scale", Vector2.One * hoverScale, 0.12);
        };
        target.MouseExited += () =>
        {
            if (!GodotObject.IsInstanceValid(target) || !target.IsInsideTree()) return;
            target.PivotOffset = target.Size * 0.5f;
            Tween tween = target.CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
            tween.TweenProperty(target, "scale", Vector2.One, 0.14);
        };
    }
}
