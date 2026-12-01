using System.Diagnostics;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class ProcessCpuSamplerTests
{
    internal static ProcessSnapshot Sample(int pid = 42, double cpu = 1, double seconds = 1, int created = 0) =>
        new(pid, "worker", null, 1024, DateTimeOffset.UnixEpoch.AddSeconds(created))
        { TotalProcessorTime = TimeSpan.FromSeconds(cpu), CpuTimestamp = (long)(seconds * Stopwatch.Frequency) };

    [Fact]
    public void FirstSampleHasNoValueThenCpuIsNormalizedToTheWholeMachine()
    {
        var sampler = new ProcessCpuSampler(4);
        Assert.Null(Assert.Single(sampler.Sample([Sample()], default)).Cpu.Percent);
        var cpu = Assert.Single(sampler.Sample([Sample(cpu: 3, seconds: 3)], default)).Cpu;
        Assert.Equal(25d, cpu.Percent);
        Assert.Contains("4 processori", cpu.Description);
        Assert.Equal(0d, Assert.Single(sampler.Sample([Sample(cpu: 3, seconds: 4)], default)).Cpu.Percent);
    }

    [Fact]
    public void NewExitedAndReusedPidsNeverInheritAnOldBaseline()
    {
        var sampler = new ProcessCpuSampler(2);
        sampler.Sample([Sample()], default);
        Assert.Null(Assert.Single(sampler.Sample([Sample(created: 1, seconds: 2)], default)).Cpu.Percent);
        sampler.Sample([], default);
        Assert.Null(Assert.Single(sampler.Sample([Sample(created: 1, seconds: 3)], default)).Cpu.Percent);
        Assert.Null(Assert.Single(sampler.Sample([Sample(pid: 43, seconds: 4)], default)).Cpu.Percent);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(-1, 2)]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(2, 1.01)]
    [InlineData(2, 100)]
    [InlineData(100, 2)]
    public void InvalidCounterOrIntervalIsExplicitlyUnavailable(double cpu, double seconds)
    {
        var sampler = new ProcessCpuSampler(1);
        sampler.Sample([Sample()], default);
        var usage = Assert.Single(sampler.Sample([Sample(cpu: cpu, seconds: seconds)], default)).Cpu;
        Assert.Null(usage.Percent);
        Assert.DoesNotContain("Primo campione", usage.Description);
    }

    [Fact]
    public void MissingIdentityOrCounterDoesNotBecomeZeroAndDropsTheBaseline()
    {
        var sampler = new ProcessCpuSampler(1);
        sampler.Sample([Sample()], default);
        Assert.Null(Assert.Single(sampler.Sample([Sample() with { CreatedAt = null }], default)).Cpu.Percent);
        Assert.Null(Assert.Single(sampler.Sample([Sample(seconds: 2) with { TotalProcessorTime = null }], default)).Cpu.Percent);
        Assert.Contains("Primo campione", Assert.Single(sampler.Sample([Sample(seconds: 3)], default)).Cpu.Description);
    }

    [Fact]
    public void CancellationDoesNotCommitNewBaselines()
    {
        var sampler = new ProcessCpuSampler(1);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => sampler.Sample([Sample()], cancel.Token));
        Assert.Contains("Primo campione", Assert.Single(sampler.Sample([Sample(seconds: 2)], default)).Cpu.Description);
    }
}
