using System.Windows;
using System.Windows.Media.Imaging;

namespace WManage;

public static partial class AutomationService
{
    // Match horizontal scan lines across adjacent views. Ignore the scrollbar, search
    // field, and footer. Require a unique shift with at least two rows in common.
    internal static int GridShift(byte[] before, byte[] after, int stride, int minOverlap)
    {
        if (stride <= 0 || before.Length != after.Length || before.Length % stride != 0 || minOverlap < 1)
            throw new InvalidOperationException("成员区域尺寸变化");
        int height = before.Length / stride, match = -1;
        for (int delta = 0; delta <= height - minOverlap; delta++)
        {
            int tested = 0, equal = 0;
            for (int y = 0; y < height - delta; y += 3)
            for (int x = 0; x < stride - 3; x += 28)
            {
                var i = y * stride + x;
                var j = i + delta * stride;
                if (before[j] >= 234 && before[j+1] >= 234 && before[j+2] >= 234 &&
                    after[i] >= 234 && after[i+1] >= 234 && after[i+2] >= 234) continue;
                tested++;
                if (before.AsSpan(j,3).SequenceEqual(after.AsSpan(i,3))) equal++;
            }
            if (tested < 60 || equal < tested * 0.90) continue;
            if (match != -1) throw new InvalidOperationException("成员列表存在多处相同画面，请重试");
            match = delta;
        }
        if (match < 0) throw new InvalidOperationException("无法核对两屏间的头像位置，请等待头像加载后重试");
        return match;
    }

    internal sealed class GridReader(WeChatWindow window, AccessibleNode grid, int count)
    {
        public List<AccessibleNode> Rows { get; } = [];
        private readonly double scale = GetDpiForWindow(window.Handle)/96d;
        private int offset;
        private byte[] previous = [];
        private int Px(double value) => (int)Math.Round(value * scale);
        private Int32Rect Area => new(grid.VisualSize.Width-Px(208),Px(119),Px(185),grid.VisualSize.Height-Px(155));

        private BitmapSource Frame(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (EscapePressed || !Active(window)) throw new OperationCanceledException();
            var image = Capture(window);
            if (image.PixelWidth != grid.VisualSize.Width || image.PixelHeight != grid.VisualSize.Height ||
                grid.ExpectedSurface == null || !SameSurface(grid.ExpectedSurface,image,grid.ExpectedRegion))
                throw new InvalidOperationException("群标题或窗口大小变化，停止滚动");
            return image;
        }

        private byte[] Region(BitmapSource image) => SurfacePixels(new CroppedBitmap(image,Area));

        private BitmapSource Wheel(int ticks,CancellationToken token)
        {
            PointAt(window,grid,token);
            token.ThrowIfCancellationRequested();
            mouse_event(0x0800,0,0,unchecked((uint)(ticks*120)),0);
            token.WaitHandle.WaitOne(600);
            var image = Frame(token);
            for (int i=0;i<12;i++)
            {
                token.WaitHandle.WaitOne(250);
                var next = Frame(token);
                if (Region(image).AsSpan().SequenceEqual(Region(next))) return next;
                image = next;
            }
            throw new InvalidOperationException("群成员头像仍在加载，请稍后再试");
        }

        private BitmapSource Top(CancellationToken token)
        {
            var image = Wheel(240, token);
            for (int i=0;i<12;i++)
            {
                var next = Wheel(240,token);
                previous = Region(next);
                if (Region(image).AsSpan().SequenceEqual(previous))
                {
                    offset = 0;
                    return next;
                }
                image = next;
            }
            throw new InvalidOperationException("成员列表未能复位到顶部");
        }

        private BitmapSource Next(CancellationToken token)
        {
            var image = Wheel(-Math.Clamp(Area.Height/Px(90),1,5),token);
            var current = Region(image);
            var delta = GridShift(previous,current,Area.Width*4,Px(116));
            if (delta <= 0) throw new InvalidOperationException("成员列表未继续滚动，未读取完整名单");
            offset += delta;
            previous = current;
            return image;
        }

        private List<(int Index,AccessibleNode Node)> Visible(BitmapSource image)
        {
            var rows = new List<(int,AccessibleNode)>();
            var radius = Px(16);
            for (int index=0;index<count;index++)
            {
                int y = MemberRowY(Px(145),index/4,scale)-offset;
                if (y-radius < Area.Y || y+radius >= Area.Y+Area.Height) continue;
                var x = image.PixelWidth - Px(190 - index%4*48);
                var fingerprint = Avatar(image,x,y,Px(12),true) ??
                    throw new InvalidOperationException($"第 {index+1} 位头像无法核对，请等待头像加载");
                var thumb = new CroppedBitmap(image,new Int32Rect(x-radius,y-radius,radius*2,radius*2));
                thumb.Freeze();
                rows.Add((index,new AccessibleNode
                {
                    Element=grid.Element, ControlType="画面识别", Role="ControlType.ListItem",
                    Name="头像 · "+fingerprint, AutomationId="grid_avatar", VisualPoint=new(x,y),
                    VisualSize=grid.VisualSize, Thumbnail=thumb, ExpectedRegion=grid.ExpectedRegion,
                    ExpectedSurface=grid.ExpectedSurface
                }));
            }
            return rows;
        }

        internal List<AccessibleNode> SampleVisibleRows() => Visible(Capture(window)).Select(p=>p.Node).ToList();

        private void Validate(List<(int Index,AccessibleNode Node)> page)
        {
            if (page.Count == 0 || page[0].Index > Rows.Count ||
                page.Any(p => p.Index < Rows.Count && p.Node.Name != Rows[p.Index].Name))
                throw new InvalidOperationException("成员顺序或头像发生变化，已暂停");
        }

        public void Collect(IProgress<int> progress,CancellationToken token)
        {
            for (int attempt=0; ; attempt++)
            {
                try { CollectOnce(progress,token); return; }
                catch (InvalidOperationException) when (attempt == 0 && Active(window) && !token.IsCancellationRequested)
                {
                    Rows.Clear();
                    progress.Report(0);
                }
            }
        }

        private void CollectOnce(IProgress<int> progress,CancellationToken token)
        {
            var image = Top(token);
            for (int i=0;i<count;i++)
            {
                var page = Visible(image);
                Validate(page);
                foreach (var entry in page)
                    if (entry.Index == Rows.Count) Rows.Add(entry.Node);
                progress.Report(Rows.Count);
                if (Rows.Count == count) return;
                image = Next(token);
            }
            throw new InvalidOperationException("未读全成员列表");
        }

        public int Count => count;

        public AccessibleNode Locate(int target,CancellationToken token)
        {
            if (target < 0 || target >= count) throw new InvalidOperationException("成员序号超出列表范围");
            var image = Frame(token);
            // Re-establish the scroll offset if the viewport changed between clicks.
            if (MemberRowY(Px(145),target/4,scale)-offset < Area.Y+Px(16) ||
                !Region(image).AsSpan().SequenceEqual(previous))
                image = Top(token);
            for (int i=0;i<count;i++)
            {
                var page = Visible(image);
                foreach (var row in page)
                    if (row.Index==target) return row.Node;
                image = Next(token);
            }
            throw new InvalidOperationException("未找到目标头像");
        }
    }
}
