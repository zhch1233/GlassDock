using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Extracts and caches crisp native Windows Shell icons (ExtraLarge / Large) for apps, folders, files, and tools.
/// </summary>
public sealed class IconService
{
    private readonly ConcurrentDictionary<string, ImageSource> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ImageSource GetIcon(string targetPath, DockItemKind kind, string? customIconPath = null)
    {
        string lookup = !string.IsNullOrWhiteSpace(customIconPath) && File.Exists(customIconPath)
            ? customIconPath
            : ResolveExecutableOrPath(targetPath);

        string cacheKey = $"{kind}|{lookup}";
        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached;

        ImageSource icon = kind switch
        {
            DockItemKind.SystemAction => CreateSystemActionIcon(targetPath),
            DockItemKind.WebUrl => !string.IsNullOrWhiteSpace(customIconPath) && File.Exists(customIconPath)
                ? (ExtractIconCore(lookup, kind) ?? CreateWebUrlIcon(targetPath))
                : CreateWebUrlIcon(targetPath),
            _ => ExtractIconCore(lookup, kind) ?? CreateFallbackIcon(kind)
        };
        if (icon.CanFreeze && !icon.IsFrozen)
            icon.Freeze();

        if (_cache.Count > 512)
        {
            _cache.Clear();
        }
        _cache.TryAdd(cacheKey, icon);
        return icon;
    }

    public void ClearCache() => _cache.Clear();

    private static string ResolveExecutableOrPath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return string.Empty;

        string expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"'));

        if (File.Exists(expanded) || Directory.Exists(expanded))
            return expanded;

