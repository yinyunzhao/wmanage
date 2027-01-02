using System.Windows;
using System.Windows.Automation;

namespace WManage;

public partial class MainWindow
{
    private sealed record Slice(AccessibleNode List, List<AccessibleNode> Rows, ListPage Page);

    private async Task<Slice> GetSlice(TreeSnapshot tree, string? chat, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (chat != null && !InChat(tree, chat)) throw new InvalidOperationException("滚动时聊天标题发生变化");
        var view = WeChatView.Inspect(tree);
        var list = One(chat == null ? view.ChatLists : view.MemberLists, chat == null ? "会话列表" : "群成员列表");
        var rows = chat == null ? view.Chats : view.Members;
        var position = await RunAutomation<double?>(() =>
        {
            if (list.VisualPoint != null) return null;
            if (!list.Element.TryGetCurrentPattern(ScrollPattern.Pattern, out var value)) return null;
            var info = ((ScrollPattern)value).Current;
            return info.VerticallyScrollable ? info.VerticalScrollPercent : null;
        });
        if (position is < 0 or > 100) throw new InvalidOperationException("微信未提供有效的滚动位置");
        return new(list, rows, new(position, rows.Select(r => r.Name).ToList()));
    }

    private async Task<Slice> ScrollTo(Slice slice, double? percent, string? chat, CancellationToken token)
    {
        var window = Target;
        token.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await RunAutomation(() =>
            {
                var list = slice.List.Element;
                var scroll = (ScrollPattern)list.GetCurrentPattern(ScrollPattern.Pattern);
                if (list.Current.ProcessId != window.ProcessId || !AutomationService.Active(window))
                    throw new InvalidOperationException("微信窗口已经切换");
                limit.Token.ThrowIfCancellationRequested();
                if (percent is double target) scroll.SetScrollPercent(ScrollPattern.NoScroll, target);
                else scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                return true;
            });
        }
        finally { limit.Cancel(); }
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(160, token);
            var next = await GetSlice(await ReadPage(token), chat, token);
            if (next.Page.Position is double pos && (percent == null ? pos > slice.Page.Position : Math.Abs(pos - percent.Value) < 0.01))
                return next;
        }
        throw new InvalidOperationException("微信列表没有到达预期位置，已暂停");
    }

    private async Task<ListPages> CollectPages(TreeSnapshot tree, string? chat, CancellationToken token, bool seekOnly = false)
    {
        if (chat != null && InChat(tree, chat) && All(tree).Any(n => n.AutomationId == "expanded_grid"))
        {
            var grid = One(All(tree).Where(n => n.AutomationId == "expanded_grid"), "展开的成员列表");
            var count = int.Parse(One(All(tree).Where(n => n.AutomationId == "grid_count"), "群人数").Name);
            var reader = new AutomationService.GridReader(Target,grid,count);
            var pages = new ListPages { Grid = reader };
            if (seekOnly) return pages;
            var progress = new Progress<int>(n => StatusText.Text = $"正在读取「{chat}」成员 {n}/{count}，按 Esc 停止");
            await Task.Run(() => reader.Collect(progress, token),token);
            pages.Names.AddRange(reader.Rows.Select(r=>r.Name));
            return pages;
        }
        var slice = await GetSlice(tree, chat, token);
        if (slice.Page.Position > 0) slice = await ScrollTo(slice, 0, chat, token);
        var result = new ListPages();
        for (var i = 0; i < 1000; i++)
        {
            result.Append(slice.Page);
            StatusText.Text = $"正在读取{chat ?? "会话"}，已识别 {result.Names.Count} 项，按 Esc 停止。";
            if (slice.Page.Position is null or >= 100) return result;
            slice = await ScrollTo(slice, null, chat, token);
        }
        throw new InvalidOperationException("列表滚动次数超过上限，未保存不完整的分页结果");
    }

    internal static void MergeChatRows(SortedDictionary<int,string> rows, IEnumerable<AccessibleNode> visible, int offset)
    {
        foreach (var row in visible)
        {
            if (row.AutomationId != "chat_row" || row.VisualPoint is not { } point) continue;
            int y = offset + point.Y;
            if (!rows.Keys.Any(key => Math.Abs(key-y) <= 12)) rows.Add(y,row.Name);
        }
    }

    private async Task<(List<string> Names, AccessibleNode? Target)> ScrollChatList(
        AccessibleNode list, string? name, CancellationToken token)
    {
        var window = Target;
        Task<int> Scroll(bool top) => RunAutomation(() => AutomationService.ScrollChats(window,list,top,token));
        var rows = new SortedDictionary<int,string>();
        await Scroll(true);
        int offset = 0;
        for (int page=0; page<250; page++)
        {
            var slice = await GetSlice(await ReadPage(token),null,token);
            if (slice.List.VisualPoint == null || slice.List.VisualSize != list.VisualSize)
                throw new InvalidOperationException("会话列表布局已变化，请重试");
            var visible = slice.Rows.Where(r=>r.AutomationId=="chat_row").ToList();
            if (name != null && visible.Any(r=>r.Name==name))
                return ([],One(visible.Where(r=>r.Name==name),"群会话"));
            MergeChatRows(rows,visible,offset);
            StatusText.Text = $"正在滚动查找会话，已识别 {rows.Count} 项，按 Esc 停止";
            int delta = await Scroll(false);
            if (delta == 0)
            {
                if (offset > 0) await Scroll(true);
                if (name != null) throw new InvalidOperationException($"会话列表中未找到「{name}」，请先在微信打开该群");
                return (rows.Values.ToList(),null);
            }
            offset += delta;
        }
        throw new InvalidOperationException("会话列表过长，请先在微信打开目标群");
    }

    private async Task<AccessibleNode> LocateRow(ListPages pages, string? chat, string name, CancellationToken token)
    {
        var expected = pages.Locate(name);
        var slice = await GetSlice(await ReadPage(token), chat, token);
        if (chat == null && slice.List.VisualPoint != null)
            return One(slice.Rows.Where(r => r.Name == name && r.AutomationId == "chat_row"), "当前可见会话");
        if (!slice.Page.Names.Contains(name) && expected.Position is double percent)
            slice = await ScrollTo(slice, percent, chat, token);
        if (!pages.Matches(slice.Page))
            throw new InvalidOperationException("当前列表与读取时不一致，请重新读取");
        return One(slice.Rows.Where(r => r.Name == name), "列表中的目标");
    }

    private async Task<AccessibleNode> LocateMember(ListPages pages, string chat, int index, CancellationToken token)
    {
        if (pages.Grid is { } grid)
            return await Task.Run(() => grid.Locate(index,token),token);
        var (page, row) = pages.LocateIndex(index);
        var slice = await GetSlice(await ReadPage(token), chat, token);
        if (page.Position is double percent && slice.Page.Position != percent)
            slice = await ScrollTo(slice, percent, chat, token);
        if ((slice.Page.Position == null) != (page.Position == null) || slice.Rows.Count != page.Names.Count)
            throw new InvalidOperationException("成员分页大小变化，无法确定当前序号，请重新运行");
        return slice.Rows[row];
    }

    private async void ScanChats(object sender, RoutedEventArgs e) => await WithStop(async token =>
    {
        await BringWeChatForward();
        ClearSnapshot();
        var tree = await ReadChatPage(token);
        var list = One(WeChatView.Inspect(tree).ChatLists,"会话列表");
        var names = list.VisualPoint != null ? (await ScrollChatList(list,null,token)).Names
            : (await CollectPages(tree,null,token)).Names;
        Choices.ItemsSource = names;
        StatusText.Text = $"已读取 {names.Count} 个会话，请选择目标群。";
        Activate();
    });
}
