using System.Windows;
using System.Windows.Controls;

namespace WManage;

public partial class MainWindow
{
    public sealed record StartOption(string Label, System.Windows.Media.Imaging.BitmapSource? Avatar);
    private CancellationTokenSource? _run;
    private List<string> _startingRows = [];
    private string? _startingChat;
    private string Account => AccountKey.Text.Trim();
    private IEnumerable<GroupTask> Tasks => _groups.Select(g => g.Plan).OfType<GroupTask>().Where(p => p.Account == Account);
    private WeChatWindow Target => WindowSelector.SelectedItem as WeChatWindow ??
        throw new InvalidOperationException("请选择微信窗口");

    private static string? DetectAccount(TreeSnapshot tree) => AutomationService.Flatten(tree.Roots)
        .FirstOrDefault(n => n.AutomationId is "account_id" or "self_wxid" && n.Name.Trim().Length > 0)?.Name.Trim();

    private void ReloadPlans()
    {
        ClearStart();
        Plans.ItemsSource = Tasks.ToList();
    }

    private void PlanChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Starts != null && Plans.SelectedItem is GroupTask selected && selected.Chat != _startingChat) ClearStart();
        if (ReviewButton != null)
            ReviewButton.Visibility = Plans.SelectedItem is GroupTask { Uncertain: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void InspectPending(object sender, RoutedEventArgs e) => await WithStop(async token =>
    {
        if (Plans.SelectedItem is not GroupTask { Uncertain: true, Next: int index } plan) return;
        await BringWeChatForward();
        var page = await OpenGroup(plan, token);
        var pages = await CollectPages(page, plan.Chat, token, seekOnly:true);
        var row = await LocateMember(pages,plan.Chat,index,token);
        await Tap(row,token);
        string result = "请查看资料卡";
        if (row.Thumbnail != null)
        {
            var main = Target;
            var card = await RunAutomation(() => AutomationService.InspectCard(main,[row]));
            result = card.State switch
            {
                AutomationService.ContactState.Requested => "显示已申请",
                AutomationService.ContactState.Existing => "显示已是好友或本人",
                _ => "无法确认上次申请是否已发出"
            };
        }
        StatusText.Text = $"当前第 {index+1} 位{result}。可能已换位，未发送或修改进度。";
    });

    private void ReviewResult(object sender, RoutedEventArgs e)
    {
        if (Plans.SelectedItem is not GroupTask { Uncertain: true, Next: int index } plan || index >= plan.Order.Count) return;
        var choice = MessageBox.Show(this,
            $"请先在微信中核对「{plan.Chat}」上次处理第 {index + 1} 位时是否已经发送申请或成为好友。\n\n选“是”将移到下一位。\n选“否”会保留当前序号，下次运行重试。\n不确定时请选“取消”继续暂停。",
            "核对上次申请", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (choice == MessageBoxResult.Cancel) return;
        var quota = Quota;
        var previous = (plan.ReservedOn,quota.Used);
        plan.Reconcile(choice == MessageBoxResult.Yes,quota);
        if (!Save())
        {
            (plan.ReservedOn,quota.Used) = previous;
            plan.Next = index;
            plan.Uncertain = true;
            return;
        }
        RefreshQuota();
        ReviewButton.Visibility = Visibility.Collapsed;
        Plans.Items.Refresh();
        if (_startingChat == plan.Chat) StartProgress.Text = plan.Progress;
        StatusText.Text = $"「{plan.Chat}」{plan.Progress}。本次核对未发送申请。";
    }

    private void SaveSelection(object sender, RoutedEventArgs e) { CancelSchedule(); Save(); }
    private void StopRun(object sender, RoutedEventArgs e) => _run?.Cancel();

    private Roster NewTask(string chat)
    {
        var title = $"{Account} / {chat}";
        if (_groups.Any(g => g.Title == title)) title += " · 群任务";
        return new Roster { Title = title, Plan = new GroupTask { Account = Account, Chat = chat } };
    }

    private void QueueChats(object sender, RoutedEventArgs e)
    {
        if (Account.Length == 0 || Choices.SelectedItems.Count == 0)
        {
            StatusText.Text = "请填写账号标识并选择要处理的群聊。";
            return;
        }
        CancelSchedule();
        var selectedNames = Choices.SelectedItems.Cast<string>().ToArray();
        foreach (var name in selectedNames)
        {
            if (Tasks.Any(p => p.Chat == name)) continue;
            _groups.Add(NewTask(name));
        }
        Groups.Items.Refresh();
        Plans.ItemsSource = Tasks.ToList();
        Plans.SelectedItem = Tasks.First(p => p.Chat == selectedNames[0]);
        StatusText.Text = "选中任务行，读取群成员后选择起点。";
        Save();
    }

    private async Task BringWeChatForward()
    {
        var window = Target;
        if (window.Kind == "可能的主窗口" && (window.Hidden || (AutomationService.Active(window) && !AutomationService.HasContent(window))))
            await RestoreIcon();
        else AutomationService.Show(window);
        for (var i = 0; i < 12 && !AutomationService.Active(window); i++)
        {
            await Task.Delay(100);
            if (i == 2 && !window.Hidden) AutomationService.Show(window);
        }
        if (!AutomationService.Active(window)) throw new InvalidOperationException("无法把所选微信窗口置前，请检查是否有登录提示或弹窗");
        if (window.Kind == "可能的主窗口")
        {
            await Task.Delay(350);
            if (!AutomationService.HasContent(window) && !window.Hidden) { await RestoreIcon(); await Task.Delay(500); }
            if (!AutomationService.Active(window) || !AutomationService.HasContent(window))
                throw new InvalidOperationException("微信没有显示聊天内容，请双击微信托盘图标后重试");
        }
        if (window.Hidden || window.Minimized)
        {
            var items = WindowSelector.ItemsSource.Cast<WeChatWindow>().ToList();
            var index = items.IndexOf(window);
            var account = AccountKey.Text;
            items[index] = window with { Hidden = false, Minimized = false };
            WindowSelector.ItemsSource = items;
            WindowSelector.SelectedIndex = index;
            AccountKey.Text = account;
        }
    }

    private async Task RestoreIcon()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_run?.Token ?? CancellationToken.None);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        try { await RunAutomation(() => { AutomationService.RestoreFromTray(limit.Token); return true; }); }
        finally { limit.Cancel(); }
    }

    private async void ShowWechat(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        await BringWeChatForward();
        if (Target.Kind is "主窗口" or "可能的主窗口") await LoadSnapshot(Target);
        else StatusText.Text = "已显示所选微信窗口。";
    });

    private async Task<TreeSnapshot> ReadPage(CancellationToken token, WeChatWindow? surface = null)
    {
        token.ThrowIfCancellationRequested();
        var window = surface ?? Target;
        var tree = await RunAutomation(() => AutomationService.ReadVisibleTree(window));
        token.ThrowIfCancellationRequested();
        if (tree.Truncated) throw new InvalidOperationException("当前页面读取不完整，请调整微信窗口后重试");
        if (DetectAccount(tree) is string id)
        {
            if (Account.Length == 0) AccountKey.Text = id;
            else if (id != Account) throw new InvalidOperationException("微信账号与当前任务不符");
        }
        else if (surface == null && Account.StartsWith("头像标识 ", StringComparison.Ordinal))
            throw new InvalidOperationException("当前画面无法核对登录头像，任务已暂停");
        return tree;
    }

    private async Task Tap(AccessibleNode node, CancellationToken token, WeChatWindow? surface = null)
    {
        var window = surface ?? Target;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await RunAutomation(() => { AutomationService.Click(window, node, timeout.Token); return true; });
        }
        finally { timeout.Cancel(); }
        await Task.Delay(650, token);
    }

    private static AccessibleNode One(IEnumerable<AccessibleNode> matches, string description)
    {
        var rows = matches.Take(2).ToList();
        if (rows.Count != 1) throw new InvalidOperationException($"无法唯一定位{description}，任务已暂停");
        return rows[0];
    }

    private static IEnumerable<AccessibleNode> All(TreeSnapshot page) => AutomationService.Flatten(page.Roots);
    private static bool InChat(TreeSnapshot page, string title) => All(page).Any(n =>
        (n.AutomationId is "chat_title" or "group_title" || n.ClassName is "mmui::ChatTitle" or "mmui::ChatTitleView")
        && (n.AutomationId == "chat_title" ? n.Name == title : AutomationService.MatchesTitle(n.Name, title)));

    private async Task<TreeSnapshot> ReadChatPage(CancellationToken token)
    {
        var page = await ReadPage(token);
        var tab = All(page).SingleOrDefault(n => n.AutomationId == "switch_to_chats" && n.VisualPoint != null);
        if (tab == null) return page;
        StatusText.Text = "正在从通讯录切回微信聊天列表…";
        await Tap(tab, token);
        page = await ReadPage(token);
        if (WeChatView.Inspect(page).ChatLists.Count != 1)
            throw new InvalidOperationException("微信没有显示聊天列表，请检查当前页面");
        return page;
    }

    private async Task<TreeSnapshot> OpenGroup(GroupTask plan, CancellationToken token)
    {
        var page = await ReadChatPage(token);
        if (!InChat(page, plan.Chat))
        {
            var view = WeChatView.Inspect(page);
            var list = One(view.ChatLists,"会话列表");
            var chat = list.VisualPoint != null && !view.Chats.Any(r=>r.Name==plan.Chat && r.AutomationId=="chat_row")
                ? (await ScrollChatList(list,plan.Chat,token)).Target!
                : await LocateRow(await CollectPages(page,null,token),null,plan.Chat,token);
            await Tap(chat, token);
            page = await ReadPage(token);
        }
        if (!InChat(page, plan.Chat)) throw new InvalidOperationException("未能核对当前聊天标题");
        if (WeChatView.Inspect(page).Members.Count == 0 && !All(page).Any(n => n.AutomationId is "expand_grid" or "expanded_grid"))
        {
            await Tap(One(All(page).Where(n => n.Role == "ControlType.Button" && n.Name is "聊天信息" or "群聊信息"), "聊天信息按钮"), token);
            page = await ReadPage(token);
        }
        if (InChat(page, plan.Chat) && All(page).Any(n=>n.AutomationId=="expand_grid"))
        {
            await Tap(One(All(page).Where(n => n.AutomationId=="expand_grid"), "查看更多"), token);
            page = await ReadPage(token);
        }
        if (InChat(page,plan.Chat) && All(page).Any(n=>n.AutomationId=="expanded_grid")) return page;
        var members = WeChatView.Inspect(page).Members;
        if (!InChat(page, plan.Chat) || members.Count == 0) throw new InvalidOperationException("未能核对群名和可见成员列表");
        return page;
    }

    private async void ReadGroup(object sender, RoutedEventArgs e) => await WithStop(async token =>
    {
        var plan = Plans.SelectedItem as GroupTask;
        if (plan == null && _currentGridChat != null && Account.Length > 0)
            plan = new GroupTask { Chat = _currentGridChat, Account = Account };
        if (plan == null) throw new InvalidOperationException("请先选择群任务行");
        ClearStart();
        await BringWeChatForward();
        TreeSnapshot page;
        ListPages pages;
        try
        {
            page = await OpenGroup(plan, token);
            pages = await CollectPages(page, plan.Chat, token);
        }
        finally { Activate(); }
        var names = pages.Names;
        ShowStart(plan.Chat, names, pages.Grid?.Rows ?? WeChatView.Inspect(page).Members);
        StatusText.Text = $"「{plan.Chat}」读取到 {names.Count} 位成员，请选择起始位置。";
        Activate();
    });

    private void ClearStart()
    {
        _startingChat = null;
        _startingRows = [];
        Starts.ItemsSource = null;
        StartTitle.Text = "选择起始成员";
        StartHint.Text = "在微信展开群信息后刷新，或从左侧选中一项群任务，点击“读取群成员”。";
        StartProgress.Text = "";
        SaveStart.IsEnabled = false;
    }

    private void ShowStart(string chat, List<string> names, List<AccessibleNode> rows)
    {
        ClearStart();
        _startingChat = chat;
        _startingRows = names;
        StartTitle.Text = $"「{chat}」 · {names.Count} 位可读取成员";
        StartHint.Text = "请选择第一位要处理的成员。保存起点不会发送申请。";
        var current = Tasks.SingleOrDefault(p => p.Chat == chat);
        Plans.SelectedItem = current;
        SaveStart.Content = current?.Next != null ? "更新此群起点" : "加入群任务并设为起点";
        StartProgress.Text = current?.Progress ?? "未设置起点";
        Starts.ItemsSource = _startingRows.Select((name, i) =>
        {
            var avatar = i < rows.Count && rows[i].Name == name ? rows[i].Thumbnail : null;
            return new StartOption(avatar == null ? $"第 {i + 1} 位   {name}" : $"第 {i + 1} 位", avatar);
        }).ToList();
    }

    private void StartChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SaveStart == null) return;
        SaveStart.IsEnabled = Starts.SelectedIndex >= 0 && _startingChat != null && Account.Length > 0;
        if (SaveStart.IsEnabled) StartProgress.Text = $"将从第 {Starts.SelectedIndex + 1} 位开始，尚未保存。";
    }

    private void SetStart(object sender, RoutedEventArgs e)
    {
        if (_startingChat is not string chat || Account.Length == 0 || Starts.SelectedIndex < 0)
        {
            StatusText.Text = "请读取群成员并选择起始位置。";
            return;
        }
        var index = Starts.SelectedIndex;
        var existing = Tasks.SingleOrDefault(p => p.Chat == chat);
        if (existing?.Uncertain == true) { StatusText.Text = "请先核对上次申请结果。"; return; }
        var roster = existing == null ? NewTask(chat) : _groups.Single(g => g.Plan == existing);
        var plan = roster.Plan!;
        var previous = (plan.Order, plan.Next);
        CancelSchedule();
        plan.SetStart(_startingRows, index);
        if (existing == null) _groups.Add(roster);
        if (!Save())
        {
            if (existing == null) _groups.Remove(roster);
            (plan.Order, plan.Next) = previous;
            return;
        }
        Groups.Items.Refresh();
        Plans.ItemsSource = Tasks.ToList();
        Plans.SelectedItem = plan;
        Plans.ScrollIntoView(plan);
        SaveStart.IsEnabled = false;
        SaveStart.Content = "更新此群起点";
        StartProgress.Text = plan.Progress;
        StatusText.Text = $"「{chat}」已保存起点，可点击“预览下一位”核对。";
    }

    private void PersistProgress()
    {
        if (!Save()) throw new InvalidOperationException("进度无法保存，任务已暂停");
    }

    private void RefreshProgress()
    {
        RefreshQuota();
        Plans.Items.Refresh();
        if (_startingChat != null && Tasks.FirstOrDefault(p => p.Chat == _startingChat) is { } current)
            StartProgress.Text = current.Progress;
        ReviewButton.Visibility = Plans.SelectedItem is GroupTask { Uncertain: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task WithStop(Func<CancellationToken, Task> work) => await RunAsync(async () =>
    {
        using var cancel = new CancellationTokenSource();
        _run = cancel;
        var escape = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        escape.Tick += (_, _) => { if (AutomationService.EscapePressed) cancel.Cancel(); };
        escape.Start();
        StopButton.IsEnabled = true;
        try { await work(cancel.Token); }
        finally
        {
            escape.Stop();
            StopButton.IsEnabled = false;
            _run = null;
        }
    });

    private async void PreviewNext(object sender, RoutedEventArgs e) => await WithStop(async token =>
    {
        if (Plans.SelectedItem is not GroupTask plan) throw new InvalidOperationException("请先选择一行群任务");
        if (plan.ResolveIndex(plan.Order.Count) == null) { StatusText.Text = "本批已完成。"; return; }
        await BringWeChatForward();
        var page = await OpenGroup(plan, token);
        var members = await CollectPages(page, plan.Chat, token, seekOnly: true);
        var index = plan.ResolveIndex(members.Grid?.Count ?? members.Names.Count)!.Value;
        var row = await LocateMember(members, plan.Chat, index, token);
        await PointOnly(row, token);
        StatusText.Text = $"已定位「{plan.Chat}」当前第 {index + 1} 位。未发送申请，进度保持不变。";
    });

    private async Task PointOnly(AccessibleNode row, CancellationToken token)
    {
        var window = Target;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await RunAutomation(() =>
            {
                AutomationService.PointAt(window, row, limit.Token);
                return true;
            });
        }
        finally { limit.Cancel(); }
    }

    internal static int? CheckPosition(GroupTask plan, ListPages pages)
    {
        if (plan.Next != null) return plan.ResolveIndex(pages.Names.Count);
        return pages.Grid == null ? null : pages.Names.Count / 2;
    }

    private async void CheckGroups(object sender, RoutedEventArgs e) => await WithStop(async token =>
    {
        var selected = Choices.SelectedItems.Cast<string>().ToArray();
        if (Account.Length == 0 || selected.Length == 0)
            throw new InvalidOperationException("请核对账号并在上方选择要预检的群");
        if (selected.Any(chat=>Choices.Items.Cast<string>().Count(v=>v==chat)!=1))
            throw new InvalidOperationException("会话列表存在同名群，请先核对");
        var queue = selected.Select(chat => Tasks.SingleOrDefault(t=>t.Chat==chat)
            ?? new GroupTask { Chat=chat, Account=Account }).ToList();
        var results = new List<string>();
        await BringWeChatForward();
        try
        {
            foreach (var plan in queue)
            {
                token.ThrowIfCancellationRequested();
                StatusText.Text = $"正在预检「{plan.Chat}」";
                try
                {
                    var page = await OpenGroup(plan,token);
                    var pages = await CollectPages(page,plan.Chat,token);
                    var target = CheckPosition(plan,pages);
                    if (target is int index)
                    {
                        var row = await LocateMember(pages,plan.Chat,index,token);
                        if (plan.Next != null) await PointOnly(row,token);
                        else
                        {
                            var window = Target;
                            await RunAutomation(() => { AutomationService.VerifyVisualTarget(window,row); return true; });
                        }
                    }
                    var state = plan.Next == null ? "未设起点" : target == null ? "本批完成" : $"定位到第 {target+1} 位";
                    results.Add($"「{plan.Chat}」{pages.Names.Count} 人，{state}");
                }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidOperationException($"「{plan.Chat}」预检暂停，已通过 {results.Count} 群。{ex.Message}",ex);
                }
            }
            StatusText.Text = $"预检通过 {results.Count} 群，未发送或保存。{string.Join("。",results)}";
        }
        finally { Activate(); }
    });

    private async void RunGroups(object sender, RoutedEventArgs e) => await WithStop(token => ExecuteTasks(false,token));
    private async void RunOne(object sender, RoutedEventArgs e) => await WithStop(token => ExecuteTasks(true,token));

    internal static List<GroupTask> RunQueue(IEnumerable<GroupTask> tasks, bool single, GroupTask? selected)
    {
        var queue = tasks.Where(p => p.Selected && (!single || p == selected)).ToList();
        if (single && queue.Count != 1) throw new InvalidOperationException("请选中一行并勾选该群任务");
        if (queue.Count == 0) throw new InvalidOperationException("请先勾选群任务");
        foreach (var plan in queue) plan.ResolveIndex(plan.Order.Count);
        return queue;
    }

    private async Task ExecuteTasks(bool single, CancellationToken token)
    {
        var queue = RunQueue(Tasks,single,Plans.SelectedItem as GroupTask);
        if (queue.All(p => p.Next == p.Order.Count)) { StatusText.Text = "所选任务均已完成。"; return; }
        CheckLimitSaved();
        var quota = Quota;
        var day = DailyQuota.Today;
        if (quota.Remaining(day) == 0) { StatusText.Text = "今日申请已达限额，进度保持不变。"; return; }
        PersistProgress();
        await BringWeChatForward();
        foreach (var plan in queue)
        {
            if (plan.Next == plan.Order.Count) continue;
            var page = await OpenGroup(plan, token);
            var members = await CollectPages(page, plan.Chat, token, seekOnly: true);
            while (plan.ResolveIndex(members.Grid?.Count ?? members.Names.Count) is int index)
            {
                if (DailyQuota.Today != day || !ReferenceEquals(quota,Quota) || plan.Account != Account)
                    throw new InvalidOperationException("日期或账号变化，已保留进度");
                StatusText.Text = $"「{plan.Chat}」{plan.Progress}";
                var row = await LocateMember(members, plan.Chat, index, token);
                await Tap(row, token);
                try
                {
                    if (row.Thumbnail != null) await HandleVisualCard(plan, index, row, token);
                    else await HandleProfile(plan, index, row.Name, token);
                }
                catch
                {
                    Plans.SelectedItem = plan;
                    Plans.ScrollIntoView(plan);
                    throw;
                }
                finally { RefreshProgress(); }
                if (quota.Remaining(day) == 0)
                {
                    StatusText.Text = $"今日申请已达限额 {quota.Limit} 次，已停止。「{plan.Chat}」{plan.Progress}";
                    Activate();
                    return;
                }
                if (single)
                {
                    StatusText.Text = $"「{plan.Chat}」已处理一位并停止。{plan.Progress}";
                    Activate();
                    return;
                }
            }
        }
        StatusText.Text = "所选群的本批成员已处理。";
    }

    private async Task HandleVisualCard(GroupTask plan, int index, AccessibleNode row, CancellationToken token)
    {
        var main = Target;
        var card = await ProcessVisualContact(plan, index, row.Name, Quota,
            () => RunAutomation(() => AutomationService.InspectCard(main, [row])),
            async current =>
            {
                await Tap(current.Add!, token, current.Window);
                if (AutomationService.Active(current.Window)) return;
                var application = await RunAutomation(() => AutomationService.InspectApplication(main, current));
                await Tap(application.Button, token, application.Surface);
            }, PersistProgress, token);
        token.ThrowIfCancellationRequested();
        AutomationService.DismissCard(main,card);
        for (int i=0; i<12 && !AutomationService.Active(main); i++) await Task.Delay(100,token);
        if (!AutomationService.Active(main)) throw new InvalidOperationException("请返回微信主窗口核对进度");
    }

    internal static async Task<AutomationService.ContactCard> ProcessVisualContact(GroupTask plan, int index, string member, DailyQuota quota,
        Func<Task<AutomationService.ContactCard>> readCard, Func<AutomationService.ContactCard,Task> request,
        Action persist, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var card = await readCard();
        token.ThrowIfCancellationRequested();
        if (card.Member != member || card.State == AutomationService.ContactState.Unknown)
            throw new InvalidOperationException("资料卡头像或好友状态不明确，未点击添加。请检查微信并关闭资料卡后重试");
        async Task RequestAndVerify()
        {
            await request(card);
            // A slow server can leave the old Add button visible for several frames.
            // Only re-read the same card. Never repeat a click while awaiting a result.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) await Task.Delay(250 * attempt, token);
                var result = await readCard();
                if (result.Window.Handle != card.Window.Handle || result.Member != member ||
                    result.Nickname != card.Nickname) break;
                if (result.State is AutomationService.ContactState.Requested or AutomationService.ContactState.Existing)
                {
                    card = result;
                    return;
                }
            }
            throw new InvalidOperationException("上次申请结果不明确，请先核对进度");
        }
        await plan.ProcessMember(index,quota,card.State == AutomationService.ContactState.CanAdd ? RequestAndVerify : null,
            persist, token);
        return card;
    }

    private async Task HandleProfile(GroupTask plan, int index, string name, CancellationToken token)
    {
        var surface = AutomationService.CurrentSurface(Target);
        var page = await ReadPage(token, surface);
        var card = One(All(page).Where(n => n.ClassName is "mmui::ContactProfile" or "mmui::ContactCard"
            || n.AutomationId == "contact_profile"), "成员资料卡");
        var fields = AutomationService.Flatten(card.Children).ToList();
        One(fields.Where(n => n.Role == "ControlType.Text" && n.Name == name), "资料卡昵称");
        var actions = fields.Where(n => n.Role == "ControlType.Button").ToList();
        var action = One(actions.Where(n => n.Name is "发消息" or "添加到通讯录" or "加为朋友" or "已发送" or "等待验证" or "已发送申请"), "好友状态");
        if (action.Name is "发消息" or "已发送" or "等待验证" or "已发送申请")
        {
            await plan.ProcessMember(index, Quota, null, PersistProgress, token);
            await Tap(One(actions.Where(n => n.Name == "关闭"), "资料卡关闭按钮"), token, surface);
            return;
        }
        List<AccessibleNode> details = [];
        await plan.ProcessMember(index, Quota, async () =>
        {
            await Tap(action, token, surface);
            surface = AutomationService.CurrentSurface(Target);
            page = await ReadPage(token, surface);
            var dialog = One(All(page).Where(n => n.Role == "ControlType.Window" &&
                n.Name is "申请添加朋友" or "添加朋友" or "发送添加朋友申请"), "好友申请窗口");
            var contents = AutomationService.Flatten(dialog.Children).ToList();
            One(contents.Where(n => n.Role == "ControlType.Text" && n.Name == name), "申请对象");
            await Tap(One(contents.Where(n => n.Role == "ControlType.Button" && n.Name == "发送"), "好友申请发送按钮"), token, surface);
            surface = AutomationService.CurrentSurface(Target);
            page = await ReadPage(token, surface);
            var result = One(All(page).Where(n => n.AutomationId == "contact_profile" ||
                n.ClassName is "mmui::ContactProfile" or "mmui::ContactCard"), "发送后的资料卡");
            details = AutomationService.Flatten(result.Children).ToList();
            One(details.Where(n => n.Role == "ControlType.Text" && n.Name == name), "发送结果对应的昵称");
            One(details.Where(n => n.Name is "已发送" or "等待验证" or "发消息" or "已发送申请"), "申请结果");
        }, PersistProgress, token);
        await Tap(One(details.Where(n => n.Role == "ControlType.Button" && n.Name == "关闭"), "资料卡关闭按钮"), token, surface);
    }
}
