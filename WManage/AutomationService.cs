using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace WManage;

public sealed record WeChatWindow(int ProcessId, nint Handle, string Name, bool Minimized)
{
    public string Kind { get; init; } = "微信窗口";
    public bool Hidden { get; init; }
    public string Display => $"{(Hidden ? "已隐藏 · " : Minimized ? "已最小化 · " : "")}{Kind} · {Name} · PID {ProcessId} · {Handle:X}";
}

public sealed class AccessibleNode
{
    public required string Name { get; init; }
    public required string ControlType { get; init; }
    public string Role { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string AutomationId { get; init; } = "";
    public required AutomationElement Element { get; init; }
    public System.Drawing.Point? VisualPoint { get; init; }
    public System.Drawing.Size VisualSize { get; init; }
    internal byte[]? ExpectedSurface { get; init; }
    internal System.Windows.Int32Rect? ExpectedRegion { get; init; }
    public System.Windows.Media.Imaging.BitmapSource? Thumbnail { get; init; }
    public List<AccessibleNode> Children { get; } = [];
    public string Display => $"{(string.IsNullOrWhiteSpace(Name) ? "（未命名）" : Name)}  [{ControlType}]";
}

public sealed record WindowScan(IReadOnlyList<WeChatWindow> Windows, int ProcessCount);
public sealed record TreeSnapshot(IReadOnlyList<AccessibleNode> Roots, bool Truncated);

public static partial class AutomationService
{
    private const int MaxNodes = 700;
    private const int MaxDepth = 36;
    private delegate bool WindowCallback(nint handle, nint data);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle, out int pid);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint handle, StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint handle, StringBuilder text, int size);

    public static WindowScan FindWindows()
    {
        var pids = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName("Weixin").Concat(Process.GetProcessesByName("WeChat")))
            using (process) pids.Add(process.Id);
        var windows = new List<WeChatWindow>();
        if (!EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var pid);
            if (!pids.Contains(pid)) return true;
            var title = new StringBuilder(512);
            GetWindowText(handle, title, title.Capacity);
            var hidden = !IsWindowVisible(handle);
            if (hidden)
            {
                if (title.ToString() is not ("微信" or "Weixin" or "WeChat")) return true;
                var native = new StringBuilder(128);
                GetClassName(handle, native, native.Capacity);
                if (native.ToString() is not ("Qt51514QWindowIcon" or "WeChatMainWndForPC")) return true;
            }
            windows.Add(new(pid, handle, title.ToString(), IsIconic(handle)) { Hidden = hidden });
            return true;
        }, 0)) throw new InvalidOperationException("无法枚举桌面窗口，请在微信所在的交互式桌面运行助手");
        return new(windows.Select(Classify).OrderBy(w => w.Kind switch
        {
            "主窗口" => 0, "可能的主窗口" => 1, "登录页" => 2, "微信窗口" => 3, _ => 4
        }).ThenBy(w => w.Hidden).ThenBy(w => w.Minimized).ToList(), pids.Count);
    }

    private static WeChatWindow Classify(WeChatWindow window)
    {
        try
        {
            var className = AutomationElement.FromHandle(window.Handle).Current.ClassName;
            return window with { Kind = className switch
            {
                "mmui::MainWindow" or "WeChatMainWndForPC" => "主窗口",
                "Qt51514QWindowIcon" when window.Name is "微信" or "Weixin" or "WeChat" => "可能的主窗口",
                "mmui::LoginWindow" => "登录页",
                "mmui::XDialog" => "弹窗",
                "Qt51514QWindowToolSaveBits" => "浮窗",
                _ => "微信窗口"
            }};
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or ArgumentException)
        {
            return window;
        }
    }

    public static TreeSnapshot ReadVisibleTree(WeChatWindow window)
    {
        var count = 0;
        var truncated = false;
        GetWindowThreadProcessId(window.Handle, out var pid);
        if (pid != window.ProcessId || !IsWindowVisible(window.Handle))
            throw new InvalidOperationException("微信窗口已变化，请重新扫描");
        if (IsIconic(window.Handle)) throw new InvalidOperationException("请先还原微信窗口");
        var element = AutomationElement.FromHandle(window.Handle);
        var root = ReadNode(element, TreeWalker.ControlViewWalker, 0, ref count, ref truncated);
        if (count <= 1)
        {
            count = 0;
            root = ReadNode(element, TreeWalker.RawViewWalker, 0, ref count, ref truncated) ?? root;
        }
        if (count <= 1 && root?.ClassName == "Qt51514QWindowIcon" && window.Kind == "可能的主窗口")
            ReadVisual(window, root);
        else if (root?.ClassName == "mmui::MainWindow" && !truncated)
        {
            var snapshot = new TreeSnapshot([root], false);
            var title = NativeTitle(snapshot);
            var view = WeChatView.Inspect(snapshot);
            if (title != null)
                root.Children.Add(new AccessibleNode { Name = title, Role = "ControlType.Text", ControlType = "文本",
                    Element = element, AutomationId = "chat_title" });
            if (view.ChatLists.Count == 1 && Flatten([root]).Any(n => n.ClassName == "mmui::ContactHeadView"))
                ReadVisual(window, root, true, title, view.MemberLists.Count == 0);
        }
        return new(root is null ? [] : [root], truncated);
    }

    internal static string ControlName(string className, string id, string raw)
    {
        const string prefix = "session_item_";
        if (className == "mmui::ChatSessionCell" && id.StartsWith(prefix, StringComparison.Ordinal))
            return id[prefix.Length..].Trim();
        return raw;
    }

    internal static string? NativeTitle(TreeSnapshot tree)
    {
        var nodes = Flatten(tree.Roots).ToList();
        var editors = nodes.Where(n => n.Role == "ControlType.Edit" && n.AutomationId == "chat_input_field").ToList();
        if (editors.Count != 1 || string.IsNullOrWhiteSpace(editors[0].Name)) return null;
        var title = editors[0].Name;
        return nodes.Any(n => n.Role == "ControlType.Text" &&
            n.AutomationId.StartsWith("content_view.top_content_view.title_h_view.", StringComparison.Ordinal) &&
            MatchesTitle(n.Name, title)) ? title : null;
    }

    internal static bool MatchesTitle(string label, string title)
    {
        if (label == title) return true;
        if (title.Length == 0 || !label.StartsWith(title, StringComparison.Ordinal)) return false;
        var suffix = label[title.Length..].Trim();
        return suffix.Length >= 3 && ((suffix[0] == '(' && suffix[^1] == ')') ||
            (suffix[0] == '（' && suffix[^1] == '）')) && suffix[1..^1].All(char.IsAsciiDigit);
    }

    private static AccessibleNode? ReadNode(AutomationElement element, TreeWalker walker, int depth, ref int count, ref bool truncated)
    {
        if (count >= MaxNodes || depth > MaxDepth) { truncated = true; return null; }
        try
        {
            var info = element.Current;
            if (info.IsOffscreen) return null;
            count++;
            var type = info.ControlType;
            var node = new AccessibleNode { Name = ControlName(info.ClassName, info.AutomationId, info.Name ?? ""), ControlType = type.LocalizedControlType,
                Role = type.ProgrammaticName, AutomationId = info.AutomationId, ClassName = info.ClassName, Element = element };
            var child = walker.GetFirstChild(element);
            while (child is not null)
            {
                if (count >= MaxNodes) { truncated = true; break; }
                var next = walker.GetNextSibling(child);
                var childNode = ReadNode(child, walker, depth + 1, ref count, ref truncated);
                if (childNode is not null) node.Children.Add(childNode);
                child = next;
            }
            return node;
        }
        catch (ElementNotAvailableException) { return null; }
    }

    public static string Expand(AccessibleNode node)
    {
        if (node.VisualPoint != null) return "画面识别条目请在群任务中使用。";
        if (node.Element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern))
        {
            ((ExpandCollapsePattern)pattern).Expand();
            return "已请求展开，请刷新可见控件。";
        }
        return "该控件不支持无障碍展开；请直接在微信中展开，然后刷新。";
    }

    public static string Open(AccessibleNode node)
    {
        if (node.VisualPoint != null) return "画面识别条目请在群任务中使用。";
        if (node.Element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        {
            ((InvokePattern)invoke).Invoke();
            return "已请求打开，请在微信中查看结果。";
        }
        if (node.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select))
        {
            ((SelectionItemPattern)select).Select();
            return "已请求选中，请在微信中查看结果。";
        }
        return "该控件不支持无障碍打开；请直接在微信中操作。";
    }

    public static IEnumerable<AccessibleNode> Flatten(IEnumerable<AccessibleNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }
}
