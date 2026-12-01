using System.IO;
using ProcBeacon.App.Services;

namespace ProcBeacon.App.Tests;

public sealed class PortMonitorTests
{
    [Fact]
    public async Task RefreshCoalescesRequestsSerializesScansAndDiscardsOldResults()
    {
        var scanner = new ControlledScanner(honorCancellation: false);
        var monitor = new PortMonitor(scanner, TimeSpan.FromHours(1));
        var updates = new Updates(monitor);
        monitor.Start();
        monitor.Start();
        var first = await scanner.NextAsync();
        monitor.Refresh(); monitor.Refresh(); monitor.Refresh();
        await first.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, scanner.Count);
        first.Result.SetResult(Samples.Snapshot(1000));
        var second = await scanner.NextAsync();
        Assert.DoesNotContain(updates.All, u => u.Snapshot is not null);
        second.Result.SetResult(Samples.Snapshot(2000));
        var published = await updates.NextAsync(MonitorState.Complete);
        Assert.Equal(2000, Assert.Single(published.Snapshot!.Entries).Endpoint.LocalPort);
        Assert.Equal(monitor.Generation, published.Generation);
        Assert.Equal(1, scanner.MaxActive);
        await monitor.StopAsync();
        Assert.Equal(2, scanner.Count);
    }

    [Fact]
    public async Task PauseCancelsAndSuppressesLateResultUntilAnExplicitResume()
    {
        var scanner = new ControlledScanner(honorCancellation: false);
        var monitor = new PortMonitor(scanner, TimeSpan.FromHours(1));
        var updates = new Updates(monitor);
        monitor.Start();
        var first = await scanner.NextAsync();
        monitor.Pause();
        await first.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await updates.NextAsync(MonitorState.Paused);
        first.Result.SetResult(Samples.Snapshot(1000));
        monitor.Refresh();
        var resumed = await scanner.NextAsync();
        resumed.Result.SetResult(Samples.Snapshot(3000));
        var published = await updates.NextAsync(MonitorState.Complete);
        Assert.Equal(3000, published.Snapshot!.Entries[0].Endpoint.LocalPort);
        Assert.DoesNotContain(updates.All, u => u.Snapshot?.Entries[0].Endpoint.LocalPort == 1000);
        await monitor.StopAsync();
    }

    [Fact]
    public async Task StopWaitsForAnIgnoringCollectorAndPublishesNoLateSnapshot()
    {
        var scanner = new ControlledScanner(honorCancellation: false);
        var monitor = new PortMonitor(scanner, TimeSpan.FromHours(1));
        var updates = new Updates(monitor);
        monitor.Start();
        var call = await scanner.NextAsync();
        Task stopped = monitor.StopAsync();
        await call.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(stopped.IsCompleted);
        call.Result.SetResult(Samples.Snapshot());
        await stopped.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain(updates.All, u => u.Snapshot is not null);
        Assert.Equal(MonitorState.Stopped, updates.All.Last().State);
        await monitor.StopAsync();
        monitor.Start();
        var restarted = await scanner.NextAsync();
        restarted.Result.SetResult(Samples.Snapshot());
        await updates.NextAsync(MonitorState.Complete);
        await monitor.StopAsync();
        Assert.Equal(1, scanner.MaxActive);
    }

    [Fact]
    public async Task CollectorFailureIsReportedAndTheNextRefreshCanRecover()
    {
        var scanner = new ControlledScanner();
        var monitor = new PortMonitor(scanner, TimeSpan.FromHours(1));
        var updates = new Updates(monitor);
        monitor.Start();
        var call = await scanner.NextAsync();
        call.Result.SetException(new IOException("native collection failed"));
        var error = await updates.NextAsync(MonitorState.Error);
        Assert.Equal("native collection failed", error.Error);
        monitor.Refresh();
        var retry = await scanner.NextAsync();
        retry.Result.SetResult(Samples.Snapshot());
        await updates.NextAsync(MonitorState.Complete);
        await monitor.StopAsync();
    }

    [Fact]
    public async Task AutomaticPollingWaitsForCompletionAndStopCancelsTheActiveScan()
    {
        var scanner = new ControlledScanner();
        var monitor = new PortMonitor(scanner, TimeSpan.FromMilliseconds(20));
        monitor.Start();
        var first = await scanner.NextAsync();
        await Task.Delay(65);
        Assert.Equal(1, scanner.Count);
        first.Result.SetResult(Samples.Snapshot());
        var next = await scanner.NextAsync();
        await monitor.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(next.Cancelled.Task.IsCompleted);
        Assert.Equal(2, scanner.Count);
        Assert.Equal(1, scanner.MaxActive);
    }
}
