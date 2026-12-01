using System.Text.Json;

namespace ProcBeacon.AttributionExperiment.Tests;

public sealed class ParserAndNativeTests
{
    [Fact]
    public void ParsesQuotedAbsolutePathWithSpacesAndUnicode()
    {
        var entry = NodeEntryParser.Extract("\"C:\\Runtime\\node.exe\" --no-warnings \"C:\\fixture Ω\\server.cjs\" ignored");
        Assert.Equal("AbsoluteEntry", entry.Status); Assert.Equal(@"C:\fixture Ω\server.cjs", entry.AbsolutePath);
    }
    [Fact]
    public void StopsBeforeSensitiveApplicationArguments()
    {
        string canary = Guid.NewGuid().ToString("N");
        var entry = NodeEntryParser.Extract($"node.exe C:\\fixture\\server.cjs --password {canary} https://secret.invalid/{canary}");
        Assert.Equal(@"C:\fixture\server.cjs", entry.AbsolutePath);
        Assert.DoesNotContain(canary, JsonSerializer.Serialize(entry), StringComparison.Ordinal);
        Assert.DoesNotContain(canary, entry.ToString(), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("--require")]
    [InlineData("--import")]
    [InlineData("--loader")]
    [InlineData("--eval")]
    [InlineData("-e")]
    [InlineData("--run")]
    [InlineData("--unknown")]
    public void RejectsUnsupportedModesWithoutExposingArguments(string option)
    {
        string secret = Guid.NewGuid().ToString("N");
        var result = NodeEntryParser.Extract($"node.exe {option} {secret} C:\\fixture\\server.cjs");
        Assert.Null(result.AbsolutePath); Assert.DoesNotContain(secret, JsonSerializer.Serialize(result), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("node.exe server.cjs")]
    [InlineData("node.exe .\\server.cjs")]
    [InlineData("node.exe C:server.cjs")]
    [InlineData("cmd.exe /c node C:\\fixture\\server.cjs")]
    [InlineData("node.exe https://example.invalid/server.cjs")]
    [InlineData("node.exe C:\\fixture\\server.cjs:stream")]
    [InlineData("node.exe \\\\server\\share\\server.cjs")]
    [InlineData("node.exe -")]
    [InlineData("node.exe")]
    public void UnsupportedEntryNeverUsesInspectorCwd(string command) => Assert.Null(NodeEntryParser.Extract(command).AbsolutePath);
    [Fact]
    public void DoubleDashMarksEntryWithoutExecutingShellSyntax()
    {
        Assert.Equal(@"C:\fixture\server.cjs", NodeEntryParser.Extract("node.exe -- C:\\fixture\\server.cjs").AbsolutePath);
    }
    [Fact]
    public void RejectsUnbalancedQuotesAndOversizedCommandLines()
    {
        Assert.Null(NodeEntryParser.Extract("node.exe \"C:\\fixture\\server.cjs").AbsolutePath);
        Assert.Null(NodeEntryParser.Extract(new string('a', 32769)).AbsolutePath);
    }
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("20261116000000.******+000")] [InlineData("20260231000000.000000+000")]
    public void MissingOrInvalidCimCreationIsUnknown(string? value) => Assert.Null(WmiContextReader.ParseCreation(value));
    [Fact]
    public void CimCreationPreservesMicrosecondsAndTimezoneWithoutNativeRounding()
    {
        var parsed = WmiContextReader.ParseCreation("20261116110000.123456+060");
        Assert.Equal(new DateTimeOffset(2026, 11, 16, 10, 0, 0, TimeSpan.Zero).AddTicks(1234560), parsed);
        Assert.NotEqual(parsed, parsed!.Value.AddTicks(1));
    }
    [Fact]
    public void QueryOnlyNativeLeaseReleasesItsHandle()
    {
        var lease = new NativeProbe(Environment.ProcessId);
        Assert.True(lease.Valid); Assert.True(lease.Alive); Assert.Equal(Environment.ProcessId, lease.Read().ProcessId);
        lease.Dispose(); Assert.True(lease.Closed);
    }
    [Fact]
    public async Task NativeExitConfirmationDoesNotTreatLiveHostAsExited()
    {
        using var host = System.Diagnostics.Process.GetCurrentProcess();
        Assert.False(await NativeProbe.WaitForExitSignalAsync(host.SafeHandle, TimeSpan.Zero));
    }
}
