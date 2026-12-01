using System.Runtime.InteropServices;
using System.Text.Json;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Tests;

public sealed class SystemPerformanceCollectorTests
{
    [Fact]
    public void NativeLayoutsMatchWindowsX64CounterAndMemoryContracts()
    {
        Assert.Equal(64, Marshal.SizeOf<PerformanceNative.MemoryStatus>());
        Assert.Equal(16, Marshal.SizeOf<PerformanceNative.FormattedValue>());
        Assert.Equal(8, Marshal.OffsetOf<PerformanceNative.FormattedValue>(nameof(PerformanceNative.FormattedValue.Value)).ToInt32());
        Assert.Equal(24, Marshal.SizeOf<PerformanceNative.FormattedItem>());
        Assert.Equal(40, Marshal.OffsetOf<PerformanceNative.CounterInfoPrefix>(nameof(PerformanceNative.CounterInfoPrefix.FullPath)).ToInt32());
    }

    [Theory]
    [InlineData(0u, 0d, false, MetricStatus.Available)]
    [InlineData(1u, 12345678d, false, MetricStatus.Available)]
    [InlineData(0u, 101d, true, MetricStatus.Error)]
    [InlineData(0u, -1d, false, MetricStatus.Error)]
    [InlineData(0xC0000BB8u, 0d, false, MetricStatus.Unsupported)]
    [InlineData(0x800007D1u, 0d, false, MetricStatus.Error)]
    public void CounterStatusAndUnitsDoNotInventMissingOrCappedValues(uint status, double value, bool percent, MetricStatus expected)
    {
        var metric = PdhResourceQuery.Decode(status, value, percent, "fixture", []);
        Assert.Equal(expected, metric.Status);
        Assert.Equal(expected == MetricStatus.Available ? value : (double?)null, metric.Value);
    }

    [Fact]
    public void FormattedDiskArrayUsesNativeDoubleAndRejectsInvalidBounds()
    {
        IntPtr buffer = Marshal.AllocHGlobal(128);
        try
        {
            IntPtr name = IntPtr.Add(buffer, 48);
            var text = "0 C:\0".ToCharArray();
            Marshal.Copy(text, 0, name, text.Length);
            Marshal.StructureToPtr(new PerformanceNative.FormattedItem { Name = name,
                Value = new() { Status = 1, Value = 8 * 1024 * 1024 } }, buffer, false);
            var result = PdhResourceQuery.DecodeArray(buffer, 128, 1, "PhysicalDisk.ReadBytes/sec", []);
            Assert.Equal(8 * 1024 * 1024d, result["0 C:"].Value);
            Assert.Throws<InvalidDataException>(() => PdhResourceQuery.DecodeArray(buffer, 8, 1, "fixture", []));
            Assert.Throws<InvalidDataException>(() => PdhResourceQuery.ReadBufferString(IntPtr.Add(buffer, 256), buffer, 128));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [Fact]
    public async Task WindowsSourcesProduceRealPhysicalMemoryCpuDiskAndInterfaceSamples()
    {
        using var collector = new WindowsSystemPerformanceCollector();
        var first = await collector.CollectAsync();
        Assert.Equal(MetricStatus.Available, first.Memory.Status);
        Assert.True(first.Memory.TotalBytes > 0);
        Assert.True(first.Memory.AvailableBytes <= first.Memory.TotalBytes);
        Assert.Null(first.Cpu.Value);
        await Task.Delay(1100);
        var sample = await collector.CollectAsync();
        Assert.Equal(MetricStatus.Available, sample.Cpu.Status);
        Assert.InRange(sample.Cpu.Value!.Value, 0, 100);
        Assert.Contains(sample.Disks, disk => disk.ReadBytesPerSecond.Status == MetricStatus.Available && disk.WriteBytesPerSecond.Status == MetricStatus.Available);
        Assert.All(sample.Network.Where(row => row.Status == MetricStatus.Available), row =>
        { Assert.NotNull(row.ReceivedBytes); Assert.NotNull(row.SentBytes); Assert.True(row.IsUp); });
        Assert.False(string.IsNullOrWhiteSpace(sample.Hardware.OperatingSystem));
        Assert.True(sample.Timestamp > first.Timestamp);
        if (Environment.GetEnvironmentVariable("PROCBEACON_PERFORMANCE_EVIDENCE") is { Length: > 0 } output)
        {
            Directory.CreateDirectory(output);
            // Anonymous aggregate proof, no interface GUIDs, MACs, names or hardware identifiers.
            File.WriteAllText(Path.Combine(output, "native-sample.json"), JsonSerializer.Serialize(new {
                sample.CapturedAt, Cpu = sample.Cpu, sample.Memory, Disks = sample.Disks,
                Interfaces = sample.Network.Count, Up = sample.Network.Count(row => row.IsUp),
                Issues = sample.Issues.Select(issue => new { issue.Source, issue.Kind, issue.NativeErrorCode })
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    [Fact]
    public async Task CpuBusyTimeAgreesWithIndependentSystemTimesOnASingleProcessorGroup()
    {
        using var collector = new WindowsSystemPerformanceCollector();
        var first = await collector.CollectAsync();
        Assert.True(GetSystemTimes(out ulong idle1, out ulong kernel1, out ulong user1));
        await Task.Delay(1100);
        var second = await collector.CollectAsync();
        Assert.True(GetSystemTimes(out ulong idle2, out ulong kernel2, out ulong user2));
        ulong total = kernel2 - kernel1 + user2 - user1;
        Assert.True(total > 0);
        double reference = 100d * (total - (idle2 - idle1)) / total;
        // GetSystemTimes covers only the calling processor group on >64-CPU hosts.
        // PDH remains the production source for all groups; do not use this comparator there.
        bool comparable = first.Hardware.LogicalProcessors is > 0 and <= 64;
        if (comparable) Assert.InRange(Math.Abs(second.Cpu.Value!.Value - reference), 0, 5);
        if (Environment.GetEnvironmentVariable("PROCBEACON_PERFORMANCE_EVIDENCE") is { Length: > 0 } output)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "cpu-comparison.json"), JsonSerializer.Serialize(new {
                second.CapturedAt, first.Hardware.LogicalProcessors, Comparable = comparable,
                PdhBusyPercent = second.Cpu.Value, SystemTimesBusyPercent = reference,
                Scope = "Busy time, not Task Manager processor utility; near-aligned ~1.1s intervals"
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [Fact]
    public async Task CancellationAndDisposalDoNotStartAnotherNativeRead()
    {
        using var collector = new WindowsSystemPerformanceCollector();
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => collector.CollectAsync(cancellation.Token));
        collector.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => collector.CollectAsync());
    }
}
