using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace WManage;

public partial class MainWindow : Window
{
    private IReadOnlyList<AccessibleNode> _roots = [];
    private readonly ObservableCollection<Candidate> _candidates = [];
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        CandidateList.ItemsSource = _candidates;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) { StatusText.Text = "正在处理，请稍候。"; return; }
        _busy = true;
        try { await action(); }
        catch (Exception ex) { StatusText.Text = $"操作失败：{ex.Message}。请确认微信窗口仍然打开，然后重新扫描。"; }
        finally { _busy = false; }
    }

    private async void ScanWindows_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        StatusText.Text = "正在扫描微信窗口…";
        var result = await Task.Run(AutomationService.FindWindows);
        WindowSelector.ItemsSource = result.Windows;
        WindowSelector.SelectedIndex = result.Windows.Count > 0 ? 0 : -1;
        StatusText.Text = result.Windows.Count == 0
            ? $"发现 {result.ProcessCount} 个微信进程，但没有可见窗口。请打开并登录微信后重新扫描。"
            : $"发现 {result.Windows.Count} 个可见窗口；窗口名称不一定是账号名，请在微信中核对。";
    });

    private void WindowSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _roots = [];
        ControlTree.ItemsSource = null;
        MatchList.ItemsSource = null;
        _candidates.Clear();
    }

    private async void RefreshTree_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (WindowSelector.SelectedItem is not WeChatWindow window) { StatusText.Text = "请先扫描并选择微信窗口。"; return; }
        StatusText.Text = "正在读取微信当前可见控件…";
        var snapshot = await Task.Run(() => AutomationService.ReadVisibleTree(window));
        _roots = snapshot.Roots;
        ControlTree.ItemsSource = _roots;
        MatchList.ItemsSource = null;
        StatusText.Text = snapshot.Truncated ? "控件较多，已截取部分可见内容；可在微信中调整界面后刷新。" : "已刷新可见控件；请在微信中打开目标群成员列表。";
    });

    private async void Expand_Click(object sender, RoutedEventArgs e) => await ExecuteNodeAsync(ControlTree.SelectedItem as AccessibleNode, AutomationService.Expand);
    private async void OpenNode_Click(object sender, RoutedEventArgs e) => await ExecuteNodeAsync(ControlTree.SelectedItem as AccessibleNode, AutomationService.Open);
    private async void OpenCandidate_Click(object sender, RoutedEventArgs e) => await ExecuteNodeAsync((CandidateList.SelectedItem as Candidate)?.Node, AutomationService.Open);

    private async Task ExecuteNodeAsync(AccessibleNode? node, Func<AccessibleNode, string> action) => await RunAsync(async () =>
    {
        if (node is null) { StatusText.Text = "请先选择一个条目。"; return; }
        StatusText.Text = "正在操作微信控件…";
        StatusText.Text = await Task.Run(() => action(node));
    });

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        var keyword = FilterText.Text.Trim();
        if (keyword.Length == 0) { StatusText.Text = "请输入筛选关键词。"; return; }
        var matches = AutomationService.Flatten(_roots).Where(n => n.Name.Contains(keyword, StringComparison.CurrentCultureIgnoreCase)).ToList();
        MatchList.ItemsSource = matches;
        StatusText.Text = $"找到 {matches.Count} 个匹配控件；请核对其是否为群成员。";
    }

    private void AddSelected_Click(object sender, RoutedEventArgs e) => AddCandidate(ControlTree.SelectedItem as AccessibleNode);
    private void AddMatch_Click(object sender, RoutedEventArgs e) => AddCandidate(MatchList.SelectedItem as AccessibleNode);

    private void AddCandidate(AccessibleNode? node)
    {
        if (node is null || string.IsNullOrWhiteSpace(node.Name)) { StatusText.Text = "请选择有名称的控件。"; return; }
        if (_candidates.Any(c => ReferenceEquals(c.Node, node))) { StatusText.Text = "该条目已在候选名单中。"; return; }
        _candidates.Add(new Candidate(node));
        StatusText.Text = "已加入候选名单。微信界面变化后，可能需要重新选择条目。";
    }

    private void MarkDone_Click(object sender, RoutedEventArgs e)
    {
        if (CandidateList.SelectedItem is not Candidate candidate) { StatusText.Text = "请先选择候选人。"; return; }
        candidate.Done = true;
        CandidateList.Items.Refresh();
        StatusText.Text = "已标记为处理完成；该状态由你手动记录。";
    }

    private void RemoveCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (CandidateList.SelectedItem is Candidate candidate) _candidates.Remove(candidate);
    }
}
