using System.Text.Json.Serialization;

namespace WManage;

public sealed class GroupTask
{
    public required string Chat { get; init; }
    public required string Account { get; init; }
    public bool Selected { get; set; } = true;
    public List<string> Order { get; set; } = [];
    public int? Next { get; set; }
    public bool Uncertain { get; set; }
    public DateOnly? ReservedOn { get; set; }
    [JsonIgnore] public string Progress => Next is not int index ? "请设置起点" :
        index == Order.Count ? "本批已完成" :
        $"{(Uncertain ? "需核对" : "下一位")} · {index + 1}/{Order.Count}";

    public void SetStart(List<string> names, int index)
    {
        if (Uncertain) throw new InvalidOperationException("请先核对上次申请结果");
        if (index < 0 || index >= names.Count) throw new InvalidOperationException("请在成员列表中选择起始成员");
        Order = [.. names];
        Next = index;
        Uncertain = false;
    }

    public int? ResolveIndex(int liveCount)
    {
        if (Next is not int index) throw new InvalidOperationException($"请先设置「{Chat}」的起始位置");
        if (Uncertain) throw new InvalidOperationException($"请核对「{Chat}」上一次申请结果");
        if (index == Order.Count) return null;
        if (index < 0 || index > Order.Count || index >= liveCount)
            throw new InvalidOperationException($"「{Chat}」当前只有 {liveCount} 位成员，无法定位第 {index+1} 位，进度已保留");
        return index;
    }

    public void Reconcile(bool sent, DailyQuota quota)
    {
        if (!Uncertain || Next is not int index || index >= Order.Count)
            throw new InvalidOperationException("没有待核对的申请");
        if (sent) Advance();
        else
        {
            quota.Release(ReservedOn);
            ReservedOn = null;
            Uncertain = false;
        }
    }

    // A confirmed result must survive even if the profile cannot be dismissed.
    // A missing confirmation leaves the previously persisted review flag intact.
    internal async Task ProcessMember(int expected, DailyQuota quota, Func<Task>? requestAndVerify,
        Action checkpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ResolveIndex(Order.Count) != expected) throw new InvalidOperationException("待处理序号已变化");
        var original = Next;
        if (requestAndVerify != null)
        {
            var previous = (quota.Day,quota.Used);
            var day = DailyQuota.Today;
            quota.Reserve(day);
            ReservedOn = day;
            Uncertain = true;
            try { checkpoint(); }
            catch
            {
                (quota.Day,quota.Used) = previous;
                ReservedOn = null;
                Uncertain = false;
                throw;
            }
            await requestAndVerify();
        }
        var reserved = ReservedOn;
        Advance();
        try { checkpoint(); }
        catch
        {
            Next = original;
            ReservedOn = reserved;
            Uncertain = requestAndVerify != null;
            throw;
        }
    }

    public void Advance()
    {
        if (Next is not int index || index >= Order.Count) throw new InvalidOperationException("没有可推进的成员");
        Next = index + 1;
        ReservedOn = null;
        Uncertain = false;
    }
}
