using System.Diagnostics;
using System.Text.Json;
using ProcBeacon.Core.Workspaces;
using ProcBeacon.Windows.Workspaces;

namespace ProcBeacon.Windows.Tests;

public sealed class WorkspaceContextTests
{
    [Theory]
    [InlineData("node.exe server.cjs")][InlineData("node.exe --eval secret")][InlineData("node.exe --require secret C:\\fixture\\server.cjs")]
    [InlineData("node.exe C:\\fixture\\server.cjs:stream")][InlineData("node.exe \\\\server\\share\\server.cjs")]
    public void UnsupportedEntriesNeverBecomeProjects(string command) => Assert.Null(NodeEntryParser.Extract(command).AbsolutePath);
    [Fact] public void ArgumentsFollowingEntryAreNeverMaterializedInEvidence()
    {
        string canary = Guid.NewGuid().ToString("N");
        var result = NodeEntryParser.Extract($"\"C:\\Runtime\\node.exe\" --watch \"C:\\Fixture Ω\\server.cjs\" --password {canary}");
        Assert.Equal("AbsoluteEntry", result.Status); Assert.DoesNotContain(canary, result.ToString());
        Assert.DoesNotContain(canary, JsonSerializer.Serialize(result));
    }
    [Fact] public async Task RealNativeIdentityVerificationUsesExactCreationAndRejectsReuse()
    {
        using var host = Process.GetCurrentProcess();
        var expected = new ProcBeacon.Core.Models.ProcessIdentity(host.Id, host.StartTime.ToUniversalTime());
        var reader = new WindowsWorkspaceContextReader();
        Assert.True(await reader.VerifyAsync(expected, default));
        Assert.False(await reader.VerifyAsync(expected with { CreatedAt = expected.CreatedAt.AddTicks(1) }, default));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.VerifyAsync(expected, canceled.Token));
    }
    [Fact] public void MissingDirectoryIsPreservedAsUnavailableRatherThanInvented()
    {
        var config = new WorkspaceConfiguration(1, true, [new(Guid.NewGuid(), "Missing", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), [])]);
        var result = Assert.Single(new WindowsWorkspacePathResolver().Resolve(config, default));
        Assert.Null(result.CanonicalDirectory); Assert.Equal("DirectoryUnavailableOrUnsupported", result.Status);
    }
    [Fact] public void RealPathResolutionDistinguishesNestedRootsAndWorkspaceOnlyTool()
    {
        string root = Path.GetFullPath(Path.Combine(".tools", "p0-path-tests", Guid.NewGuid().ToString("N")));
        string nested = Path.Combine(root, "apps", "api"), tool = Path.Combine(root, "node_modules", "tool.cjs");
        Directory.CreateDirectory(nested); Directory.CreateDirectory(Path.GetDirectoryName(tool)!); File.WriteAllText(tool, "// fixture");
        string entry = Path.Combine(nested, "entry.cjs"); File.WriteAllText(entry, "// fixture");
        var atlas = new WorkspaceRegistration(Guid.NewGuid(), "Atlas", root, [new(Guid.NewGuid(), "API", @"apps\api")]);
        var other = new WorkspaceRegistration(Guid.NewGuid(), "Other", nested, []);
        var resolver = new WindowsWorkspacePathResolver(); var roots = resolver.Resolve(new(1,true,[atlas, other]), default);
        Assert.Equal(2, WindowsWorkspacePathResolver.Claims(entry, roots).Select(c => c.WorkspaceId).Distinct().Count());
        var hoisted = Assert.Single(WindowsWorkspacePathResolver.Claims(tool, roots)); Assert.Equal(atlas.Id, hoisted.WorkspaceId); Assert.Null(hoisted.ServiceId);
    }
}
