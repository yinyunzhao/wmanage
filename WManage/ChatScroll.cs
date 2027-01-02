using System.Windows;
using System.Windows.Media.Imaging;

namespace WManage;

public static partial class AutomationService
{
    // Each conversation has a 32 DIP icon. Compare against the left margin
    // of its own row so the selected and hovered backgrounds also work.
    internal static List<int> ChatCenters(BitmapSource image, double scale)
    {
        int Px(int n) => (int)Math.Round(n * scale);
        var area = new Int32Rect(Px(60),Px(73),Px(38),image.PixelHeight-Px(73));
        var bytes = SurfacePixels(new CroppedBitmap(image,area));
        var centers = new List<int>();
        int start = -1, last = -1;
        for (int y = 0; y <= area.Height; y++)
        {
            int margin = y*area.Width*4, ink = 0;
            if (y < area.Height)
                for (int x = Px(8); x < Px(35); x++)
                {
                    int i = margin + 4*x;
                    if (Math.Abs(bytes[i]-bytes[margin]) + Math.Abs(bytes[i+1]-bytes[margin+1])
                        + Math.Abs(bytes[i+2]-bytes[margin+2]) > 12) ink++;
                }
            if (ink >= Px(5))
            {
                if (start < 0) start = y;
                last = y;
            }
            else if (start >= 0 && (y-last > Px(3) || y == area.Height))
            {
                if (last-start >= Px(23) && last-start <= Px(41))
                    centers.Add(area.Y+(start+last+1)/2);
                start = -1;
            }
        }
        return centers;
    }

    internal static int ChatShift(byte[] before, byte[] after, int stride, int minOverlap)
    {
        // Compare only textured pixels. Hover and selection change the background
        // of a whole row, and icons may be repainted one physical pixel higher.
        int height = before.Length / stride;
        var scores = new List<(int Delta,double Score)>();
        for (int delta=0; delta<=height-minOverlap; delta++)
        {
            int tested=0, matched=0;
            for (int y=1; y+delta<height-1; y+=2)
            for (int x=8; x<stride-12; x+=12)
            {
                int i=y*stride+x;
                if (Math.Abs(after[i]-after[i+8])+Math.Abs(after[i+1]-after[i+9])+
                    Math.Abs(after[i+2]-after[i+10]) < 22) continue;
                tested++;
                for (int d=-1; d<=1; d++)
                {
                    int j=i+(delta+d)*stride;
                    if (Math.Abs(after[i]-before[j])+Math.Abs(after[i+1]-before[j+1])+
                        Math.Abs(after[i+2]-before[j+2]) < 24)
                    {
                        matched++;
                        break;
                    }
                }
            }
            if (tested>=60) scores.Add((delta,(double)matched/tested));
        }
        var best = scores.MaxBy(p=>p.Score);
        if (best.Score < 0.65 || scores.Any(s=>Math.Abs(s.Delta-best.Delta)>3 && s.Score >= best.Score-0.08))
            throw new InvalidOperationException("无法确定会话列表滚动距离，请等头像加载后重试");
        // The best score can form a three-pixel plateau. Prefer its center.
        var plateau = scores.Where(s=>s.Score>=best.Score-0.005).ToArray();
        var shift = (int)Math.Round(plateau.Average(s=>s.Delta));
        return shift <= 1 && best.Score>0.95 ? 0 : shift;
    }

    internal static int ScrollChats(WeChatWindow window, AccessibleNode list, bool top, CancellationToken token)
    {
        int Px(int n) => (int)Math.Round(n * GetDpiForWindow(window.Handle)/96d);
        var area = new Int32Rect(Px(67),Px(74),Px(30),list.VisualSize.Height-Px(74));
        byte[] Strip()
        {
            token.ThrowIfCancellationRequested();
            if (!Active(window) || EscapePressed) throw new OperationCanceledException();
            var image = Capture(window);
            if (image.PixelWidth != list.VisualSize.Width || image.PixelHeight != list.VisualSize.Height)
                throw new InvalidOperationException("微信窗口尺寸变化，请重新扫描");
            return SurfacePixels(new CroppedBitmap(image,area));
        }

        PointAt(window,list,token);
        token.WaitHandle.WaitOne(120);
        var before = Strip();
        for (int step=0; step<12; step++)
        {
            PointAt(window,list,token);
            token.ThrowIfCancellationRequested();
            mouse_event(0x0800,0,0,unchecked((uint)((top ? 240 : -2)*120)),0);
            token.WaitHandle.WaitOne(450);
            var after = Strip();
            for (int retry=0; retry<8; retry++)
            {
                token.WaitHandle.WaitOne(150);
                var next = Strip();
                if (after.AsSpan().SequenceEqual(next)) break;
                if (retry==7) throw new InvalidOperationException("会话列表仍在变化，请稍后重试");
                after = next;
            }
            if (before.AsSpan().SequenceEqual(after)) return 0;
            if (!top) return ChatShift(before,after,area.Width*4,Px(115));
            before = after;
        }
        throw new InvalidOperationException("会话列表未能回到顶部");
    }
}
