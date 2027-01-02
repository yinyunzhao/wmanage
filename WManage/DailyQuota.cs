namespace WManage;

public sealed class DailyQuota
{
    public int Limit { get; set; }
    public DateOnly Day { get; set; }
    public int Used { get; set; }

    internal static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    internal int Count(DateOnly day) => day > Day ? 0 : Used;
    internal int Remaining(DateOnly day) => Math.Max(0, Limit - Count(day));

    internal void Reserve(DateOnly day)
    {
        if (day < Day) throw new InvalidOperationException("系统日期早于上次申请日期，请检查电脑时间");
        if (Remaining(day) == 0) throw new InvalidOperationException("今日申请额度不足");
        Used = Count(day) + 1;
        Day = day;
    }

    internal void Release(DateOnly? day)
    {
        if (day == Day && Used > 0) Used--;
    }
}
