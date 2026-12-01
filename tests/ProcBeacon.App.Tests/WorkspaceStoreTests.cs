using System.IO;
using System.Text.Json;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Workspaces;
using Xunit.Abstractions;

namespace ProcBeacon.App.Tests;

public sealed class WorkspaceStoreTests(ITestOutputHelper output)
{
    private static string FileName() { string folder = Path.GetFullPath(Path.Combine(".tools", "p0-store-tests", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(folder); return Path.Combine(folder, "workspaces.json"); }
    private static WorkspaceConfiguration Config => new(1, true, [new(Guid.NewGuid(), "Atlas", @"C:\Fixture\Atlas", [new(Guid.NewGuid(), "API", @"apps\api")])]);
    [Fact] public async Task RegistrySurvivesReopenAndRemovalDoesNotDeleteProjectFiles()
    {
        string file = FileName(); var store = new WorkspaceStore(file); Assert.True((await store.LoadAsync(default)).CanWrite);
        var config = Config;
        string project = Path.Combine(Path.GetDirectoryName(file)!, "registered-project"); Directory.CreateDirectory(project);
        config = config with { Workspaces = [config.Workspaces[0] with { Directory = project }] };
        string sentinel = Path.Combine(project, "project-file.cjs"); await File.WriteAllTextAsync(sentinel, "fixture");
        await store.SaveAsync(config, default);
        var reopened = new WorkspaceStore(file); var loaded = await reopened.LoadAsync(default);
        Assert.Equal(config.Workspaces[0].Id, loaded.Configuration.Workspaces[0].Id); Assert.True(loaded.Configuration.ContextEnabled);
        await reopened.SaveAsync(loaded.Configuration with { Workspaces = [] }, default); Assert.Equal("fixture", await File.ReadAllTextAsync(sentinel));
        Assert.Empty((await new WorkspaceStore(file).LoadAsync(default)).Configuration.Workspaces);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
    }
    [Fact] public async Task SchemaZeroMigrationPreservesRegistrationsButNeverConsent()
    {
        string file = FileName(); await File.WriteAllTextAsync(file, JsonSerializer.Serialize(Config with { SchemaVersion = 0 }));
        var store = new WorkspaceStore(file); var result = await store.LoadAsync(default);
        Assert.True(result.CanWrite); Assert.Equal(1, result.Configuration.SchemaVersion); Assert.False(result.Configuration.ContextEnabled);
        Assert.Contains("\"SchemaVersion\":0", await File.ReadAllTextAsync(file));
        await store.SaveAsync(result.Configuration, default);
        Assert.Equal(1, (await new WorkspaceStore(file).LoadAsync(default)).Configuration.SchemaVersion);
    }
    [Theory][InlineData("[]")][InlineData("{broken")][InlineData("{\"SchemaVersion\":99}")][InlineData("{\"SchemaVersion\":\"1\"}")][InlineData("{\"SchemaVersion\":1}")]
    public async Task InvalidOrFutureSchemaIsPreservedAndCannotBeOverwritten(string json)
    {
        string file = FileName(); await File.WriteAllTextAsync(file, json); var store = new WorkspaceStore(file);
        Assert.False((await store.LoadAsync(default)).CanWrite);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(Config, default));
        Assert.Equal(json, await File.ReadAllTextAsync(file));
    }
    [Fact] public async Task ExternalConfigurationChangeIsNotSilentlyOverwritten()
    {
        string file = FileName(); var store = new WorkspaceStore(file); await store.LoadAsync(default);
        await File.WriteAllTextAsync(file, "external change");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(Config, default));
        Assert.Equal("external change", await File.ReadAllTextAsync(file));
    }
    [Fact] public async Task CancellationDoesNotReplaceConfiguration()
    {
        string file = FileName(); var store = new WorkspaceStore(file); await store.LoadAsync(default); await store.SaveAsync(Config, default);
        string before = await File.ReadAllTextAsync(file); using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(WorkspaceConfiguration.Empty, canceled.Token));
        Assert.Equal(before, await File.ReadAllTextAsync(file));
    }
    [Theory][InlineData(0)][InlineData(1)]
    public async Task FailedReplacementPreservesExactPreviousBytesAndDoesNotCommitMigration(int schema)
    {
        string file = FileName();
        byte[] before = JsonSerializer.SerializeToUtf8Bytes(Config with { SchemaVersion = schema });
        await File.WriteAllBytesAsync(file, before);
        var store = new WorkspaceStore(file); var loaded = await store.LoadAsync(default);
        Assert.True(loaded.CanWrite);
        // Permit reads but deny delete-sharing, so Save reaches File.Replace and fails.
        using (var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var error = await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(loaded.Configuration with { Workspaces = [] }, default));
            output.WriteLine($"Blocked replacement: HRESULT=0x{error.HResult:X8}; Win32={error.HResult & 0xffff}; previous bytes checked exactly.");
            Assert.Equal(before, await File.ReadAllBytesAsync(file));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
        }
        var reopened = await new WorkspaceStore(file).LoadAsync(default);
        Assert.True(reopened.CanWrite);
        Assert.Equal(loaded.Configuration.Workspaces[0].Id, Assert.Single(reopened.Configuration.Workspaces).Id);
        Assert.Equal(schema != 0, reopened.Configuration.ContextEnabled);
        // An explicit subsequent save can succeed; production has no automatic retry.
        await store.SaveAsync(loaded.Configuration, default);
        Assert.Equal(1, (await new WorkspaceStore(file).LoadAsync(default)).Configuration.SchemaVersion);
    }
    [Theory][InlineData(1176)][InlineData(1177)]
    public async Task FailureAfterOriginalWasMovedRestoresItsExactBytesWithoutCommittingTheNewRegistry(int code)
    {
        string file = FileName(); byte[] before = JsonSerializer.SerializeToUtf8Bytes(Config); await File.WriteAllBytesAsync(file, before);
        var store = new WorkspaceStore(file) { ReplaceFile = (_, destination, backup) => { File.Move(destination, backup); throw new IOException("Controlled replacement failure", unchecked((int)0x80070000) | code); } };
        Assert.True((await store.LoadAsync(default)).CanWrite);
        var error = await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(WorkspaceConfiguration.Empty, default)); Assert.Equal(code, error.HResult & 0xffff);
        Assert.Equal(before, await File.ReadAllBytesAsync(file)); Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.recovery")); Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
        var reopened = new WorkspaceStore(file); Assert.True((await reopened.LoadAsync(default)).CanWrite);
        await reopened.SaveAsync(WorkspaceConfiguration.Empty, default); Assert.Empty((await new WorkspaceStore(file).LoadAsync(default)).Configuration.Workspaces);
    }
    [Fact] public async Task IfRestorationCannotFinishTheOriginalBackupIsRetainedAndReloadIsReadOnly()
    {
        string file = FileName(); byte[] before = JsonSerializer.SerializeToUtf8Bytes(Config); await File.WriteAllBytesAsync(file, before);
        var store = new WorkspaceStore(file) { ReplaceFile = (_, destination, backup) => { File.Move(destination, backup); Directory.CreateDirectory(destination); throw new IOException("Controlled restore obstruction", unchecked((int)0x80070499)); } };
        await store.LoadAsync(default); await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(WorkspaceConfiguration.Empty, default));
        string recovery = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.recovery")); Assert.Equal(before, await File.ReadAllBytesAsync(recovery));
        var reopened = new WorkspaceStore(file); Assert.False((await reopened.LoadAsync(default)).CanWrite);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SaveAsync(WorkspaceConfiguration.Empty, default));
        Assert.Equal(before, await File.ReadAllBytesAsync(recovery)); Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
        Directory.Delete(file); // Remove only the empty obstruction created by this fixture.
        File.Move(recovery, file); Assert.True((await new WorkspaceStore(file).LoadAsync(default)).CanWrite);
    }

    [Fact]
    public async Task SeparateWritersCannotBothCommitAgainstTheSameFingerprint()
    {
        string file = FileName();
        var second = new WorkspaceStore(file);
        var config = Config;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new WorkspaceStore(file)
        {
            ReplaceFile = (source, destination, backup) =>
            {
                entered.TrySetResult();
                release.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                File.Replace(source, destination, backup);
            }
        };
        await first.LoadAsync(default);
        await first.SaveAsync(config, default);
        Assert.True((await second.LoadAsync(default)).CanWrite);

        var pending = Task.Run(() => first.SaveAsync(config with { ContextEnabled = false }, default));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var error = await Assert.ThrowsAsync<IOException>(() => second.SaveAsync(WorkspaceConfiguration.Empty, default));
            Assert.Equal(32, error.HResult & 0xffff);
        }
        finally
        {
            release.TrySetResult();
            await pending;
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.SaveAsync(WorkspaceConfiguration.Empty, default));
        var saved = await new WorkspaceStore(file).LoadAsync(default);
        Assert.False(saved.Configuration.ContextEnabled);
        Assert.Equal(config.Workspaces[0].Id, Assert.Single(saved.Configuration.Workspaces).Id);
    }
}
