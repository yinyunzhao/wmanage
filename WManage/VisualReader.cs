using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace WManage;

public static partial class AutomationService
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint handle, nint dc, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint handle);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);

    private static BitmapSource Capture(WeChatWindow window)
    {
        var handle = window.Handle;
        GetWindowThreadProcessId(handle, out var pid);
        if (pid != window.ProcessId || !IsWindowVisible(handle) || IsIconic(handle) ||
            !GetClientRect(handle, out var size) || size.Width < 170 || size.Height < 130)
            throw new InvalidOperationException("请先显示微信主窗口");
        var dc = GetDC(handle);
        var memory = CreateCompatibleDC(dc);
        var bmp = CreateCompatibleBitmap(dc, size.Width, size.Height);
        var old = SelectObject(memory, bmp);
        try
        {
            if (old == 0 || !PrintWindow(handle, memory, 3)) throw new InvalidOperationException("无法读取微信画面");
            SelectObject(memory, old);
            return Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(bmp);
            DeleteDC(memory);
            ReleaseDC(handle, dc);
        }
    }

    public record Label(string Text, int X, int Y, int Width, int Height);
    private static async Task<List<Label>> Recognize(BitmapSource image, Int32Rect area, bool contrast = false, int zoom = 3)
    {
        var engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("zh-CN"))
            ?? throw new InvalidOperationException("请安装 Windows 中文文字识别语言包");
        var crop = new CroppedBitmap(image, area);
        var factor = Math.Min(zoom, (double)OcrEngine.MaxImageDimension / Math.Max(area.Width, area.Height));
        var enlarged = new TransformedBitmap(crop, new ScaleTransform(factor, factor));
        var source = new FormatConvertedBitmap(enlarged, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            var edge = i / (source.PixelWidth * 4) * source.PixelWidth * 4;
            if (pixels[edge + 1] > pixels[edge + 2] + 40)
                pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(255 - pixels[i + 2]);
            else if (contrast)
                pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)Math.Clamp((pixels[i+2] - 160) * 3 + 130, 0, 255);
            pixels[i + 3] = 255;
        }
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            source.PixelWidth, source.PixelHeight, BitmapAlphaMode.Ignore);
        var result = await engine.RecognizeAsync(bitmap);
        var labels = new List<Label>();
        foreach (var line in result.Lines)
        {
            var box = line.Words.Select(w => w.BoundingRect).ToList();
            if (box.Count == 0) continue;
            var x = box.Min(r => r.X);
            var y = box.Min(r => r.Y);
            labels.Add(new(string.Concat(line.Words.Select(w => w.Text)), area.X + (int)(x / factor),
                area.Y + (int)(y / factor), (int)((box.Max(r => r.Right) - x) / factor),
                (int)((box.Max(r => r.Bottom) - y) / factor)));
        }
        return labels;
    }

    internal static bool ContactsSelected(BitmapSource image, double scale)
    {
        // Count the active icon color inside each tab, excluding notification badges.
        int Px(int n) => (int)Math.Round(n * scale);
        bool ActiveIcon(int y)
        {
            var area = new Int32Rect(Px(18),Px(y-9),Px(20),Px(18));
            var pixels = SurfacePixels(new CroppedBitmap(image,area));
            int green = 0;
            for (int i=0; i<pixels.Length; i+=4)
                if (pixels[i+1] > pixels[i+2]+70 && pixels[i+1] > pixels[i]+25) green++;
            return green > area.Width * area.Height / 7;
        }
        return ActiveIcon(146) && !ActiveIcon(102);
    }

    public static void ReadVisual(WeChatWindow window, AccessibleNode root, bool native = false,
        string? nativeTitle = null, bool needMembers = true)
    {
        var image = Capture(window);
        var scale = GetDpiForWindow(window.Handle) / 96d;
        int Px(double units) => (int)Math.Round(units * scale);
        int width = image.PixelWidth, height = image.PixelHeight;
        if (width < Px(650) || height < Px(390)) return;
        List<Label> Read(int x, int y, int w, int h) =>
            Recognize(image, new Int32Rect(x, y, w, h)).GetAwaiter().GetResult();
        var headerArea = new Int32Rect(Px(278), Px(29), Px(181), Px(43));
        AccessibleNode Node(string role, string text, int x, int y, string id = "", BitmapSource? thumbnail = null,
            Int32Rect? guard = null) => new()
        {
            Role = "ControlType." + role, Name = text, Element = root.Element,
            ControlType = "画面识别", AutomationId = id, VisualPoint = new(x, y),
            VisualSize = new(width, height), Thumbnail = thumbnail, ExpectedRegion = guard,
            ExpectedSurface = guard is { } rect ? SurfacePixels(new CroppedBitmap(image, rect)) : null
        };
        var account = Avatar(image, Px(27), Px(54), Px(12));
        if (account != null && !Flatten([root]).Any(n => n.AutomationId is "account_id" or "self_wxid"))
            root.Children.Add(Node("Text", $"头像标识 {account}", 0, 0, "account_id"));
        if (native && (!needMembers || nativeTitle == null)) return;
        if (!native && account != null && ContactsSelected(image,scale))
        {
            root.Children.Add(Node("Button","聊天",Px(28),Px(102),"switch_to_chats",
                guard: new Int32Rect(Px(14),Px(90),Px(28),Px(70))));
            return;
        }
        var chats = Node("List", "会话", Px(230), Px(185));
        AccessibleNode? highlighted = null;
        void ReadChats()
        {
        var sidebar = Read(Px(101), Px(73), Px(122), height - Px(73));
        // Recognize the title separately from the message preview and timestamp.
        foreach (var center in ChatCenters(image,scale))
        {
            var area = new Int32Rect(Px(101), center-Px(20), Px(122), Px(23));
            var prior = sidebar.FirstOrDefault(l => Math.Abs(l.Y - center + Px(14)) <= Px(5) && l.X <= Px(112));
            if (prior?.Text is "公众号" or "服务号" or "文件传输助手") continue;
            string? RowName(int zoom) => Recognize(image, area, true, zoom).GetAwaiter().GetResult()
                .FirstOrDefault(l => l.X <= Px(112) && l.Height >= Px(8))?.Text;
            var name = RowName(3) ?? RowName(2) ?? prior?.Text;
            if (string.IsNullOrWhiteSpace(name) || name is "公众号" or "服务号" or "文件传输助手") continue;
            var guard = new Int32Rect(Px(67), area.Y, Px(156), area.Height);
            chats.Children.Add(Node("ListItem", name, Px(110), center-Px(8), "chat_row", guard: guard));
            var pixel = new byte[4];
            image.CopyPixels(new Int32Rect(Px(60),center-Px(8),1,1),pixel,4,0);
            if (pixel[1] > pixel[2]+70 && pixel[1] > pixel[0]+25) highlighted = chats.Children[^1];
        }
        root.Children.Add(chats);
        }
        if (!native) ReadChats();
        var heading = Recognize(image, new Int32Rect(Px(281),Px(35),Px(168),Px(30)), true)
            .GetAwaiter().GetResult().FirstOrDefault(l => l.X < Px(300))?.Text;
        heading ??= Recognize(image, headerArea, true).GetAwaiter().GetResult().FirstOrDefault(l => l.X < Px(300))?.Text;
        var title = nativeTitle ?? heading;
        var countMatch = System.Text.RegularExpressions.Regex.Match(heading ?? "", @"[（(](\d+)[）)]$");
        int.TryParse(countMatch.Groups[1].Value, out var memberCount);
        var right = Read(width - Px(212), Px(72), Px(202), Math.Min(height - Px(72), Px(420)));
        var groupName = right.FirstOrDefault(l => l.Text == "群聊名称");
        var panel = right.FirstOrDefault(l => l.Text.Contains("群成员") && l.Y < Px(160));
        if (!native && groupName != null)
        {
            var full = right.FirstOrDefault(l => l.Y > groupName.Y + Px(13) && l.Y < groupName.Y + Px(32))?.Text;
            full ??= Read(width - (int)(244 * scale), Px(82), (int)(232 * scale), Px(272))
                .FirstOrDefault(l => l.Y > groupName.Y + Px(13) && l.Y < groupName.Y + Px(32) && Math.Abs(l.X-groupName.X)<Px(6))?.Text;
            if (title == null && panel != null) title = full;
            if (full != null && title != null && MatchesTitle(title, full)) title = full;
        }
        if (string.IsNullOrWhiteSpace(title)) return;
        if (!native)
        {
            title = System.Text.RegularExpressions.Regex.Replace(title, @"[（(]\d+[）)]$", "").Trim();
            root.Children.Add(Node("Text", title, 0, 0, "chat_title"));
            if (highlighted?.VisualPoint is { } p && memberCount > 0)
                chats.Children[chats.Children.IndexOf(highlighted)] = Node("ListItem",title,p.X,p.Y,"chat_row", guard:highlighted.ExpectedRegion);
            if (!chats.Children.Any(c => c.Name == title) && groupName != null)
                chats.Children.Add(Node("ListItem", title, 0, 0));
        }
        if (panel == null && groupName == null)
        {
            if (!native) root.Children.Add(Node("Button", "聊天信息", width - Px(32), Px(50), guard: headerArea));
            return;
        }
        if (panel == null) return;
        if (memberCount is > 15 and <= 500 && (!native || MatchesTitle(heading!, title)))
        {
            var more = right.FirstOrDefault(l => l.Text.Contains("更多") &&
                Math.Abs(l.Y - panel.Y - Px(276)) < Px(14) && Math.Abs(width - l.X - Px(148)) < Px(24));
            if (groupName != null && more != null)
            {
                var area = new Int32Rect(width-Px(165),more.Y-Px(4),Px(100),Px(23));
                root.Children.Add(Node("Button","查看更多",width-Px(125),more.Y+more.Height/2,"expand_grid",guard:area));
                return;
            }
            if (groupName == null)
            {
                root.Children.Add(Node("List","群成员",width-Px(110),Px(250),"expanded_grid",guard:headerArea));
                root.Children.Add(Node("Text",memberCount.ToString(),0,0,"grid_count"));
                return;
            }
            return;
        }
        if (groupName == null) return;
        var members = Node("List", "群成员", 0, 0);
        var top = panel.Y + Px(55);
        for (int row = 0; row < 4; row++)
        {
            var y = MemberRowY(top, row, scale);
            if (y >= groupName.Y - Px(40)) break;
            for (int col = 0; col < 4; col++)
            {
                int x = width - Px(193 - col * 48);
                var fingerprint = Avatar(image, x, y, Px(12));
                if (fingerprint == null) continue;
                var radius = Px(16);
                var thumbnail = new CroppedBitmap(image, new Int32Rect(x-radius, y-radius, radius*2, radius*2));
                thumbnail.Freeze();
                members.Children.Add(Node("ListItem", $"头像 · {fingerprint}", x, y, "avatar", thumbnail, headerArea));
            }
        }
        if (members.Children.Count != 0) root.Children.Add(members);
    }

    internal static int MemberRowY(int top, int row, double scale) => top + (int)Math.Round(row * 58 * scale);

    private static string? Avatar(BitmapSource source, int x, int y, int radius, bool knownCell = false)
    {
        var side = radius * 2;
        var bytes = new byte[side * side * 4];
        source.CopyPixels(new Int32Rect(x - radius, y - radius, side, side), bytes, side * 4, 0);
        var colors = new HashSet<int>();
        for (int i = 0; i < bytes.Length; i += 4)
            colors.Add((bytes[i] >> 4) + (bytes[i + 1] >> 4) * 16 + (bytes[i + 2] >> 4) * 256);
        if (colors.Count < 12 && !knownCell) return null;
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..12];
    }
}
