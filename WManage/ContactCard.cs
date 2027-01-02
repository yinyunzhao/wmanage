using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Runtime.InteropServices;

namespace WManage;

public static partial class AutomationService
{
    internal enum ContactState { Unknown, Existing, CanAdd, Requested }
    internal sealed record ContactCard(WeChatWindow Window, string Member, string Nickname,
        ContactState State, AccessibleNode? Add);

    internal static ContactState ClassifyActions(IEnumerable<string> actions)
    {
        var labels = actions.ToList();
        var add = labels.Count(l => l is "添加到通讯录" or "加为朋友");
        var contact = labels.Contains("发消息") || (labels.Contains("语音聊天") && labels.Contains("视频聊天"));
        var requested = labels.Any(l => l is "已发送" or "等待验证" or "已发送申请");
        return (add, contact, requested) switch
        {
            (1,false,false) => ContactState.CanAdd,
            (0,true,false) => ContactState.Existing,
            (0,false,true) => ContactState.Requested,
            _ => ContactState.Unknown
        };
    }

    private static WeChatWindow ForegroundPopup(WeChatWindow main)
    {
        var handle = GetForegroundWindow();
        GetWindowThreadProcessId(handle, out var pid);
        if (pid != main.ProcessId || handle == main.Handle || !IsWindowVisible(handle))
            throw new InvalidOperationException("未找到所选微信进程的前台资料窗口");
        return Classify(new WeChatWindow(pid,handle,"",false));
    }

    internal static int MatchPortrait(IReadOnlyList<double> distances)
    {
        var order = Enumerable.Range(0, distances.Count).OrderBy(i => distances[i]).Take(2).ToList();
        if (order.Count == 0 || distances[order[0]] > 14 ||
            (order.Count == 2 && distances[order[1]] - distances[order[0]] < 12)) return -1;
        return order[0];
    }

    internal static ContactCard InspectCard(WeChatWindow main, IReadOnlyList<AccessibleNode> members)
    {
        var card = ForegroundPopup(main);
        if (card.Kind != "浮窗") throw new InvalidOperationException("当前窗口不是成员资料卡");
        var image = Capture(card);
        var scale = GetDpiForWindow(card.Handle)/96d;
        int Px(double n) => (int)Math.Round(n * scale);
        int width = image.PixelWidth, height = image.PixelHeight;
        if (Math.Abs(width - Px(297)) > Px(10) || height < Px(185))
            throw new InvalidOperationException("无法确认微信资料卡布局");
        var cardPixels = SurfacePixels(image);
        var match = MatchPortrait(members.Select(m => m.Thumbnail == null ? double.MaxValue :
            Distance(m.Thumbnail,cardPixels,width,scale)).ToList());
        if (match < 0) throw new InvalidOperationException("无法唯一匹配资料卡头像，未点击添加");
        var labels = Recognize(image,new Int32Rect(0,0,width,height)).GetAwaiter().GetResult();
        var nickname = labels.FirstOrDefault(l => l.X >= Px(103) && l.Y >= Px(38) && l.Y < Px(58))?.Text ?? "";
        var strip = Recognize(image,new Int32Rect(Px(27),height-Px(86),width-Px(54),Px(61))).GetAwaiter().GetResult();
        var bottom = labels.Where(l=>l.Y > height-Px(86)).ToList();
        if (nickname.Length==0) nickname = ReadShortName(image, scale);
        var state = ClassifyActions(strip.Select(l=>l.Text));
        var full = ClassifyActions(bottom.Select(l=>l.Text));
        if (state == ContactState.Unknown && full == ContactState.Existing) state = full;
        if (full != ContactState.Unknown && full != state) state = ContactState.Unknown;
        AccessibleNode? add = null;
        if (state == ContactState.Unknown && strip.Any(l => l.Text == "肖息") && height < Px(315))
        {
            // Self profile can have just a single message shortcut.
            var mainImage = Capture(main);
            var own = new CroppedBitmap(mainImage,new Int32Rect(Px(11),Px(38),Px(32),Px(32)));
            if (Distance(own,cardPixels,width,scale) <= 14) state = ContactState.Existing;
        }
        if (state == ContactState.CanAdd)
        {
            var button = bottom.SingleOrDefault(l=>l.Text is "添加到通讯录" or "加为朋友");
            if (full != state || button == null || nickname.Length == 0 || nickname.Contains('…') || nickname.Contains("..."))
                state = ContactState.Unknown;
            else add = VisualButton(card,image,button);
        }
        return new(card,members[match].Name,nickname,state,add);
    }

