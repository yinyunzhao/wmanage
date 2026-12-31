using System.Diagnostics;
using System.Windows.Automation;

namespace WManage;

public sealed record WeChatWindow(int ProcessId, int Handle, string Name, string ProcessName, AutomationElement Element)
{
    public string Display => $"{(string.IsNullOrWhiteSpace(Name) ? "微信窗口（名称不可用）" : Name)}  ·  PID {ProcessId}  ·  窗口 {Handle:X}";
}

public sealed class AccessibleNode
{
    public required string Name { get; init; }
    public required string ControlType { get; init; }
    public required AutomationElement Element { get; init; }
    public List<AccessibleNode> Children { get; } = [];
    public string Display => $"{(string.IsNullOrWhiteSpace(Name) ? "（未命名）" : Name)}  [{ControlType}]";
}

public sealed class Candidate(AccessibleNode node)
{
    public AccessibleNode Node { get; } = node;
    public bool Done { get; set; }
    public string Display => $"{(Done ? "✓ 已处理" : "○ 待处理")}  {Node.Name}";
}

public sealed record WindowScan(IReadOnlyList<WeChatWindow> Windows, int ProcessCount);
public sealed record TreeSnapshot(IReadOnlyList<AccessibleNode> Roots, bool Truncated);

public static class AutomationService
{
    private const int MaxNodes = 700;
    private const int MaxDepth = 18;

    public static WindowScan FindWindows()
    {
        var processes = Process.GetProcesses()
            .Where(p => p.ProcessName.Equals("Weixin", StringComparison.OrdinalIgnoreCase)
                     || p.ProcessName.Equals("WeChat", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var processNames = processes.ToDictionary(p => p.Id, p => p.ProcessName);
        foreach (var process in processes) process.Dispose();
        var windows = new List<WeChatWindow>();
        var children = AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition);
        foreach (AutomationElement child in children)
        {
            try
            {
                var info = child.Current;
                if (processNames.TryGetValue(info.ProcessId, out var processName) && info.NativeWindowHandle != 0 && !info.IsOffscreen)
                    windows.Add(new(info.ProcessId, info.NativeWindowHandle, info.Name, processName, child));
            }
            catch (ElementNotAvailableException) { }
        }
        return new(windows, processNames.Count);
    }

    public static TreeSnapshot ReadVisibleTree(WeChatWindow window)
    {
        var count = 0;
        var truncated = false;
        var root = ReadNode(window.Element, 0, ref count, ref truncated);
        return new(root is null ? [] : [root], truncated);
    }

    private static AccessibleNode? ReadNode(AutomationElement element, int depth, ref int count, ref bool truncated)
    {
        if (count >= MaxNodes || depth > MaxDepth) { truncated = true; return null; }
        try
        {
            var info = element.Current;
            if (info.IsOffscreen) return null;
            count++;
            var node = new AccessibleNode { Name = info.Name ?? "", ControlType = info.ControlType.LocalizedControlType, Element = element };
            var walker = TreeWalker.ControlViewWalker;
            var child = walker.GetFirstChild(element);
            while (child is not null)
            {
                if (count >= MaxNodes) { truncated = true; break; }
                var next = walker.GetNextSibling(child);
                var childNode = ReadNode(child, depth + 1, ref count, ref truncated);
                if (childNode is not null) node.Children.Add(childNode);
                child = next;
            }
            return node;
        }
        catch (ElementNotAvailableException) { return null; }
    }

    public static string Expand(AccessibleNode node)
    {
        if (node.Element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern))
        {
            ((ExpandCollapsePattern)pattern).Expand();
            return "已请求展开，请刷新可见控件。";
        }
        return "该控件不支持无障碍展开；请直接在微信中展开，然后刷新。";
    }

    public static string Open(AccessibleNode node)
    {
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