        // Resolve common Windows tools like notepad.exe, explorer.exe, powershell.exe via System32 / PATH
        string sys32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), expanded);
        if (File.Exists(sys32)) return sys32;

        string winDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), expanded);
        if (File.Exists(winDir)) return winDir;

        string psDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", expanded);
        if (File.Exists(psDir)) return psDir;

        return expanded;
    }

    private static ImageSource? ExtractIconCore(string path, DockItemKind kind)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            // Direct image file custom icon support (.png, .ico, .jpg)
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (File.Exists(path) && ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 64;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }

            bool isDirectory = kind == DockItemKind.Folder || Directory.Exists(path);
            bool exists = isDirectory ? Directory.Exists(path) : File.Exists(path);

            uint fileAttr = isDirectory ? Win32Interop.FILE_ATTRIBUTE_DIRECTORY : Win32Interop.FILE_ATTRIBUTE_NORMAL;
            uint flags = Win32Interop.SHGFI_SYSICONINDEX;
            if (!exists)
                flags |= Win32Interop.SHGFI_USEFILEATTRIBUTES;

            var shfi = new Win32Interop.SHFILEINFO();
            IntPtr result = Win32Interop.SHGetFileInfo(
                path,
                fileAttr,
                ref shfi,
                (uint)Marshal.SizeOf(shfi),
                flags);

            if (result != IntPtr.Zero)
            {
                var imageSource = TryExtractFromSystemImageList(shfi.iIcon, Win32Interop.SHIL_EXTRALARGE);
                if (imageSource is not null)
                    return imageSource;
            }

            // Fallback to SHGFI_ICON | SHGFI_LARGEICON
            var shfiFallback = new Win32Interop.SHFILEINFO();
            uint fallbackFlags = Win32Interop.SHGFI_ICON | Win32Interop.SHGFI_LARGEICON;
            if (!exists)
                fallbackFlags |= Win32Interop.SHGFI_USEFILEATTRIBUTES;

            _ = Win32Interop.SHGetFileInfo(
                path,
                fileAttr,
                ref shfiFallback,
                (uint)Marshal.SizeOf(shfiFallback),
                fallbackFlags);

            if (shfiFallback.hIcon != IntPtr.Zero)
            {
                try
                {
                    return ConvertHIconToImageSource(shfiFallback.hIcon);
                }
                finally
                {
                    Win32Interop.DestroyIcon(shfiFallback.hIcon);
                }
            }
        }
        catch
        {
            // Fall through to clean vector fallback icon.
        }

        return null;
    }

    private static ImageSource? TryExtractFromSystemImageList(int iconIndex, int shilSize)
    {
        try
        {
            var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
            int hr = Win32Interop.SHGetImageList(shilSize, ref iid, out var imageList);
            if (hr != 0 || imageList is null)
                return null;

            try
            {
                hr = imageList.GetIcon(iconIndex, Win32Interop.ILD_TRANSPARENT, out IntPtr hIcon);
                if (hr != 0 || hIcon == IntPtr.Zero)
                    return null;

                try
                {
                    return ConvertHIconToImageSource(hIcon);
                }
                finally
                {
                    Win32Interop.DestroyIcon(hIcon);
                }
            }
            finally
            {
                if (Marshal.IsComObject(imageList))
                    Marshal.ReleaseComObject(imageList);
            }
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource ConvertHIconToImageSource(IntPtr hIcon)
    {
        var source = Imaging.CreateBitmapSourceFromHIcon(
            hIcon,
            Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        source.Freeze();
        return source;
    }

    private static ImageSource CreateSystemActionIcon(string actionId)
    {
        string normalized = (actionId ?? string.Empty).Trim().ToLowerInvariant();
        var (accent, glyph) = normalized switch
        {
            "sys:recyclebin" => (Color.FromRgb(94, 198, 152), "🗑"),
            "sys:taskmgr" => (Color.FromRgb(74, 163, 255), "⚡"),
            "sys:settings" => (Color.FromRgb(136, 152, 248), "⚙"),
            "sys:screenshot" => (Color.FromRgb(245, 166, 66), "✂"),
            "sys:mute" => (Color.FromRgb(236, 108, 134), "🔇"),
            "sys:lock" => (Color.FromRgb(186, 132, 255), "🔒"),
            "sys:sleep" => (Color.FromRgb(102, 140, 232), "🌙"),
            _ => (Color.FromRgb(124, 156, 255), "★")
        };

        return RenderGlyphBadgeIcon(accent, glyph);
    }

    private static ImageSource CreateWebUrlIcon(string url)
    {
        string letter = "🌐";
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                string host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? uri.Host[4..]
                    : uri.Host;
                if (host.Length > 0 && char.IsLetterOrDigit(host[0]))
                    letter = char.ToUpperInvariant(host[0]).ToString();
            }
        }
        catch { }

        return RenderGlyphBadgeIcon(Color.FromRgb(64, 156, 255), letter);
    }

    private static ImageSource RenderGlyphBadgeIcon(Color accent, string glyph)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var grad = new LinearGradientBrush(
                Color.FromArgb(245, (byte)Math.Min(255, accent.R + 25), (byte)Math.Min(255, accent.G + 25), (byte)Math.Min(255, accent.B + 25)),
                Color.FromArgb(235, (byte)(accent.R * 0.65), (byte)(accent.G * 0.65), (byte)(accent.B * 0.65)),
                new Point(0, 0), new Point(1, 1));
            var borderPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), 1.5);
            dc.DrawRoundedRectangle(grad, borderPen, new Rect(4, 4, 56, 56), 14, 14);

            var formatted = new FormattedText(
                glyph,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Emoji, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                26,
                Brushes.White,
                1.0);

            double x = (64 - formatted.Width) / 2.0;
            double y = (64 - formatted.Height) / 2.0;
            dc.DrawText(formatted, new Point(x, y));
        }

        var rtb = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    private static ImageSource CreateFallbackIcon(DockItemKind kind)
    {
        var accent = kind switch
        {
            DockItemKind.Folder => Color.FromRgb(245, 194, 66),
            DockItemKind.Tool => Color.FromRgb(124, 156, 255),
            DockItemKind.Application => Color.FromRgb(77, 163, 255),
            _ => Color.FromRgb(176, 190, 210)
        };

        var group = new DrawingGroup();
        var bgBrush = new SolidColorBrush(Color.FromArgb(220, accent.R, accent.G, accent.B));
        bgBrush.Freeze();
        var pen = new Pen(Brushes.White, 1.5);
        pen.Freeze();

        group.Children.Add(new GeometryDrawing(
            bgBrush,
            pen,
            new RectangleGeometry(new Rect(4, 4, 40, 40), 10, 10)));

        var drawingImage = new DrawingImage(group);
        drawingImage.Freeze();
        return drawingImage;
    }
}
