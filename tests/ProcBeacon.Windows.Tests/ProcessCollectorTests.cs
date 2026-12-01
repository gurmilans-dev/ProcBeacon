using System.ComponentModel;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;

namespace ProcBeacon.Windows.Tests;

public sealed class ProcessCollectorTests
{
    [Fact]
    public async Task ControlledProcessHasRealPathMemoryAndCreationTime()
    {
        await using var child = await ControlledProcess.StartAsync();
        var result = await new WindowsProcessCollector().CollectAsync(child.Info.ProcessId);
        Assert.True(result.IsComplete, string.Join("; ", result.Issues));
        var process = Assert.Single(result.Items);
        Assert.Equal(child.Process.Id, process.ProcessId);
        Assert.Equal("dotnet", process.Name);
        Assert.False(string.IsNullOrWhiteSpace(process.ExecutablePath));
        Assert.True(File.Exists(process.ExecutablePath));
        Assert.True(process.WorkingSetBytes > 0);
        Assert.NotNull(process.CreatedAt);
        Assert.NotNull(process.TotalProcessorTime);
        Assert.True(process.CpuTimestamp > 0);
        Assert.InRange(Math.Abs((process.CreatedAt.Value -
            new DateTimeOffset(child.Process.StartTime.ToUniversalTime())).TotalSeconds), 0, 1);
    }

    [Fact]
    public async Task RepeatedRealSamplesKeepIdentityAndAdvanceTheMonotonicTimestamp()
    {
        await using var child = await ControlledProcess.StartAsync();
        var collector = new WindowsProcessCollector();
        var first = Assert.Single((await collector.CollectAsync(child.Info.ProcessId)).Items);
        var second = Assert.Single((await collector.CollectAsync(child.Info.ProcessId)).Items);
        Assert.Equal(first.Identity, second.Identity);
        Assert.True(second.CpuTimestamp > first.CpuTimestamp);
        Assert.True(second.TotalProcessorTime >= first.TotalProcessorTime);
        Assert.Equal(first.ExecutablePath, second.ExecutablePath);
    }

    [Fact]
    public async Task ExitedProcessIsReportedWithoutThrowing()
    {
        await using var child = await ControlledProcess.StartAsync();
        int pid = child.Info.ProcessId;
        await child.StopAsync();
        var result = await new WindowsProcessCollector().CollectAsync(pid);
        Assert.Empty(result.Items);
        Assert.Contains(result.Issues, i => i.ProcessId == pid && i.Kind == CollectionIssueKind.ProcessUnavailable);
    }

    [Fact]
    public async Task CollectionSurvivesProcessExitWhileCollecting()
    {
        await using var child = await ControlledProcess.StartAsync();
        var collector = new WindowsProcessCollector();
        Task<CollectionResult<ProcessSnapshot>>[] reads = Enumerable.Range(0, 16)
            .Select(_ => collector.CollectAsync(child.Info.ProcessId)).ToArray();
        await child.StopAsync();
        var results = await Task.WhenAll(reads);
        // Depending on scheduling, a read can legitimately complete before or after exit.
        foreach (var result in results)
        {
            Assert.All(result.Items, p => Assert.Equal(child.Info.ProcessId, p.ProcessId));
            Assert.True(result.Items.Count > 0 || result.Issues.Any(i =>
                i.Kind == CollectionIssueKind.ProcessUnavailable));
        }
    }

    [Fact]
    public async Task FullCollectionKeepsAccessibleProcessesDespiteUnavailableFields()
    {
        var result = await new WindowsProcessCollector().CollectAsync();
        Assert.Contains(result.Items, p => p.ProcessId == Environment.ProcessId && p.ExecutablePath is not null);
        Assert.All(result.Items, p => Assert.True(p.ProcessId >= 0));
        // Protected processes depend on the host/token; deterministic denial coverage is below.
    }

    [Theory]
    [InlineData(5, CollectionIssueKind.AccessDenied)]
    [InlineData(87, CollectionIssueKind.ProcessUnavailable)]
    [InlineData(6, CollectionIssueKind.ProcessUnavailable)]
    [InlineData(299, CollectionIssueKind.NativeError)]
    public void AFailedFieldBecomesNullWithAnExplicitIssueAndOtherReadsContinue(int error, CollectionIssueKind kind)
    {
        List<CollectionIssue> issues = [];
        string? path = ProcessReadGuard.Read<string?>(() => throw new Win32Exception(error), null,
            issues, 42, "Process.ExecutablePath");
        long? memory = ProcessReadGuard.Read<long?>(() => 123456, null, issues, 42, "Process.WorkingSetBytes");
        Assert.Null(path);
        Assert.Equal(123456, memory);
        var issue = Assert.Single(issues);
        Assert.Equal(kind, issue.Kind);
        Assert.Equal(error, issue.NativeErrorCode);
        Assert.Equal(42, issue.ProcessId);
    }

    [Fact]
    public void ExitBetweenEnumerationAndPropertyReadIsHandledDeterministically()
    {
        List<CollectionIssue> issues = [];
        var value = ProcessReadGuard.Read<string?>(() => throw new InvalidOperationException("Process exited"),
            null, issues, 42, "Process.Name");
        Assert.Null(value);
        Assert.Equal(CollectionIssueKind.ProcessUnavailable, Assert.Single(issues).Kind);
    }

    [Fact]
    public void IdleCannotBeOpenedButIsNotAnExitedProcess()
    {
        var issue = ProcessReadGuard.ToIssue(new Win32Exception(87), 0, "Process.ExecutablePath");
        Assert.Equal(CollectionIssueKind.InformationUnavailable, issue.Kind);
        Assert.Equal(87, issue.NativeErrorCode);
        Assert.Equal(0, issue.ProcessId);
    }

    [Fact]
    public async Task ProcessCollectionHonorsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WindowsProcessCollector().CollectAsync(cancellationToken: cancellation.Token));
    }
}
