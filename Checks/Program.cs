using System.IO;
using System.Windows;
using System.Windows.Controls;
using WManage;

static partial class Program
{
    static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--scan"])
        {
            WindowScan scan;
            try { scan = AutomationService.FindWindows(); }
            catch (InvalidOperationException ex) { Console.WriteLine(ex.Message); Environment.ExitCode = 1; return; }
            Console.WriteLine($"Processes={scan.ProcessCount}, windows={scan.Windows.Count}, minimized={scan.Windows.Count(w => w.Minimized)}");
            List<AccessibleNode> visible = [];
            foreach (var window in scan.Windows.Where(w => !w.Minimized))
            {
                Console.WriteLine($"{window.Kind} hidden={window.Hidden} handle={window.Handle} painted={AutomationService.HasContent(window)}");
                try
                {
                    if (window.Hidden) continue;
                    if (window.Kind == "浮窗")
                    {
                        var main = scan.Windows.FirstOrDefault(w => w.ProcessId == window.ProcessId && w.Kind == "可能的主窗口");
                        if (main != null)
                        {
                            var card = Task.Run(() => AutomationService.InspectCard(main, visible)).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
                            Console.WriteLine($"Card state={card.State}, matched={visible.Count(m=>m.Name==card.Member)}, addTarget={card.Add!=null}");
                        }
                    }
                    var snapshot = Task.Run(() => AutomationService.ReadVisibleTree(window))
                        .WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                    var nodes = AutomationService.Flatten(snapshot.Roots).ToList();
                    var view = WeChatView.Inspect(snapshot);
                    if (view.MemberLists.SingleOrDefault(n=>n.AutomationId=="expanded_grid") is { } grid)
                    {
                        var count = int.Parse(nodes.Single(n=>n.AutomationId=="grid_count").Name);
                        visible = new AutomationService.GridReader(window,grid,count).SampleVisibleRows();
                        Console.WriteLine($"Grid sample={visible.Count}");
                    }
                    if (window.Kind == "主窗口")
                        Console.WriteLine($"NativeChats={view.Chats.Count(n=>n.AutomationId.StartsWith("session_item_"))}, account={nodes.Any(n=>n.AutomationId=="account_id")}, titleMatches={view.Chats.Count(n=>n.Name==AutomationService.NativeTitle(snapshot))}");
                    var guarded = nodes.Where(n => n.ExpectedRegion != null).ToList();
                    foreach (var node in guarded) AutomationService.VerifyVisualTarget(window, node);
                    if (guarded.Count > 0)
                        Console.WriteLine($"Verified={guarded.Count}, clickableChats={view.Chats.Count(c => c.AutomationId == "chat_row")}, currentMatches={view.Chats.Count(c => c.AutomationId == "chat_row" && nodes.Any(n => n.AutomationId == "chat_title" && n.Name == c.Name))}");
                    if (view.Members.Count > 0) visible = view.Members;
                    if (view.Members.Count > 0)
                    {
                        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "probe.json");
                        var screen = new MainWindow(new RosterStore(temp));
                        screen.DisplaySnapshot(snapshot);
                        var starts = (ListBox)screen.FindName("Starts");
                        Console.WriteLine($"Options={starts.Items.Count}, selected={starts.SelectedIndex}, saved={File.Exists(temp)}");
                        screen.Close();
                    }
                    Console.WriteLine($"Chats={view.Chats.Count}, members={view.Members.Count}, title={nodes.Any(n=>n.AutomationId=="chat_title")}");
                    foreach (var m in view.Members) Console.WriteLine($"Point={m.VisualPoint}");
                    foreach (var group in nodes.GroupBy(n => (n.Role, n.ClassName)))
                        Console.WriteLine($"{group.Key} x{group.Count()} named={group.Count(n => n.Name.Length > 0)}");
                    Console.WriteLine($"Nodes={nodes.Count}, lists={nodes.Count(n => n.Role == "ControlType.List")}, truncated={snapshot.Truncated}");
                }
                catch (Exception ex) { Console.WriteLine(ex.GetType().Name); }
            }
            return;
        }
        var dir = Directory.CreateTempSubdirectory("WManageTest");
        try
        {
            var path = Path.Combine(dir.FullName, "test.json");
            CheckProgress(Path.Combine(dir.FullName, "progress.json"));
            CheckInterruptedRun(Path.Combine(dir.FullName,"run.json")).GetAwaiter().GetResult();
            CheckQuota(Path.Combine(dir.FullName,"daily.json")).GetAwaiter().GetResult();
            CheckPages();
            CheckNativeChats();
            CheckGridShift();
            CheckContacts();
            CheckVisualRun(Path.Combine(dir.FullName,"visual.json"));
            CheckStartScreen(Path.Combine(dir.FullName, "start.json"));
            var window = new MainWindow(new RosterStore(path));
            T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
            void Click(string label)
            {
                var button = Children(window).OfType<Button>().Single(b => Equals(b.Content, label));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            window.Measure(new Size(940, 650));
            window.Arrange(new Rect(0, 0, 940, 650));
            Find<TabControl>("Sources").SelectedIndex = 1;
            Find<TextBox>("PasteRows").Text = "小林\t杭州\tA\r\n小林\t杭州\tA\r\n小林\t北京\tB\r\n小杨";
            Click("导入当前名单");
            var grid = Find<DataGrid>("CandidateList");
            Check(grid.Items.Count == 3, "duplicate handling");
            Find<TextBox>("Region").Text = "北京";
            Find<TextBox>("Keyword").Text = "b";
            Check(grid.Items.Count == 1, "combined filter");
            grid.SelectAll();
            Click("标记已处理");
            Find<ComboBox>("ProgressFilter").SelectedIndex = 1;
            Check(grid.Items.Count == 0, "pending filter");
            Find<TextBox>("NewTitle").Text = "第二组";
            Click("新建名单");
            Check(grid.Items.Count == 0, "group separation");
            Find<TextBox>("PasteRows").Text = "小林\n小林";
            Find<CheckBox>("SkipDuplicates").IsChecked = false;
            Click("导入当前名单");
            grid.SelectAll();
            Click("标记已处理");
            Check(new RosterStore(path).Load()[1].Members.Count(m => m.Done) == 2, "batch update");
            grid.SelectAll();
            Click("恢复待处理");
            Find<ComboBox>("Groups").SelectedIndex = 0;
            Check(grid.Items.Count == 3, "group restore");
            window.Close();
            var reopened = new MainWindow(new RosterStore(path));
            var saved = ((DataGrid)reopened.FindName("CandidateList")).Items.Cast<Candidate>().ToList();
            Check(saved.Count == 3 && saved.Single(m => m.Done).Region == "北京", "restart");
            reopened.Close();
            var store = new RosterStore(path);
            var groups = store.Load();
            Check(groups[1].Members.Count == 2 && groups[1].Members.All(m => !m.Done), "same names");
            File.WriteAllText(path, "invalid");
            try { store.Save(groups); throw new Exception("overwrote changes"); }
            catch (IOException) { Check(File.ReadAllText(path) == "invalid", "original protected"); }
            Console.WriteLine("Roster workflow passed.");
        }
        finally { dir.Delete(true); }
    }

    static void CheckGridShift()
    {
        const int stride = 320;
        var data = new byte[stride*500];
        new Random(17).NextBytes(data);
        var first = data[..(stride*300)];
        foreach (var shift in new[]{0,37,146,180})
            Check(AutomationService.GridShift(first,data[(stride*shift)..(stride*(shift+300))],stride,120)==shift,"partial row alignment");
        try { AutomationService.GridShift(first,data[(stride*200)..],stride,120); throw new Exception("gap accepted"); }
        catch (InvalidOperationException) {}
        try { AutomationService.GridShift(new byte[first.Length],new byte[first.Length],stride,120); throw new Exception("uniform accepted"); }
        catch (InvalidOperationException) {}
        Console.WriteLine("Grid overlap checks passed.");
    }

    static void CheckNativeChats()
    {
        var main = new WeChatWindow(1, 1, "微信", true) { Kind="可能的主窗口" };
        var login = new WeChatWindow(2, 2, "微信", false) { Kind="登录页" };
        Check(MainWindow.AutoTarget([login,main]) == main, "restore sole minimized account");
        Check(MainWindow.AutoTarget([login]) == null, "never auto-open login");
        Check(MainWindow.NeedsRescan(new([login,main with {Kind="微信窗口"}],2)), "retry unresolved main");
        Check(!MainWindow.NeedsRescan(new([login,main],2)), "stop retry after window classification");
        Check(MainWindow.AutoTarget([main,login with { Kind="主窗口" }]) == null, "require account choice");
        const string name = "A 组🏡";
        const string id = "session_item_" + name;
        foreach (var raw in new[] { name + " 第一条 08:01", name + " 新消息 10:30" })
            Check(AutomationService.ControlName("mmui::ChatSessionCell",id,raw) == name, "stable chat id");
        Check(AutomationService.ControlName("other",id,"raw") == "raw", "unrelated control");
        static AccessibleNode Node(string role, string id, string label) => new()
            { Element=null!, Role="ControlType."+role, ControlType=role, AutomationId=id, Name=label };
        var editor = Node("Edit","chat_input_field",name);
        var heading = Node("Text","content_view.top_content_view.title_h_view.left.big_title",name+"(146)");
        Check(AutomationService.NativeTitle(new([editor,heading],false)) == name, "group size in header");
        Check(AutomationService.NativeTitle(new([editor,Node("Text","message",name)],false)) == null, "message cannot supply title");
        Check(AutomationService.NativeTitle(new([Node("Edit","chat_input_field","A"),heading],false)) == null, "partial title");
        Check(AutomationService.MatchesTitle(name+" （3）",name) && !AutomationService.MatchesTitle(name+"(群)",name), "title suffix");
        Check(AutomationService.MemberRowY(159,3,106d/96) == 351, "fourth row center");
        Console.WriteLine("Native chat identity and portrait layout passed.");
    }

    static void CheckContacts()
    {
        var pixels = new byte[16];
        System.Windows.Media.Imaging.BitmapSource Frame() =>
            System.Windows.Media.Imaging.BitmapSource.Create(2,2,96,96,System.Windows.Media.PixelFormats.Bgra32,null,pixels,8);
        var snapshot = AutomationService.SurfacePixels(Frame());
        var crop = new Int32Rect(0,0,1,1);
        var region = AutomationService.SurfacePixels(new System.Windows.Media.Imaging.CroppedBitmap(Frame(),crop));
        Check(AutomationService.SameSurface(snapshot,Frame()), "unchanged popup");
        pixels[5] = 1;
        Check(!AutomationService.SameSurface(snapshot,Frame()), "replaced popup");
        Check(AutomationService.SameSurface(region,Frame(),crop), "ignore changes outside title");
        pixels[0] = 1;
        Check(!AutomationService.SameSurface(region,Frame(),crop), "detect changed title");
        Check(AutomationService.MatchPortrait([7,65,80]) == 0, "unique portrait");
        var solid = Enumerable.Repeat((byte)120,128*128*4).ToArray();
        Check(AutomationService.Distance(Frame(),solid,128,1) > 100,"different portrait pixels");
        Array.Fill(pixels,(byte)120);
        Check(AutomationService.Distance(Frame(),solid,128,1)==0,"matching portrait pixels");
        Check(AutomationService.MatchPortrait([7,9,80]) == -1, "ambiguous portrait");
        Check(AutomationService.MatchPortrait([30,65,80]) == -1, "unrelated portrait");
        Check(AutomationService.ClassifyActions(["语音聊天","视频聊天"]) == AutomationService.ContactState.Existing, "existing friend");
        Check(AutomationService.ClassifyActions(["添加到通讯录","发消息"]) == AutomationService.ContactState.Unknown, "ambiguous action");
        Check(AutomationService.ClassifyActions(["添加到通讯录"]) == AutomationService.ContactState.CanAdd, "new contact");
        static AutomationService.Label Label(string text,int y) => new(text,40,y,100,20);
        var send = Label("发送",440);
        AutomationService.Label[] form = [Label("申请添加朋友",30),Label("甲",115),Label("设置备注",280),send];
        Check(AutomationService.ApplicationButton(form,"甲",500)==send, "verified application");
        Check(AutomationService.ApplicationButton(form,"乙",500)==null, "wrong recipient");
        Check(AutomationService.ApplicationButton(form.Skip(1),"甲",500)==null, "not an application");
        Check(AutomationService.ApplicationButton(form.Append(send),"甲",500)==null, "ambiguous send target");
        Console.WriteLine("Profile and application checks passed.");
    }

    static void CheckStartScreen(string path)
    {
        static AccessibleNode Node(string name, string role, string id = "") => new()
        {
            Name = name, Role = "ControlType." + role, ControlType = role, AutomationId = id,
            Element = null!, VisualPoint = new(1, 1)
        };
        var root = Node("微信", "Window");
        var chats = Node("会话", "List");
        chats.Children.AddRange([Node("测试群","ListItem"),Node("乙群","ListItem")]);
        root.Children.Add(chats);
        var members = Node("群成员", "List");
        members.Children.AddRange([Node("甲", "ListItem"), Node("乙", "ListItem"), Node("丙", "ListItem")]);
        root.Children.AddRange([Node("测试账号", "Text", "account_id"), Node("测试群", "Text", "chat_title"), members]);
        var snapshot = new TreeSnapshot([root], false);
        var window = new MainWindow(new RosterStore(path));
        window.DisplaySnapshot(snapshot);
        var list = (ListBox)window.FindName("Starts");
        var button = (Button)window.FindName("SaveStart");
        Check(list.Items.Count == 3 && list.SelectedIndex == -1 && !button.IsEnabled && !File.Exists(path), "no automatic start");
        var choices = (ListBox)window.FindName("Choices");
        choices.SelectAll();
        Children(window).OfType<Button>().Single(b => Equals(b.Content,"加入所选群"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var queued = ((ListBox)window.FindName("Plans")).Items.Cast<GroupTask>().ToList();
        Check(queued.Count == 2 && queued.All(p => p.Selected && p.Next == null), "queue two groups without choosing a start");
        window.DisplaySnapshot(snapshot);
        list.SelectedIndex = 1;
        Check(button.IsEnabled, "explicit start");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Close();
        var reopened = new MainWindow(new RosterStore(path));
        reopened.DisplaySnapshot(snapshot);
        var plan = (GroupTask)((ListBox)reopened.FindName("Plans")).SelectedItem;
        Check(plan.Next == 1 && plan.ResolveIndex(3) == 1, "start restored from screen");
        Check(((ListBox)reopened.FindName("Plans")).Items.Cast<GroupTask>().Single(p=>p.Chat=="乙群").Next == null,
            "other group still needs its own explicit start");
        Check(((ListBox)reopened.FindName("Starts")).SelectedIndex == -1, "no accidental overwrite");
        reopened.DisplaySnapshot(snapshot with { Truncated = true });
        Check(((ListBox)reopened.FindName("Starts")).Items.Count == 0, "discard stale positions");
        reopened.Close();
        Console.WriteLine("Start selection and restart passed.");
    }

    static void CheckPages()
    {
        var pages = new ListPages();
        pages.Append(new(0, ["甲", "乙", "丙"]));
        pages.Append(new(39, ["乙", "丙", "丁"]));
        pages.Append(new(100, ["丁", "戊", "己"]));
        Check(pages.Names.SequenceEqual(["甲", "乙", "丙", "丁", "戊", "己"]), "page overlap");
        var plan = new GroupTask { Account = "a", Chat = "g" };
        plan.SetStart(pages.Names, 3);
        plan.Advance();
        var target = pages.LocateIndex(plan.ResolveIndex(pages.Names.Count)!.Value);
        Check(target.Row == 1 && target.Page.Position == 100, "resume on later page");
        Check(!pages.Matches(new(100, ["丁", "戊", "其他人"])), "changed page");
        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("accepted unreliable pages");
        }
        Reject(() => pages.Append(new(100, ["己", "庚"])));
        var gap = new ListPages();
        gap.Append(new(0, ["甲", "乙", "乙"]));
        Reject(() => gap.Append(new(50, ["丁", "戊"])));
        Reject(() => gap.Append(new(50, ["乙", "乙", "丁"])));
        Reject(() => gap.Locate("乙"));
        Check(gap.LocateIndex(2).Row == 2, "duplicate name at third position");
        Reject(() => gap.LocateIndex(3));
        Console.WriteLine("Paged group navigation checks passed.");
    }

    static async Task CheckInterruptedRun(string path)
    {
        var store = new RosterStore(path);
        var a = new GroupTask { Account="test", Chat="甲群" };
        var b = new GroupTask { Account="test", Chat="乙群" };
        a.SetStart(["甲","乙","丙"],1);
        b.SetStart(["丁","戊"],0);
        List<Roster> groups = [new(){Title="A",Plan=a},new(){Title="B",Plan=b}];
        void Persist() => store.Save(groups);
        GroupTask Saved(int i) => new RosterStore(path).Load()[i].Plan!;
        Persist();
        var quota = new DailyQuota { Limit=10 };
        int attempts=0;
        Task Confirm()
        {
            attempts++;
            Check(Saved(0).Uncertain && Saved(0).Next == 1,"durable before request");
            return Task.CompletedTask;
        }
        try { await a.ProcessMember(1,quota,Confirm,()=>throw new IOException(),default); throw new Exception("unpersisted request"); }
        catch (IOException) {}
        Check(attempts==0 && !a.Uncertain && a.Next==1,"stop if checkpoint failed");
        await a.ProcessMember(1,quota,Confirm,Persist,default);
        Check(attempts==1 && Saved(0).Next==2 && !Saved(0).Uncertain,"confirmed before closing profile");
        await a.ProcessMember(2,quota,null,Persist,default);
        Check(Saved(0).Next==3 && Saved(1).Next==0 && attempts==1,"skip existing without sending");
        try
        {
            await b.ProcessMember(0,quota,()=>throw new OperationCanceledException(),Persist,default);
            throw new Exception("ignored interrupted request");
        }
        catch (OperationCanceledException) {}
        store = new RosterStore(path);
        groups = store.Load();
        b = groups[1].Plan!;
        Check(b.Next==0 && b.Uncertain && groups[0].Plan!.Next==3,"restart after uncertain send");
        try { await b.ProcessMember(0,quota,Confirm,Persist,default); throw new Exception("repeated request"); }
        catch (InvalidOperationException) {}
        try { b.SetStart(["丁","戊"],1); throw new Exception("discarded review"); }
        catch (InvalidOperationException) {}
        Check(attempts==1,"no duplicate attempt");
        b.Reconcile(true,quota);
        Persist();
        Check(Saved(1).Next==1 && !Saved(1).Uncertain,"manual review resumes next");
        try
        {
            await b.ProcessMember(1,quota,()=>Task.CompletedTask,()=>{
                if (!b.Uncertain) throw new IOException();
                Persist();
            },default);
            throw new Exception("ignored failed final save");
        }
        catch (IOException) {}
        Check(b.Next==1 && b.Uncertain && Saved(1).Uncertain && Saved(1).Next==1,"failed final save requires review");
        Console.WriteLine("Interrupted two-group request and restart checks passed.");
    }

    static void CheckProgress(string path)
    {
        var quota = new DailyQuota { Limit=10 };
        var legacy = new GroupTask { Account = "头像标识 test", Chat = "旧群" };
        legacy.SetStart(["旧昵称 · ABCDEF123456", "头像 · 123456ABCDEF"], 0);
        Check(legacy.ResolveIndex(2) == 0, "legacy preflight");
        var first = new GroupTask { Account = "test", Chat = "甲群" };
        var second = new GroupTask { Account = "test", Chat = "乙群" };
        List<string> names = ["一", "二", "三"];
        static void MustStop(GroupTask task, List<string> live)
        {
            try { task.ResolveIndex(live.Count); }
            catch (InvalidOperationException) { return; }
            throw new Exception("unexpected resume");
        }
        MustStop(first, names);
        var changed = new GroupTask { Chat="测试群", Account="头像标识 test" };
        changed.SetStart(["头像 · A","头像 · B","头像 · C"],1);
        List<string> updated = ["头像 · A","头像 · D","头像 · C"];
        Check(changed.ResolveIndex(updated.Count)==1,"changed portrait");
        changed.Uncertain=true;
        MustStop(changed,updated);
        var preview = new ListPages();
        preview.Append(new(null,names));
        Check(MainWindow.CheckPosition(first,preview)==null && first.Next==null && first.Order.Count==0,"preflight keeps start unset");
        first.SetStart(names, 1);
        Check(MainWindow.CheckPosition(first,preview)==1 && first.Next==1 && !first.Uncertain,"preflight does not advance");
        second.SetStart(names, 0);
        Check(first.ResolveIndex(names.Count) == 1, "manual start");
        first.Advance();
        second.Uncertain = true;
        new RosterStore(path).Save([new() { Title = "A", Plan = first }, new() { Title = "B", Plan = second }]);
        var restored = new RosterStore(path).Load();
        var a = restored[0].Plan!;
        var b = restored[1].Plan!;
        Check(a.ResolveIndex(names.Count) == 2 && b.Next == 0, "independent positions");
        foreach (List<string> live in new List<string>[] { ["新成员","一","二","三"], ["三","二","一"], ["同名","同名","同名"] })
        {
            var current = new ListPages();
            current.Append(new(null,live));
            Check(MainWindow.CheckPosition(a,current) == 2, "always use current third slot");
        }
        MustStop(a, ["新成员", "三"]);
        Check(MainWindow.RunQueue([a,b],true,a).SequenceEqual([a]),"single task only");
        MustStop(b, names);
        b.Reconcile(false,quota);
        Check(b.ResolveIndex(3) == 0, "retry unresolved member");
        b.Uncertain = true;
        b.Reconcile(true,quota);
        Check(b.ResolveIndex(3) == 1, "confirmed prior request");
        a.Uncertain = true;
        a.Reconcile(true,quota);
        Check(a.ResolveIndex(4) == null, "new arrivals excluded");
        b.SetStart(["同名", "同名"], 0);
        Check(b.ResolveIndex(2) == 0,"duplicate names");
        Check(a.ResolveIndex(3) == null, "end of batch");
        Console.WriteLine("Group progress checks passed.");
    }

    static IEnumerable<DependencyObject> Children(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var item in Children(child)) yield return item;
        }
    }
}
