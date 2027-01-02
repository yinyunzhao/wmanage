namespace WManage;

// Percentages are only navigation hints. Never use a cached accessibility element after scrolling.
public sealed record ListPage(double? Position, List<string> Names);
public sealed class ListPages
{
    public List<string> Names { get; } = [];
    internal AutomationService.GridReader? Grid { get; set; }
    private readonly List<int> _starts = [];
    private readonly List<ListPage> _pages = [];

    public void Append(ListPage page)
    {
        if (page.Names.Count == 0) throw new InvalidOperationException("当前列表没有可读条目");
        if (_pages.Count == 0)
        {
            if (page.Position is > 0) throw new InvalidOperationException("未能回到列表顶部");
            Names.AddRange(page.Names);
        }
        else
        {
            var previous = _pages[^1];
            if (previous.Position == null || page.Position == null || page.Position <= previous.Position)
                throw new InvalidOperationException("滚动后位置未前进，已停止读取");
            var overlaps = Enumerable.Range(1, Math.Min(previous.Names.Count, page.Names.Count))
                .Where(len => previous.Names.TakeLast(len).SequenceEqual(page.Names.Take(len))).ToArray();
            if (overlaps.Length != 1)
                throw new InvalidOperationException("两页之间缺少唯一的重叠行，无法确定顺序，请放大微信窗口后重试");
            Names.AddRange(page.Names.Skip(overlaps[0]));
        }
        _starts.Add(Names.Count - page.Names.Count);
        _pages.Add(page);
    }

    public ListPage Locate(string name)
    {
        if (Names.Count(n => n == name) != 1)
            throw new InvalidOperationException("未找到唯一的目标条目，请核对名称");
        return _pages.First(p => p.Names.Contains(name));
    }

    public (ListPage Page, int Row) LocateIndex(int index)
    {
        if (index < 0 || index >= Names.Count) throw new InvalidOperationException("成员序号超出列表范围");
        var page = _starts.FindLastIndex(start => start <= index);
        return (_pages[page], index - _starts[page]);
    }

    public bool Matches(ListPage page) => _pages.Any(p => p.Names.SequenceEqual(page.Names));
}
