using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlassDock.Models;

/// <summary>
/// Standardized GlassDock visual theme format (Schema v1, file extension: .gtheme.json).
/// Designed to be clean, human-readable, and easy for users to customize, share, and import/export.
/// </summary>
public sealed class DockThemeDefinition
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "macos-dark-glass";
    public string Name { get; set; } = "macOS 深色透明玻璃";
    public string Author { get; set; } = "GlassDock";
    public string Description { get; set; } = "经典 macOS 扁平磨砂深色透明玻璃风格";
    public bool IsBuiltIn { get; set; }

    public ThemeBackgroundStyle Background { get; set; } = new();
    public ThemeBorderStyle Border { get; set; } = new();
    public ThemeShadowStyle Shadow { get; set; } = new();
    public ThemeElementsStyle Elements { get; set; } = new();

    public void Normalize()
    {
        SchemaVersion = 1;
        if (string.IsNullOrWhiteSpace(Id))
            Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
        if (string.IsNullOrWhiteSpace(Name))
            Name = "自定义主题";
        Author ??= "User";
        Description ??= string.Empty;

        Background ??= new ThemeBackgroundStyle();
        Border ??= new ThemeBorderStyle();
        Shadow ??= new ThemeShadowStyle();
        Elements ??= new ThemeElementsStyle();

        Background.GradientStart = NormalizeHexColor(Background.GradientStart, "#222630");
        Background.GradientEnd = NormalizeHexColor(Background.GradientEnd, "#161921");
        Background.GradientAngle = Math.Clamp(Background.GradientAngle, 0, 360);
        Background.FillOpacity = Math.Clamp(Background.FillOpacity, 0.05, 0.98);

        Border.Color = NormalizeHexColor(Border.Color, "#FFFFFF");
        Border.Thickness = Math.Clamp(Border.Thickness, 0.0, 4.0);
        Border.Opacity = Math.Clamp(Border.Opacity, 0.0, 1.0);
        Border.InnerHighlightColor = NormalizeHexColor(Border.InnerHighlightColor, "#FFFFFF");
        Border.InnerHighlightOpacity = Math.Clamp(Border.InnerHighlightOpacity, 0.0, 0.8);
        Border.CornerRadius = Math.Clamp(Border.CornerRadius, 0, 36);

        Shadow.Color = NormalizeHexColor(Shadow.Color, "#000000");
        Shadow.BlurRadius = Math.Clamp(Shadow.BlurRadius, 0, 48);
        Shadow.Depth = Math.Clamp(Shadow.Depth, 0, 20);
        Shadow.Opacity = Math.Clamp(Shadow.Opacity, 0.0, 0.85);

        Elements.TextColor = NormalizeHexColor(Elements.TextColor, "#F0F4FC");
        Elements.HoverBackground = NormalizeHexColor(Elements.HoverBackground, "#FFFFFF");
        Elements.HoverOpacity = Math.Clamp(Elements.HoverOpacity, 0.04, 0.65);
        Elements.DividerColor = NormalizeHexColor(Elements.DividerColor, "#FFFFFF");
        Elements.DividerOpacity = Math.Clamp(Elements.DividerOpacity, 0.05, 0.85);
        Elements.FrequentBadgeColor = NormalizeHexColor(Elements.FrequentBadgeColor, "#4DA3FF");
        Elements.IconTileCornerRadius = Math.Clamp(Elements.IconTileCornerRadius, 2, 24);
        Elements.CapsulePaddingHorizontal = Math.Clamp(Elements.CapsulePaddingHorizontal, 4, 28);
        Elements.CapsulePaddingVertical = Math.Clamp(Elements.CapsulePaddingVertical, 4, 24);
        Elements.ItemSpacing = Math.Clamp(Elements.ItemSpacing, 0, 16);
    }

    public DockThemeDefinition Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        Id = Id,
        Name = Name,
        Author = Author,
        Description = Description,
        IsBuiltIn = IsBuiltIn,
        Background = Background.Clone(),
        Border = Border.Clone(),
        Shadow = Shadow.Clone(),
        Elements = Elements.Clone()
    };

    public string ToFormattedJson()
    {
        return JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        });
    }

    public static DockThemeDefinition? FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var parsed = JsonSerializer.Deserialize<DockThemeDefinition>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        if (parsed is null) return null;
        parsed.IsBuiltIn = false;
        parsed.Normalize();
        return parsed;
    }

    public static string NormalizeHexColor(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        string trimmed = value.Trim();
        if (!trimmed.StartsWith('#')) trimmed = "#" + trimmed;
        if (trimmed.Length == 7 || trimmed.Length == 9)
        {
            for (int i = 1; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!isHex) return fallback;
            }
            return trimmed.ToUpperInvariant();
        }
        return fallback;
    }

    public static List<DockThemeDefinition> CreateBuiltInPresets() =>
    [
        new DockThemeDefinition
        {
            Id = "macos-dark-glass",
            Name = "macOS 深色透明玻璃",
            Author = "GlassDock",
            Description = "经典 macOS 深色半透明扁平胶囊，1px 高光描边与柔和阴影",
            IsBuiltIn = true,
            Background = new ThemeBackgroundStyle { GradientStart = "#222630", GradientEnd = "#161921", GradientAngle = 90, FillOpacity = 0.62 },
            Border = new ThemeBorderStyle { Color = "#FFFFFF", Thickness = 1.0, Opacity = 0.34, InnerHighlightColor = "#FFFFFF", InnerHighlightOpacity = 0.14, CornerRadius = 18 },
            Shadow = new ThemeShadowStyle { Enabled = true, Color = "#000000", BlurRadius = 22, Depth = 4, Opacity = 0.42 },
            Elements = new ThemeElementsStyle { TextColor = "#F0F4FC", HoverBackground = "#FFFFFF", HoverOpacity = 0.18, DividerColor = "#FFFFFF", DividerOpacity = 0.25, FrequentBadgeColor = "#4DA3FF", IconTileCornerRadius = 11, CapsulePaddingHorizontal = 10, CapsulePaddingVertical = 8, ItemSpacing = 4 }
        },
        new DockThemeDefinition
        {
            Id = "macos-light-frost",
            Name = "macOS 浅色磨砂玻璃",
            Author = "GlassDock",
            Description = "明亮清透的浅色苹果风磨砂质感，适合浅色桌面壁纸",
            IsBuiltIn = true,
            Background = new ThemeBackgroundStyle { GradientStart = "#F6F9FF", GradientEnd = "#E2E9F6", GradientAngle = 90, FillOpacity = 0.72 },
            Border = new ThemeBorderStyle { Color = "#FFFFFF", Thickness = 1.1, Opacity = 0.72, InnerHighlightColor = "#B4C3DC", InnerHighlightOpacity = 0.32, CornerRadius = 18 },
            Shadow = new ThemeShadowStyle { Enabled = true, Color = "#000000", BlurRadius = 20, Depth = 4, Opacity = 0.22 },
            Elements = new ThemeElementsStyle { TextColor = "#1A202C", HoverBackground = "#000000", HoverOpacity = 0.13, DividerColor = "#5A6982", DividerOpacity = 0.32, FrequentBadgeColor = "#2B7DE9", IconTileCornerRadius = 11, CapsulePaddingHorizontal = 10, CapsulePaddingVertical = 8, ItemSpacing = 4 }
        },
        new DockThemeDefinition
        {
            Id = "midnight-cyber",
            Name = "午夜冰蓝极简",
            Author = "GlassDock",
            Description = "深邃午夜蓝玻璃配合冰蓝色扁平细边框，冷静科技感",
            IsBuiltIn = true,
            Background = new ThemeBackgroundStyle { GradientStart = "#0E1628", GradientEnd = "#080D18", GradientAngle = 115, FillOpacity = 0.68 },
            Border = new ThemeBorderStyle { Color = "#7AC0FF", Thickness = 1.0, Opacity = 0.45, InnerHighlightColor = "#FFFFFF", InnerHighlightOpacity = 0.12, CornerRadius = 16 },
            Shadow = new ThemeShadowStyle { Enabled = true, Color = "#00142E", BlurRadius = 26, Depth = 5, Opacity = 0.50 },
            Elements = new ThemeElementsStyle { TextColor = "#E6F1FF", HoverBackground = "#7AC0FF", HoverOpacity = 0.22, DividerColor = "#7AC0FF", DividerOpacity = 0.30, FrequentBadgeColor = "#38BDF8", IconTileCornerRadius = 10, CapsulePaddingHorizontal = 11, CapsulePaddingVertical = 8, ItemSpacing = 4 }
        },
        new DockThemeDefinition
        {
            Id = "warm-sakura-amber",
            Name = "暖雾樱琥珀",
            Author = "GlassDock",
            Description = "柔和暖色半透明磨砂，搭配精致淡金边框，适配二次元与柔和壁纸",
            IsBuiltIn = true,
            Background = new ThemeBackgroundStyle { GradientStart = "#2D222B", GradientEnd = "#1E1722", GradientAngle = 100, FillOpacity = 0.58 },
            Border = new ThemeBorderStyle { Color = "#FFD6B8", Thickness = 1.0, Opacity = 0.42, InnerHighlightColor = "#FFE8D6", InnerHighlightOpacity = 0.16, CornerRadius = 20 },
            Shadow = new ThemeShadowStyle { Enabled = true, Color = "#140A12", BlurRadius = 22, Depth = 4, Opacity = 0.38 },
            Elements = new ThemeElementsStyle { TextColor = "#FFF4EC", HoverBackground = "#FFD6B8", HoverOpacity = 0.20, DividerColor = "#FFD6B8", DividerOpacity = 0.28, FrequentBadgeColor = "#F5B742", IconTileCornerRadius = 12, CapsulePaddingHorizontal = 11, CapsulePaddingVertical = 8, ItemSpacing = 4 }
        },
        new DockThemeDefinition
        {
            Id = "crystal-outline",
            Name = "极简高透线框",
            Author = "GlassDock",
            Description = "极低底色遮挡 + 利落细描边，最大程度展示壁纸原貌",
            IsBuiltIn = true,
            Background = new ThemeBackgroundStyle { GradientStart = "#181C24", GradientEnd = "#10131A", GradientAngle = 90, FillOpacity = 0.28 },
            Border = new ThemeBorderStyle { Color = "#FFFFFF", Thickness = 1.0, Opacity = 0.48, InnerHighlightColor = "#FFFFFF", InnerHighlightOpacity = 0.10, CornerRadius = 22 },
            Shadow = new ThemeShadowStyle { Enabled = true, Color = "#000000", BlurRadius = 16, Depth = 2, Opacity = 0.26 },
            Elements = new ThemeElementsStyle { TextColor = "#FFFFFF", HoverBackground = "#FFFFFF", HoverOpacity = 0.22, DividerColor = "#FFFFFF", DividerOpacity = 0.32, FrequentBadgeColor = "#60D394", IconTileCornerRadius = 12, CapsulePaddingHorizontal = 10, CapsulePaddingVertical = 7, ItemSpacing = 5 }
        }
    ];
}

