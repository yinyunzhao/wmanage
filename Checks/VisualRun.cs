using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WManage;
using Card = WManage.AutomationService.ContactCard;
using State = WManage.AutomationService.ContactState;

static partial class Program
{
    // Paint in memory only. No desktop window, mouse input, or network.
    static BitmapSource ApplicationFrame(string nickname, string action="发送", bool duplicate=false)
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 400, 500));
            void Caption(string label, int x, int y, Brush color)
            {
                var text = new FormattedText(label, CultureInfo.GetCultureInfo("zh-CN"),
                    FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 18, color, 1);
                drawing.DrawText(text,new Point(x,y));
            }
            Caption("申请添加朋友",130,20,Brushes.Black);
            Caption(nickname,55,105,Brushes.Black);
            Caption("设置备注",55,215,Brushes.Black);
            drawing.DrawRectangle(Brushes.SeaGreen,null,new Rect(145,420,110,44));
            if (action.Length > 0) Caption(action,182,430,Brushes.White);
            if (duplicate)
            {
                drawing.DrawRectangle(Brushes.SeaGreen,null,new Rect(270,420,110,44));
                Caption("发送",307,430,Brushes.White);
            }
        }
        var bitmap = new RenderTargetBitmap(400,500,96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    static void CheckVisualRun(string path)
    {
        foreach (var scale in new[] { 1.0, 106.0/96, 1.5 })
        foreach (var tab in new[] { 0, 102, 146 })
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White,null,new Rect(0,0,90,260));
                dc.DrawEllipse(Brushes.SeaGreen,null,new Point(28*scale,tab*scale),8*scale,7*scale);
            }
            var frameTab = new RenderTargetBitmap(90,260,96,96,PixelFormats.Pbgra32);
            frameTab.Render(visual);
            Check(AutomationService.ContactsSelected(frameTab,scale)==(tab==146),"contacts selection at different DPI");
        }
        var frame = ApplicationFrame("测试用户");
        var crop = new CroppedBitmap(frame,new Int32Rect(52,104,79,26));
        crop.Freeze();
        Check(Task.Run(()=>LocalText.Read(crop)).GetAwaiter().GetResult()=="测试用户","local nickname recognition");
        var other = ApplicationFrame("其他用户");
        foreach(var invalid in new[]{ ApplicationFrame("测试用户","取消"), ApplicationFrame("测试用户",""),
            ApplicationFrame("测试用户",duplicate:true) })
            Check(Task.Run(()=>AutomationService.ReadApplication(invalid,"测试用户")).GetAwaiter().GetResult()==null,
                "reject cancel, empty or duplicate application controls");
        var store = new RosterStore(path);
        var plan = new GroupTask { Account = "test", Chat = "离线测试群" };
        plan.SetStart(["起点前","旧头像","旧头像","旧头像","旧头像"],1);
        var roster = new Roster { Title="测试", Plan=plan };
        void Persist() => store.Save([roster]);
        Persist();
        var quota = new DailyQuota { Limit = 10 };
        int requests = 0;
        var popup = new WeChatWindow(0,0,"模拟资料卡",false);
        Card Profile(string member, State state) => new(popup,member,"测试用户",state,null);
        void Run(Card initial, Card? result, BitmapSource? form, int staleReads = 0)
        {
            var current = initial;
            MainWindow.ProcessVisualContact(plan,plan.Next!.Value,initial.Member,quota,
                () => Task.FromResult(current != initial && staleReads-- > 0 ? initial : current),
                async card =>
                {
                    var pending = new RosterStore(path).Load().Single().Plan!;
                    Check(pending.Uncertain && pending.Next == plan.Next, "not durable before simulated application");
                    if (form != null)
                    {
                        var button = await Task.Run(() => AutomationService.ReadApplication(form,card.Nickname));
                        if (button == null) throw new InvalidOperationException("recipient or button mismatch");
                        Check(new Rect(145,420,110,44).Contains(button.X+button.Width/2,button.Y+button.Height/2),
                            "send target outside painted button");
                    }
                    requests++;
                    current = result!;
                },Persist,default).GetAwaiter().GetResult();
        }
        Run(Profile("已有好友",State.Existing),null,null);
        Check(plan.Next==2 && requests==0,"skip existing");
        Run(Profile("申请对象",State.CanAdd),Profile("申请对象",State.Requested),frame,staleReads: 2);
        Check(plan.Next==3 && requests==1,"confirmed simulated request");
        store = new RosterStore(path);
        roster = store.Load().Single();
        plan = roster.Plan!;
        Run(Profile("已申请",State.Requested),null,null);
        Check(plan.Next==4 && requests==1,"restart at requested profile");
        var last = Profile("结果未知",State.CanAdd);
        try { Run(last,last,other); throw new Exception("accepted unrelated recipient"); }
        catch (InvalidOperationException ex) when (ex.Message=="recipient or button mismatch") {}
        Check(plan.Uncertain && requests==1,"no simulated send on wrong recipient");
        plan.Reconcile(false,quota);
        Persist();
        try { Run(last,Profile("其他成员",State.Existing),frame); throw new Exception("accepted other card"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("申请结果不明确")) {}
        var saved = new RosterStore(path).Load().Single().Plan!;
        Check(saved.Uncertain && saved.Next==4 && requests==2,"persist pending on mismatched result");
        plan.Reconcile(false,quota);
        Persist();
        try { Run(last,last,null); throw new Exception("accepted stale card"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("申请结果不明确")) {}
        saved = new RosterStore(path).Load().Single().Plan!;
        Check(saved.Uncertain && saved.Next==4 && requests==3,"no second click on stale result");
        Console.WriteLine("Rendered application, recipient, result and resume checks passed.");
    }
}