    internal static string ReadShortName(BitmapSource image, double scale)
    {
        int Px(double n) => (int)Math.Round(n*scale);
        var area = new Int32Rect(Px(106), Px(36), Px(149), Px(25));
        var pixels = SurfacePixels(new CroppedBitmap(image,area));
        int left=area.Width, right=-1;
        for (int i=0;i<pixels.Length;i+=4)
        {
            if (Math.Max(pixels[i],Math.Max(pixels[i+1],pixels[i+2])) > 145) continue;
            var x=i/4%area.Width;
            left=Math.Min(left,x);
            right=Math.Max(right,x);
        }
        if (left>Px(12) || right-left<Px(9) || right-left>Px(81)) return "";
        return LocalText.Read(new CroppedBitmap(image,new Int32Rect(area.X+left-2,area.Y+Px(6),
            right-left+5, Px(19))));
    }

    internal static Label? ApplicationButton(IEnumerable<Label> labels, string nickname, int height)
    {
        var fields = labels.ToList();
        if (string.IsNullOrWhiteSpace(nickname) || nickname.Contains('…') || nickname.Contains("...")) return null;
        if (!fields.Any(l => l.Y < height / 4 && l.Text is "申请添加朋友" or "发送添加朋友申请" or "添加朋友")) return null;
        if (fields.Count(l => l.Text == nickname && l.Y < height / 2) != 1) return null;
        if (!fields.Any(l => l.Text.Contains("验证") || l.Text.Contains("设置备注") || l.Text.Contains("朋友权限"))) return null;
        var buttons = fields.Where(l => l.Text == "发送").ToList();
        return buttons.Count == 1 && buttons[0].Y > height * 0.7 ? buttons[0] : null;
    }

    internal static (WeChatWindow Surface, AccessibleNode Button) InspectApplication(WeChatWindow main, ContactCard card)
    {
        var window = ForegroundPopup(main);
        if (window.Handle == card.Window.Handle || window.Kind is "主窗口" or "登录页" or "可能的主窗口")
            throw new InvalidOperationException("没有识别到独立的好友申请窗口，请在微信中核对结果");
        var image = Capture(window);
        var button = ReadApplication(image, card.Nickname)
            ?? throw new InvalidOperationException("无法核对申请窗口、昵称和发送按钮，未点击发送");
        return (window,VisualButton(window,image,button));
    }

    internal static Label? ReadApplication(BitmapSource image, string nickname)
    {
        var bounds = new Int32Rect(0,0,image.PixelWidth,image.PixelHeight);
        var labels = Recognize(image,bounds).GetAwaiter().GetResult();
        var areas = GreenButtons(image);
        if (areas.Count != 1 || labels.Count(l=>l.Text=="发送") > 1) return null;
        var area = areas[0];
        if (!IsSendCaption(image,area)) return null;
        var existing = labels.SingleOrDefault(l=>l.Text=="发送");
        if (existing == null) labels.Add(new Label("发送",area.X,area.Y,area.Width,area.Height));
        else if (existing.X < area.X || existing.Y < area.Y ||
            existing.X+existing.Width > area.X+area.Width || existing.Y+existing.Height > area.Y+area.Height) return null;
        return ApplicationButton(labels,nickname,image.PixelHeight);
    }

    private static bool IsSendCaption(BitmapSource image, Int32Rect area)
    {
        // Windows OCR can omit isolated two-character labels. Repeat only the
        // captured ink, with no added text, and require three exact readings.
        var pixels = SurfacePixels(new CroppedBitmap(image,area));
        int left=area.Width, right=-1;
        for (int i=0;i<pixels.Length;i+=4)
        {
            if (pixels[i+2] <= 135) continue;
            int x = i/4%area.Width;
            left=Math.Min(left,x);
            right=Math.Max(right,x);
        }
        if (right-left<12 || Math.Abs(left+right-area.Width)>area.Width/4) return false;
        var step=right-left+5;
        var width=3*step+24;
        var data=new byte[width*area.Height*4];
        Array.Fill(data,(byte)255);
        for(int y=0;y<area.Height;y++)
        for(int x=left;x<=right;x++)
        for(int n=0;n<3;n++)
        {
            int dest=(y*width+12+n*step+x-left)*4;
            var red=pixels[(y*area.Width+x)*4+2];
            data[dest]=data[dest+1]=data[dest+2]=(byte)Math.Clamp((255-red)*1.3,0,255);
        }
        var strip=BitmapSource.Create(width,area.Height,96,96,image.Format,null,data,width*4);
        foreach(var z in new[]{2,3,4})
        {
            var words = Recognize(strip,new Int32Rect(0,0,width,area.Height),false,z).GetAwaiter().GetResult();
            if (string.Concat(words.Select(l=>l.Text))=="发送发送发送") return true;
        }
        return false;
    }