public sealed class ThemeBackgroundStyle
{
    public string GradientStart { get; set; } = "#222630";
    public string GradientEnd { get; set; } = "#161921";
    public double GradientAngle { get; set; } = 90;
    public double FillOpacity { get; set; } = 0.62;

    public ThemeBackgroundStyle Clone() => new()
    {
        GradientStart = GradientStart,
        GradientEnd = GradientEnd,
        GradientAngle = GradientAngle,
        FillOpacity = FillOpacity
    };
}

public sealed class ThemeBorderStyle
{
    public string Color { get; set; } = "#FFFFFF";
    public double Thickness { get; set; } = 1.0;
    public double Opacity { get; set; } = 0.34;
    public string InnerHighlightColor { get; set; } = "#FFFFFF";
    public double InnerHighlightOpacity { get; set; } = 0.14;
    public double CornerRadius { get; set; } = 18;

    public ThemeBorderStyle Clone() => new()
    {
        Color = Color,
        Thickness = Thickness,
        Opacity = Opacity,
        InnerHighlightColor = InnerHighlightColor,
        InnerHighlightOpacity = InnerHighlightOpacity,
        CornerRadius = CornerRadius
    };
}

public sealed class ThemeShadowStyle
{
    public bool Enabled { get; set; } = true;
    public string Color { get; set; } = "#000000";
    public double BlurRadius { get; set; } = 22;
    public double Depth { get; set; } = 4;
    public double Opacity { get; set; } = 0.42;

