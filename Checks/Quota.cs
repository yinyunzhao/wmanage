using WManage;
using System.IO;
using System.Windows;
using System.Windows.Controls;

static partial class Program
{
    static async Task CheckQuota(string path)
    {
        var pixels = new byte[120*510];
        new Random(412).NextBytes(pixels);
        var next = new byte[pixels.Length];
        Array.Copy(pixels,120*119,next,0,120*(510-119));
        Array.Fill(next,(byte)210,120*59,120*45);
        Check(AutomationService.ChatShift(pixels,next,120,115)==119,"chat alignment after hover");
        Check(AutomationService.ChatShift(pixels,pixels,120,115)==0,"chat list bottom");
        var store = new RosterStore(path);
        var a = new GroupTask { Account="a", Chat="甲群" };
        var b = new GroupTask { Account="a", Chat="乙群" };
        a.SetStart(["一","二","三"],0);
        b.SetStart(["四","五"],0);
        List<Roster> groups = [new(){Title="A",Plan=a},new(){Title="B",Plan=b}];
        var quota = new DailyQuota { Limit=2 };
        groups[0].Quotas["a"] = quota;
        int calls = 0;
        void Save() => store.Save(groups);
        Task Request()
        {
            var state = new RosterStore(path).Load();
            Check(state[0].Quotas["a"].Used==++calls && state.Any(g=>g.Plan!.Uncertain),"reserved before send");
            return Task.CompletedTask;
        }
        try { await a.ProcessMember(0,quota,Request,()=>throw new IOException(),default); }
        catch (IOException) {}
        Check(quota.Used==0 && !a.Uncertain && calls==0,"failed checkpoint rolls back quota");
        await a.ProcessMember(0,quota,null,Save,default);
        Check(quota.Used==0 && a.Next==1,"no charge for skip");
        await a.ProcessMember(1,quota,Request,Save,default);
        await b.ProcessMember(0,quota,Request,Save,default);
        store = new RosterStore(path);
        groups = store.Load();
        quota = groups[0].Quotas["a"];
        a = groups[0].Plan!;
        b = groups[1].Plan!;
        var day = DailyQuota.Today;
        Check(quota.Limit==2 && quota.Remaining(day)==0 && a.Next==2 && b.Next==1,"quota across groups and restart");
        try { await b.ProcessMember(1,quota,Request,Save,default); throw new Exception("over limit"); }
        catch (InvalidOperationException e) when (e.Message.Contains("额度不足")) {}
        Check(calls==2 && b.Next==1 && !b.Uncertain,"no click after cap");
        quota.Limit=3;
        try { await b.ProcessMember(1,quota,()=>throw new OperationCanceledException(),Save,default); }
        catch(OperationCanceledException) {}
        Check(quota.Used==3 && b.ReservedOn==day,"unknown send holds quota");
        b.Reconcile(false,quota);
        Check(quota.Used==2 && !b.Uncertain,"unsent review returns quota");
        Save();
        var tomorrow = day.AddDays(1);
        Check(quota.Remaining(tomorrow)==3,"local date rollover");
        quota.Reserve(tomorrow);
        quota.Release(day);
        Check(quota.Used==1,"old pending review cannot refund new day");
        var at = new DateTime(2027,1,1,9,0,0);
        Check(MainWindow.NextRun(at.AddMinutes(-1),new(9,0))==at &&
              MainWindow.NextRun(at,new(9,0))==at.AddDays(1),"schedule once per local day");

        var screen = new MainWindow(new RosterStore(path));
        T Find<T>(string id) where T : FrameworkElement => (T)screen.FindName(id);
        screen.Measure(new Size(1200,760));
        screen.Arrange(new Rect(0,0,1200,760));
        Find<TextBox>("AccountKey").Text="a";
        Check(Find<TextBox>("DailyLimit").Text=="3" && Find<TextBlock>("QuotaStatus").Text.Contains("剩余 1"),"restored settings");
        Find<TextBox>("AccountKey").Text="b";
        Check(Find<TextBox>("DailyLimit").Text=="0","new account paused");
        Find<TextBox>("DailyLimit").Text="5";
        Children(screen).OfType<Button>().Single(btn=>Equals(btn.Content,"保存限额")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var saved = new RosterStore(path).Load()[0].Quotas;
        Check(saved["a"].Used==2 && saved["b"].Limit==5,"independent limits");
        screen.Close();
        Console.WriteLine("Daily limits, recovery, separate accounts and scheduling passed.");
    }
}