    private static List<Int32Rect> GreenButtons(BitmapSource image)
    {
        var result = new List<Int32Rect>();
        if (image.Format.BitsPerPixel != 32) return result;
        var pixels = SurfacePixels(image);
        int w = image.PixelWidth, h = image.PixelHeight;
        bool Green(int x,int y)
        {
            var i = (y*w+x)*4;
            return pixels[i+1] > 100 && pixels[i+1] > pixels[i+2]+50 && pixels[i+1] > pixels[i]+20;
        }
        // Find solid horizontal bands at the edges of a filled button.
        for (int y=h*7/10; y<h;y++)
        for (int x=0;x<w;x++)
        {
            if (!Green(x,y)) continue;
            var left = x;
            while (x<w && Green(x,y)) x++;
            int width = x-left;
            if (width < 48 || result.Any(r=>y < r.Y+r.Height && left < r.X+r.Width && x > r.X)) continue;
            int inset = Math.Max(3,width/12);
            int bottom = y;
            while (bottom<h && Green(left+inset,bottom) && Green(x-inset-1,bottom)) bottom++;
            var height = bottom-y;
            if (height < 22 || height > h/5 || width < height) continue;
            result.Add(new Int32Rect(left+inset,y+1,width-2*inset,height-2));
        }
        return result;
    }

    internal static byte[] SurfacePixels(BitmapSource image)
    {
        var stride = (image.PixelWidth * image.Format.BitsPerPixel + 7) / 8;
        var buffer = new byte[stride * image.PixelHeight];
        image.CopyPixels(buffer, stride, 0);
        return buffer;
    }

    internal static bool SameSurface(byte[] expected, BitmapSource current, Int32Rect? region = null) =>
        expected.AsSpan().SequenceEqual(SurfacePixels(region is { } rect ? new CroppedBitmap(current, rect) : current));

    private static AccessibleNode VisualButton(WeChatWindow surface, BitmapSource image, Label label) => new()
    {
        Name = label.Text, Role = "ControlType.Button", ControlType = "画面识别",
        Element = AutomationElement.FromHandle(surface.Handle),
        VisualPoint = new(label.X+label.Width/2,label.Y+label.Height/2),
        VisualSize = new(image.PixelWidth,image.PixelHeight),
        ExpectedSurface = SurfacePixels(image)
    };

    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint msg, nint wparam, nint lparam);
    internal static void DismissCard(WeChatWindow main, ContactCard card)
    {
        var surface = ForegroundPopup(main);
        if (surface.Handle != card.Window.Handle || surface.Kind != "浮窗" ||
            !PostMessage(surface.Handle, 0x0010, 0, 0))
            throw new InvalidOperationException("未能关闭已核对的资料卡");
    }

    // Compare small patches in the central 70% of the two differently sized avatars.
    internal static double Distance(BitmapSource thumb, byte[] large, int width, double scale)
    {
        if (thumb.Format.BitsPerPixel != 32) return double.MaxValue;
        var small = SurfacePixels(thumb);
        double best = double.MaxValue;
        for (int dx = -5; dx <= 5; dx++)
        for (int dy = -5; dy <= 5; dy++)
        {
            double total = 0;
            for (int i = -5; i <= 5; i++)
            for (int j = -5; j <= 5; j++)
            {
                var a = ((int)(thumb.PixelHeight * (0.5 + i/15d))*thumb.PixelWidth + (int)(thumb.PixelWidth*(0.5+j/15d)))*4;
                var b = (((int)((70 + i*54/15d)*scale)+dy)*width+(int)((70+j*54/15d)*scale)+dx)*4;
                if (b < 0 || b+2 >= large.Length) return double.MaxValue;
                for (int c=0;c<3;c++) total += Math.Abs(large[b+c]-small[a+c]);
            }
            best = Math.Min(best,total/(121*3));
        }
        return best;
    }
}
