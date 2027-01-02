using System.Runtime.InteropServices;
using System.Windows.Automation;
using Point = System.Drawing.Point;

namespace WManage;

public static partial class AutomationService
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string className, string? title);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out System.Drawing.Rectangle rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);

    public static bool HasContent(WeChatWindow window)
    {
        if (!IsWindowVisible(window.Handle) || IsIconic(window.Handle) ||
            !GetClientRect(window.Handle, out var size) || size.Width < 100 || size.Height < 100) return false;
        var dc = GetDC(window.Handle);
        if (dc == 0) return false;
        try
        {
            var colors = new HashSet<uint>();
            for (int x = 10; x < size.Width; x += 23)
                for (int y = 30; y < size.Height; y += 29)
                {
                    var pixel = GetPixel(dc, x, y);
                    if (pixel != uint.MaxValue) colors.Add(pixel);
                    if (colors.Count > 5) return true;
                }
            return false;
        }
        finally { ReleaseDC(window.Handle, dc); }
    }

    private static IEnumerable<AutomationElement> TrayButtons()
    {
        foreach (var cls in new[] { "Shell_TrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" })
        {
            var hwnd = FindWindow(cls, null);
            if (hwnd == 0) continue;
            if (cls == "Shell_TrayWnd") hwnd = FindWindowEx(hwnd, 0, "TrayNotifyWnd", null);
            if (hwnd == 0) continue;
            var root = AutomationElement.FromHandle(hwnd);
            var buttons = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            foreach (AutomationElement button in buttons)
            {
                if (button.Current.ControlType == ControlType.Button || button.Current.ControlType == ControlType.MenuItem)
                    yield return button;
            }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);

    public static void RestoreFromTray(CancellationToken token)
    {
        static bool IsIcon(AutomationElement b) => !b.Current.IsOffscreen && b.Current.Name.Trim() is "微信" or "WeChat" or "Weixin";
        var buttons = TrayButtons().ToList();
        var icons = buttons.Where(IsIcon).Take(2).ToList();
        if (icons.Count == 0)
        {
            var expand = buttons.FirstOrDefault(b => b.Current.Name is "通知 V 形" or "显示隐藏的图标" or "Show hidden icons");
            if (expand != null && expand.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
            {
                token.ThrowIfCancellationRequested();
                ((InvokePattern)invoke).Invoke();
                token.WaitHandle.WaitOne(400);
                token.ThrowIfCancellationRequested();
                icons = TrayButtons().Where(IsIcon).Take(2).ToList();
            }
        }
        if (icons.Count != 1 || !icons[0].TryGetClickablePoint(out var point))
            throw new InvalidOperationException("没有找到唯一的微信托盘图标，请从任务栏右下角双击微信图标");
        var p = new Point((int)point.X, (int)point.Y);
        token.ThrowIfCancellationRequested();
        if (!SetCursorPos(p.X, p.Y)) throw new InvalidOperationException("无法定位微信托盘图标");
        var hit = AutomationElement.FromPoint(point);
        if (!Automation.Compare(hit, icons[0]) || !GetCursorPos(out var actual) || actual != p || EscapePressed)
            throw new InvalidOperationException("托盘图标位置已变化");
        token.ThrowIfCancellationRequested();
        mouse_event(2, 0, 0, 0, 0);
        mouse_event(4, 0, 0, 0, 0);
        mouse_event(2, 0, 0, 0, 0);
        mouse_event(4, 0, 0, 0, 0);
    }
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint handle, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint handle, uint flags);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, nuint extra);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    public static void Show(WeChatWindow window)
    {
        GetWindowThreadProcessId(window.Handle, out var pid);
        if (pid != window.ProcessId) throw new InvalidOperationException("微信窗口已变化");
        if (!IsWindowVisible(window.Handle) || IsIconic(window.Handle)) ShowWindowAsync(window.Handle, 9);
        SetForegroundWindow(window.Handle);
    }

    public static bool Active(WeChatWindow window) =>
        GetForegroundWindow() == window.Handle && !IsIconic(window.Handle);

    public static bool EscapePressed => GetAsyncKeyState(27) < 0;

    public static WeChatWindow CurrentSurface(WeChatWindow main)
    {
        var handle = GetForegroundWindow();
        GetWindowThreadProcessId(handle, out var pid);
        // GA_ROOTOWNER follows owned popups, excluding other independent accounts.
        if (pid != main.ProcessId || GetAncestor(handle, 3) != GetAncestor(main.Handle, 3))
            throw new InvalidOperationException("当前前台窗口不属于所选微信");
        return main with { Handle = handle };
    }

    public static void Click(WeChatWindow window, AccessibleNode node, CancellationToken token)
    {
        PointAt(window, node, token);
        token.ThrowIfCancellationRequested();
        mouse_event(2, 0, 0, 0, 0);
        mouse_event(4, 0, 0, 0, 0);
    }

    internal static void VerifyVisualTarget(WeChatWindow window, AccessibleNode node)
    {
        if (node.ExpectedSurface == null && node.AutomationId != "avatar") return;
        var image = Capture(window);
        if (node.Element.Current.NativeWindowHandle != window.Handle ||
            (node.ExpectedSurface is { } expected && !SameSurface(expected, image, node.ExpectedRegion)))
            throw new InvalidOperationException("微信目标区域已变化，未点击，请刷新并核对进度");
        if (node.AutomationId is not ("avatar" or "grid_avatar") || node.VisualPoint is not Point point) return;
        var mark = Avatar(image, point.X, point.Y, (int)Math.Round(GetDpiForWindow(window.Handle) / 8d),node.AutomationId=="grid_avatar");
        if (mark == null || !node.Name.EndsWith(" · " + mark, StringComparison.Ordinal))
            throw new InvalidOperationException("成员头像已变化，暂停定位");
    }

    public static void PointAt(WeChatWindow window, AccessibleNode node, CancellationToken token)
    {
        if (node.VisualPoint is Point visual)
        {
            if (visual.IsEmpty || !Active(window) || !GetClientRect(window.Handle, out var size) ||
                size.Size != node.VisualSize || node.Element.Current.ProcessId != window.ProcessId)
                throw new InvalidOperationException("微信窗口或目标位置已变化");
            VerifyVisualTarget(window, node);
            token.ThrowIfCancellationRequested();
            if (!ClientToScreen(window.Handle, ref visual) || GetAncestor(WindowFromPoint(visual), 2) != window.Handle ||
                !SetCursorPos(visual.X, visual.Y) || !GetCursorPos(out var now) || now != visual || EscapePressed ||
                !Active(window) || GetAncestor(WindowFromPoint(now), 2) != window.Handle)
                throw new InvalidOperationException("微信窗口被遮挡或光标已移动");
            return;
        }
        var info = node.Element.Current;
        if (info.ProcessId != window.ProcessId || !info.IsEnabled || info.IsOffscreen ||
            info.AutomationId != node.AutomationId || info.ClassName != node.ClassName ||
            ControlName(info.ClassName, info.AutomationId, info.Name) != node.Name ||
            !node.Element.TryGetClickablePoint(out var point))
            throw new InvalidOperationException("无法确定目标位置，请刷新微信界面");
        var p = new Point((int)point.X, (int)point.Y);
        token.ThrowIfCancellationRequested();
        if (!Active(window) || GetAncestor(WindowFromPoint(p), 2) != window.Handle ||
            GetAsyncKeyState(27) < 0 || !SetCursorPos(p.X, p.Y))
            throw new InvalidOperationException("微信未在前台、目标被遮挡或已按下 Esc");
        var hit = AutomationElement.FromPoint(point);
        for (int i = 0; i < 10 && hit != null; i++, hit = TreeWalker.RawViewWalker.GetParent(hit))
        {
            if (!Automation.Compare(hit, node.Element)) continue;
            token.ThrowIfCancellationRequested();
            if (!Active(window) || GetAsyncKeyState(27) < 0 || !GetCursorPos(out var actual) || actual != p)
                throw new InvalidOperationException("光标或前台窗口已变化");
            return;
        }
        throw new InvalidOperationException("光标下的控件已变化");
    }
}
