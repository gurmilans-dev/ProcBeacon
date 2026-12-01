using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;

namespace ProcBeacon.App.Tests;

public sealed class RealPerformanceIntegrationTests
{
    [Fact]
    public async Task SharedMonitorPublishesRealMetricFramesAndPauseResumeKeepsSingleLifecycle()
    {
        using var performance = new WindowsSystemPerformanceCollector();
        var service = new PortScanService(new WindowsPortCollector(), new WindowsProcessCollector(), performance);
        var monitor = new PortMonitor(service, TimeSpan.FromMilliseconds(1100));
        var updates = new Updates(monitor);
        try
        {
            monitor.Start();
            var first = await NextFrame();
            Assert.Null(first.Cpu.Value);
            var second = await NextFrame();
            Assert.Equal(MetricStatus.Available, second.Cpu.Status);
            Assert.InRange(second.Cpu.Value!.Value, 0, 100);
            Assert.True(second.Sample.Memory.TotalBytes > 0);
            Assert.NotEmpty(second.Disks);
            Assert.Contains(second.Network, row => row.ReceiveBytesPerSecond.Status == MetricStatus.Available);
            monitor.Pause();
            await updates.NextAsync(MonitorState.Paused);
            monitor.Refresh();
            var resumed = await NextFrame();
            Assert.True(resumed.Sample.Timestamp > second.Sample.Timestamp);
        }
        finally { await monitor.StopAsync(); }

        async Task<Models.PerformanceFrame> NextFrame()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!timeout.IsCancellationRequested)
            {
                var update = updates.All.FirstOrDefault(update => update.Snapshot?.Performance is not null);
                if (update?.Snapshot?.Performance is { } frame)
                {
                    // Consume the concurrent queue once, retaining no event subscriber or background poller.
                    while (updates.All.TryDequeue(out var item)) if (ReferenceEquals(item, update)) break;
                    return frame;
                }
                await Task.Delay(10, timeout.Token);
            }
            throw new TimeoutException();
        }
    }
}
