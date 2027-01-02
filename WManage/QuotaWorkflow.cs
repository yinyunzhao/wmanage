using System.Globalization;
using System.Windows;
using System.Windows.Threading;

namespace WManage;

public partial class MainWindow
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    private DateTime? _scheduled;
    private GroupTask[] _scheduledTasks = [];
    private WeChatWindow? _scheduledWindow;

    private DailyQuota Quota
    {
        get
        {
            var quotas = _groups[0].Quotas;
            if (!quotas.TryGetValue(Account,out var value)) quotas[Account] = value = new();
            return value;
        }
    }

    private void RefreshQuota(bool load = false)
    {
        if (Account.Length == 0)
        {
            QuotaStatus.Text = "请选择账号";
            DailyLimit.Clear();
            return;
        }
        var quota = Quota;
        if (load) DailyLimit.Text = quota.Limit.ToString();
        var day = DailyQuota.Today;
        QuotaStatus.Text = $"今日已用 {quota.Count(day)} 次  ·  剩余 {quota.Remaining(day)} 次";
    }

    private void SaveQuota(object sender, RoutedEventArgs e)
    {
        if (Account.Length == 0) { StatusText.Text = "请先选择微信账号。"; return; }
        if (!int.TryParse(DailyLimit.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int limit))
        {
            StatusText.Text = "每日限额请输入非负整数，0 表示暂停发送。";
            return;
        }
        var quota = Quota;
        var previous = quota.Limit;
        quota.Limit = limit;
        if (!Save()) { quota.Limit = previous; RefreshQuota(true); return; }
        if (limit == 0) CancelSchedule();
        RefreshQuota(true);
        StatusText.Text = limit == 0 ? "已暂停本账号发送。" : $"已保存每日限额 {limit} 次，按本机日期统计。";
    }

    private void CheckLimitSaved()
    {
        if (Account.Length == 0 || DailyLimit.Text.Trim() != Quota.Limit.ToString())
            throw new InvalidOperationException("请先保存修改后的每日限额");
        if (Quota.Limit == 0) throw new InvalidOperationException("请先设置并保存大于 0 的每日限额");
    }

    internal static DateTime NextRun(DateTime now, TimeOnly time)
    {
        var today = now.Date + time.ToTimeSpan();
        return today > now ? today : today.AddDays(1);
    }

    private void CancelSchedule()
    {
        _scheduled = null;
        _scheduledTasks = [];
        _scheduledWindow = null;
        ScheduleButton.Content = "启用定时发送";
        RunTime.IsEnabled = true;
        ScheduleStatus.Text = "定时未启用。关闭助手会取消定时。";
    }

    private void ToggleSchedule(object sender, RoutedEventArgs e)
    {
        if (_scheduled != null) { CancelSchedule(); StatusText.Text = "已取消定时发送。"; return; }
        try
        {
            CheckLimitSaved();
            if (!TimeOnly.TryParseExact(RunTime.Text.Trim(),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                throw new InvalidOperationException("运行时间请填写 24 小时制，例如 09:30");
            var queue = RunQueue(Tasks,false,null);
            if (queue.All(t=>t.Next==t.Order.Count)) throw new InvalidOperationException("所选群均已完成");
            var window = Target;
            PersistProgress();
            _scheduledTasks = queue.ToArray();
            _scheduledWindow = window;
            _scheduled = NextRun(DateTime.Now,time);
            ScheduleButton.Content = "取消定时发送";
            RunTime.IsEnabled = false;
            ScheduleStatus.Text = $"下次 {_scheduled:MM-dd HH:mm} · {queue.Count} 个群。请保持助手开启、微信登录和桌面解锁。";
            StatusText.Text = "定时已启用。更换账号、改选群、修改起点或关闭助手会取消定时。";
        }
        catch (InvalidOperationException ex) { StatusText.Text = ex.Message; }
    }

    private async void ClockTick(object? sender, EventArgs e)
    {
        if (_busy || _pending is { IsCompleted:false }) return;
        RefreshQuota();
        if (_scheduled is not DateTime due || DateTime.Now < due) return;
        _scheduled = due.AddDays(1);
        if (DateTime.Now - due > TimeSpan.FromMinutes(1) ||
            !Equals(WindowSelector.SelectedItem,_scheduledWindow) ||
            !_scheduledTasks.SequenceEqual(Tasks.Where(t=>t.Selected)) ||
            _scheduledTasks.Any(t=>t.Uncertain) || _scheduledTasks.All(t=>t.Next==t.Order.Count) ||
            DailyLimit.Text.Trim() != Quota.Limit.ToString())
        {
            CancelSchedule();
            StatusText.Text = "已错过运行时间、任务变化或需要核对，定时已取消。";
            return;
        }
        ScheduleStatus.Text = $"下次 {_scheduled:MM-dd HH:mm} · {_scheduledTasks.Length} 个群。关闭助手会取消定时。";
        await WithStop(token => ExecuteTasks(false,token));
        if (_scheduledTasks.All(t=>t.Next==t.Order.Count) || _scheduledTasks.Any(t=>t.Uncertain)) CancelSchedule();
    }
}