    public ThemeShadowStyle Clone() => new()
    {
        Enabled = Enabled,
        Color = Color,
        BlurRadius = BlurRadius,
        Depth = Depth,
        Opacity = Opacity
    };
}

public sealed class ThemeElementsStyle
{
    public string TextColor { get; set; } = "#F0F4FC";
    public string HoverBackground { get; set; } = "#FFFFFF";
    public double HoverOpacity { get; set; } = 0.18;
    public string DividerColor { get; set; } = "#FFFFFF";
    public double DividerOpacity { get; set; } = 0.25;
    public string FrequentBadgeColor { get; set; } = "#4DA3FF";
    public double IconTileCornerRadius { get; set; } = 11;
    public double CapsulePaddingHorizontal { get; set; } = 10;
    public double CapsulePaddingVertical { get; set; } = 8;
    public double ItemSpacing { get; set; } = 4;

    public ThemeElementsStyle Clone() => new()
    {
        TextColor = TextColor,
        HoverBackground = HoverBackground,
        HoverOpacity = HoverOpacity,
        DividerColor = DividerColor,
        DividerOpacity = DividerOpacity,
        FrequentBadgeColor = FrequentBadgeColor,
        IconTileCornerRadius = IconTileCornerRadius,
        CapsulePaddingHorizontal = CapsulePaddingHorizontal,
        CapsulePaddingVertical = CapsulePaddingVertical,
        ItemSpacing = ItemSpacing
    };
}
