using AIDock.Core;

namespace AIDock.Core.Tests;

public sealed class UsageMonitorTests
{
    [Fact]
    public void Paused_monitor_reads_nothing_until_resumed()
    {
        var provider = new CountingProvider();
        using var updated = new ManualResetEventSlim();
        using var monitor = new UsageMonitor([provider], _ => true, "none") { Paused = true };
        monitor.Updated += _ => updated.Set();

        monitor.Start();
        Assert.False(updated.Wait(500));
        Assert.Equal(0, provider.Reads);

        monitor.Paused = false;
        monitor.Refresh();
        Assert.True(updated.Wait(TimeSpan.FromSeconds(8)));
    }

    private sealed class CountingProvider : IUsageProvider
    {
        public int Reads;
        public string Id => "test";
        public string Name => "Test";
        public string DataDirectory => "none";
        public bool IsDetected => true;

        public UsageSnapshot Read(DateTimeOffset now)
        {
            Interlocked.Increment(ref Reads);
            return new UsageSnapshot(default, [], null);
        }
    }
}
