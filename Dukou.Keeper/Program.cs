namespace Dukou.Keeping;

static class Program
{
    /// <summary>
    /// change：规则刚被动过。任务设成同时只跑一个，跑的时候再来的通知会丢，所以补完等一秒再核对，直到没有要补的才退出。
    /// 别的程序不停地删也最多跟它较劲十来秒，剩下的交给每分钟那次。
    /// </summary>
    static int Main(string[] args)
    {
        try
        {
            var store = WatchStore.Open();
            if (store == null) return Codes.NoList;
            int Check() => Keeper.Run(Firewall.Policy(), Firewall.NewRule, store, DateTime.UtcNow);
            Check();
            if (args.FirstOrDefault() == "change")
                for (int i = 0; i < 10; i++) { Thread.Sleep(1000); if (Check() <= 0) break; }
            return Codes.Done;
        }
        catch (TimeoutException) { return Codes.Busy; }
        catch { return Codes.Error; }
    }
}
