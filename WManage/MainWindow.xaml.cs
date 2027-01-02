using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace WManage;

public partial class MainWindow : Window
{
    private IReadOnlyList<AccessibleNode> _roots = [];
    private IReadOnlyList<AccessibleNode> _visible = [];
    private readonly RosterStore _store;
    private Task? _pending;
    private readonly List<Roster> _groups;
    private Roster Current => (Roster)Groups.SelectedItem;
    private List<Candidate> Members => Current.Members;
    private bool _dirty;
    private bool _busy;
    private string? _currentGridChat;

    public MainWindow() : this(new RosterStore(Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "WManage", "rosters.json")))
    {
        Loaded += ScanWindows_Click;
        _clock.Tick += ClockTick;
        _clock.Start();
        Closed += (_,_) => _clock.Stop();
    }

    public MainWindow(RosterStore store)
    {
        _store = store;
        InitializeComponent();
        try { _groups = _store.Load(); }
        catch (Exception ex)
        {
            _groups = [];
            StatusText.Text = $"读取失败，原文件将保留。{ex.Message}";
            SaveState.Text = "读取失败";
        }
        if (_groups.Count == 0) _groups.Add(new() { Title = "默认名单" });
        Groups.ItemsSource = _groups;
        Groups.SelectedIndex = 0;
        AccountKey.TextChanged += (_, _) => { CancelSchedule(); ReloadPlans(); RefreshQuota(true); };
        Closing += (_, _) => _run?.Cancel();
        Closing += (_, e) =>
        {
            if (_dirty && !Save() && MessageBox.Show("名单保存失败，仍要放弃未保存的更改并退出吗？",
                "未保存", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
    }

    private bool Save()
    {
        try
        {
            _store.Save(_groups);
            SaveState.Text = "已保存到本机";
            _dirty = false;
            return true;
        }
        catch (Exception ex)
        {
            _dirty = true;
            SaveState.Text = "未保存";
            StatusText.Text = $"保存失败，{ex.Message}";
            return false;
        }
    }

    private void CreateGroup(object sender, RoutedEventArgs e)
    {
        var title = NewTitle.Text.Trim();
        if (title.Length == 0 || _groups.Any(g => g.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = "请填写未使用的名单名称，例如 工作号 / 读书群。";
            return;
        }
        _groups.Add(new() { Title = title });
        Groups.Items.Refresh();
        Groups.SelectedItem = _groups.Last();
        NewTitle.Clear();
        StatusText.Text = "已创建本地名单，请核对微信账号和群聊。";
        Save();
    }

    private void GroupChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var group in e.RemovedItems.OfType<Roster>())
            foreach (var member in group.Members) member.Node = null;
        if (Groups.SelectedItem == null) return;
        ClearSnapshot();
        ResetFilters();
    }

    private void ResetFilters()
    {
        Keyword.Clear();
        Region.Clear();
        ProgressFilter.SelectedIndex = 0;
        ShowMembers();
    }

    private void FilterMembers(object sender, RoutedEventArgs e) => ShowMembers();

    private void ShowMembers()
    {
        if (Groups.SelectedItem == null || CandidateList == null) return;
        var visible = Members.Where(m => m.Matches(Keyword.Text.Trim(), Region.Text.Trim(), ProgressFilter.SelectedIndex)).ToList();
        CandidateList.ItemsSource = visible;
        var done = Members.Count(m => m.Done);
        Summary.Text = $"显示 {visible.Count} / {Members.Count} 人    待处理 {Members.Count - done}    已处理 {done}";
    }

    private void ImportMembers(object sender, RoutedEventArgs e)
    {
        var (added, skipped) = Current.Import(PasteRows.Text, SkipDuplicates.IsChecked == true);
        StatusText.Text = $"「{Current.Title}」新增 {added} 人，跳过 {skipped} 行。";
        if (added == 0) return;
        ResetFilters();
        if (Save()) PasteRows.Clear();
    }

    private async Task<T> RunAutomation<T>(Func<T> operation)
    {
        var task = Task.Run(operation);
        _pending = task;
        try { return await task.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (TimeoutException)
        {
            _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_pending is { IsCompleted: false })
        {
            StatusText.Text = "微信仍在响应上次请求。可继续编辑名单，稍后再试。";
            return;
        }
        if (_busy) { StatusText.Text = "正在处理，请稍候。"; return; }
        _busy = true;
        ShowButton.IsEnabled = false;
        Groups.IsEnabled = NewTitle.IsEnabled = CreateButton.IsEnabled = false;
        ScanButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        WindowSelector.IsEnabled = false;
        WorkArea.IsEnabled = false;
        try { await action(); }
        catch (TimeoutException)
        {
            ClearSnapshot();
            StatusText.Text = "微信响应超过 10 秒。请求可能仍在执行，请先核对微信结果。可继续编辑本地名单。";
        }
        catch (OperationCanceledException) { StatusText.Text = "任务已停止，已保留进度。"; }
        catch (Exception ex) { StatusText.Text = $"操作失败：{ex.Message}"; }
        finally
        {
            _busy = false;
            ShowButton.IsEnabled = true;
            Groups.IsEnabled = NewTitle.IsEnabled = CreateButton.IsEnabled = true;
            ScanButton.IsEnabled = true;
            RefreshButton.IsEnabled = true;
            WindowSelector.IsEnabled = true;
            WorkArea.IsEnabled = true;
        }
    }

    private async void ScanWindows_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        StatusText.Text = "正在扫描微信窗口…";
        ClearSnapshot();
        var result = await RunAutomation(AutomationService.FindWindows);
        for (int attempt = 0; attempt < 2 && NeedsRescan(result); attempt++)
        {
            await Task.Delay(450);
            result = await RunAutomation(AutomationService.FindWindows);
        }
        WindowSelector.ItemsSource = result.Windows;
        var mainCount = result.Windows.Count(w => w.Kind is "主窗口" or "可能的主窗口");
        WindowSelector.SelectedItem = AutoTarget(result.Windows) ?? (mainCount == 0 ? result.Windows.FirstOrDefault() : null);
        StatusText.Text = result.Windows.Count == 0
            ? $"发现 {result.ProcessCount} 个微信进程，但没有可见窗口。请打开并登录微信后重新扫描。"
            : mainCount > 1 ? "检测到多个微信主窗口，请选择目标账号对应的窗口。"
            : mainCount == 0 && result.Windows.Any(w => w.Kind == "登录页") ? "检测到微信登录页，请点击显示微信，完成登录后重新扫描。"
            : WindowSelector.SelectedItem is WeChatWindow { Hidden: true } ? "已找到隐藏的微信窗口，点击“显示微信”还原。"
            : $"发现 {result.Windows.Count} 个微信窗口，请核对目标账号。";
        if (mainCount != 1) return;
        var restore = Target.Hidden || Target.Minimized;
        if (restore) await BringWeChatForward();
        await LoadSnapshot(Target);
        if (restore) Activate();
    });

    internal static bool NeedsRescan(WindowScan scan) => scan.ProcessCount > 0 &&
        (scan.Windows.Count == 0 || scan.Windows.Any(w => w.Kind == "微信窗口" && w.Name is "微信" or "Weixin" or "WeChat"));

    internal static WeChatWindow? AutoTarget(IEnumerable<WeChatWindow> windows)
    {
        var main = windows.Where(w => w.Kind is "主窗口" or "可能的主窗口").Take(2).ToList();
        return main.Count == 1 ? main[0] : null;
    }

    private void WindowSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        AccountKey.Clear();
        ClearSnapshot();
    }

    private void ClearSnapshot()
    {
        _roots = [];
        _currentGridChat = null;
        _visible = [];
        Choices.ItemsSource = null;
        ClearStart();
        Chats.ItemsSource = VisibleMembers.ItemsSource = null;
        ChatCount.Text = "可见会话";
        MemberCount.Text = "可见群成员";
        ViewHint.Text = "请在微信中打开目标群，点击刷新可见控件。";
        ControlTree.ItemsSource = null;
        MatchList.ItemsSource = null;
        foreach (var member in Members) member.Node = null;
        CandidateList.Items.Refresh();
    }

    private async void RefreshTree_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (WindowSelector.SelectedItem is not WeChatWindow window) { StatusText.Text = "请先扫描并选择微信窗口。"; return; }
        await LoadSnapshot(window);
    });

    private async Task LoadSnapshot(WeChatWindow window)
    {
        StatusText.Text = "正在读取微信当前可见控件…";
        ClearSnapshot();
        Sources.SelectedIndex = 0;
        var snapshot = await RunAutomation(() => AutomationService.ReadVisibleTree(window));
        DisplaySnapshot(snapshot);
    }

    internal void DisplaySnapshot(TreeSnapshot snapshot)
    {
        ClearStart();
        _roots = snapshot.Roots;
        ControlTree.ItemsSource = _roots;
        MatchList.ItemsSource = null;
        var view = WeChatView.Inspect(snapshot);
        Choices.ItemsSource = view.Chats.Select(c => c.Name).ToList();
        var account = DetectAccount(snapshot);
        if (account != null) AccountKey.Text = account;
        Chats.ItemsSource = view.Chats;
        ChatCount.Text = $"可见会话  {view.Chats.Count}";
        _visible = view.Members;
        var titles = AutomationService.Flatten(_roots).Where(n => n.AutomationId == "chat_title").ToList();
        _currentGridChat = !snapshot.Truncated && titles.Count == 1 &&
            AutomationService.Flatten(_roots).Any(n=>n.AutomationId is "expand_grid" or "expanded_grid") ? titles[0].Name : null;
        if (_currentGridChat != null)
        {
            Plans.SelectedItem = Tasks.FirstOrDefault(p=>p.Chat==_currentGridChat);
            StartTitle.Text = $"「{_currentGridChat}」";
            StartHint.Text = "点击左侧“读取群成员”自动展开并滚动读取，读完后再选择起点。";
        }
        if (!snapshot.Truncated && titles.Count == 1 && view.MemberLists.Count == 1 &&
            view.Members.Count > 0 && view.MemberLists[0].VisualPoint != null && Account.Length > 0)
            ShowStart(titles[0].Name, view.Members.Select(m => m.Name).ToList(), view.Members);
        MemberSearch.Clear();
        ShowVisible();
        ViewHint.Text = view.Hint;
        var count = AutomationService.Flatten(_roots).Count();
        StatusText.Text = _currentGridChat != null ? $"已识别「{_currentGridChat}」，点击“读取群成员”获取完整列表。"
            : AutomationService.Flatten(_roots).Any(n => n.AutomationId == "switch_to_chats")
            ? "微信当前在通讯录。点击“滚动查找会话”或预览群任务时会自动切回聊天列表。"
            : view.ChatLists.Any(l => l.VisualPoint != null)
            ? $"本机画面识别到 {view.Chats.Count} 个会话、{view.Members.Count} 个可见头像。头像标识可能随头像或缩放变化，请先预览。"
            : $"读取到 {count} 个控件{(snapshot.Truncated ? "（仅部分）" : "")}。{view.Hint}";
    }

    private void ShowVisible()
    {
        var key = MemberSearch.Text.Trim();
        var rows = _visible.Where(n => n.Name.Contains(key, StringComparison.OrdinalIgnoreCase)).ToList();
        VisibleMembers.ItemsSource = rows;
        MemberCount.Text = $"可见群成员  {rows.Count} / {_visible.Count}";
    }

    private void SearchVisible(object sender, RoutedEventArgs e) => ShowVisible();
    private void SelectVisible(object sender, RoutedEventArgs e) => VisibleMembers.SelectAll();
    private void AddVisible(object sender, RoutedEventArgs e) => AddRows(VisibleMembers);
    private void LinkVisible(object sender, RoutedEventArgs e) =>
        RebindCandidate(VisibleMembers.SelectedItems.Count == 1 ? VisibleMembers.SelectedItem as AccessibleNode : null);

    private async void OpenChat(object sender, RoutedEventArgs e)
    {
        if (Chats.SelectedItem is not AccessibleNode chat) { StatusText.Text = "请先选择会话。"; return; }
        await ExecuteNodeAsync(chat, AutomationService.Open);
        ClearSnapshot();
    }

    private async void Expand_Click(object sender, RoutedEventArgs e) => await ExecuteNodeAsync(ControlTree.SelectedItem as AccessibleNode, AutomationService.Expand);
    private async void OpenNode_Click(object sender, RoutedEventArgs e) => await ExecuteNodeAsync(ControlTree.SelectedItem as AccessibleNode, AutomationService.Open);
    private async void OpenCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (CandidateList.SelectedItems.Count != 1) { StatusText.Text = "请只选择一位成员。"; return; }
        if (CandidateList.SelectedItem is Candidate { Node: null })
        {
            StatusText.Text = "请在控件树或匹配结果中选择对应条目，再点击对应的关联按钮。";
            return;
        }
        await ExecuteNodeAsync((CandidateList.SelectedItem as Candidate)?.Node, AutomationService.Open);
    }

    private async Task ExecuteNodeAsync(AccessibleNode? node, Func<AccessibleNode, string> action) => await RunAsync(async () =>
    {
        if (node is null) { StatusText.Text = "请先选择一个条目。"; return; }
        StatusText.Text = "正在操作微信控件…";
        StatusText.Text = await RunAutomation(() => action(node));
    });

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        var keyword = FilterText.Text.Trim();
        IEnumerable<AccessibleNode> scope = _roots;
        if (ScopeOnly.IsChecked == true)
        {
            if (ControlTree.SelectedItem is not AccessibleNode branch)
            {
                MatchList.ItemsSource = null;
                StatusText.Text = "请先在控件树选中成员列表所在分支。";
                return;
            }
            scope = branch.Children;
        }
        var matches = AutomationService.Flatten(scope).Where(n => !string.IsNullOrWhiteSpace(n.Name) &&
            n.Name.Contains(keyword, StringComparison.CurrentCultureIgnoreCase)).ToList();
        MatchList.ItemsSource = matches;
        StatusText.Text = $"找到 {matches.Count} 个匹配控件；请核对其是否为群成员。";
    }

    private void AddSelected_Click(object sender, RoutedEventArgs e) => AddCandidate(ControlTree.SelectedItem as AccessibleNode);
    private void AddMatch_Click(object sender, RoutedEventArgs e) => AddRows(MatchList);

    private void AddRows(ListBox list)
    {
        var selected = list.SelectedItems.Cast<AccessibleNode>().ToList();
        if (selected.Count == 0) { StatusText.Text = "请先选择匹配项。"; return; }
        var linked = Members.Select(m => m.Node).ToHashSet();
        var additions = selected.Where(n => !linked.Contains(n)).ToList();
        Members.AddRange(additions.Select(n => new Candidate { Name = n.Name, Node = n }));
        StatusText.Text = $"新增 {additions.Count} 项，跳过已关联的 {selected.Count - additions.Count} 项。请核对同名成员。";
        if (additions.Count == 0) return;
        ResetFilters();
        Save();
    }

    private void RebindTree_Click(object sender, RoutedEventArgs e) => RebindCandidate(ControlTree.SelectedItem as AccessibleNode);
    private void RebindMatch_Click(object sender, RoutedEventArgs e) =>
        RebindCandidate(MatchList.SelectedItems.Count == 1 ? MatchList.SelectedItem as AccessibleNode : null);

    private void RebindCandidate(AccessibleNode? node)
    {
        if (_busy) { StatusText.Text = "正在处理，请稍候。"; return; }
        if (CandidateList.SelectedItems.Count != 1 || CandidateList.SelectedItem is not Candidate candidate)
        {
            StatusText.Text = "请先选择需要重新关联的候选项。";
            return;
        }
        if (node is null || !AutomationService.Flatten(_roots).Any(n => ReferenceEquals(n, node)))
        {
            StatusText.Text = "请在当前匹配结果或控件树中选择对应条目。";
            return;
        }
        if (!string.Equals(candidate.Name, node.Name, StringComparison.Ordinal))
        {
            StatusText.Text = "所选控件名称与候选项不一致，请重新选择。";
            return;
        }
        if (Members.Any(c => !ReferenceEquals(c, candidate) && ReferenceEquals(c.Node, node)))
        {
            StatusText.Text = "该控件已关联其他候选项，请核对。";
            return;
        }
        candidate.Node = node;
        CandidateList.Items.Refresh();
        StatusText.Text = "已重新关联。名称相同不代表同一人，请在微信中核对。";
    }

    private void AddCandidate(AccessibleNode? node)
    {
        if (node is null || string.IsNullOrWhiteSpace(node.Name)) { StatusText.Text = "请选择有名称的控件。"; return; }
        if (Members.Any(c => ReferenceEquals(c.Node, node))) { StatusText.Text = "该条目已在候选名单中。"; return; }
        Members.Add(new Candidate { Name = node.Name, Node = node });
        ResetFilters();
        StatusText.Text = "已加入候选名单。微信界面变化后，可能需要重新选择条目。";
        Save();
    }

    private void MarkDone_Click(object sender, RoutedEventArgs e) => ChangeStatus(true);
    private void RestorePending(object sender, RoutedEventArgs e) => ChangeStatus(false);

    private void ChangeStatus(bool done)
    {
        var selected = CandidateList.SelectedItems.Cast<Candidate>().ToArray();
        if (selected.Length == 0) { StatusText.Text = "请先选择成员。"; return; }
        foreach (var member in selected) member.Done = done;
        ShowMembers();
        StatusText.Text = $"已更新 {selected.Length} 人的本地处理状态。";
        Save();
    }

    private void RemoveCandidate_Click(object sender, RoutedEventArgs e)
    {
        var selected = CandidateList.SelectedItems.Cast<Candidate>().ToHashSet();
        if (selected.Count == 0) { StatusText.Text = "请先选择成员。"; return; }
        if (MessageBox.Show($"从本地名单「{Current.Title}」移除选中的 {selected.Count} 人吗？", "移除成员",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Members.RemoveAll(selected.Contains);
        ShowMembers();
        StatusText.Text = $"已移除 {selected.Count} 人。";
        Save();
    }
}
