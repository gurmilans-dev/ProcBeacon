using System.IO;
using System.Text.Json;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Sessions;
namespace ProcBeacon.App.Tests;
public sealed class TaskRegistryStoreTests
{
    internal static DevelopmentTask Definition => new(Guid.NewGuid(), WorkspaceCoordinatorTests.Atlas.Id, "Frontend", @"C:\Runtime\node.exe", ["server.cjs", "space & quote\""], @"C:\Fixture\Atlas");
    private static string FileName() { string directory = Path.GetFullPath(Path.Combine(".tools", "p2-store", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(directory); return Path.Combine(directory, "tasks.json"); }
    [Fact] public async Task ConfigurationsReopenButContainNoSessionIdentityOutputOrAutomaticLaunch()
    {
        string file = FileName(); var store = new TaskRegistryStore(file); await store.LoadAsync(default);
        string project = Path.Combine(Path.GetDirectoryName(file)!, "registered-project"); Directory.CreateDirectory(project);
        var task = Definition with { WorkingDirectory = project }; await store.SaveAsync(new(1, [task]), default);
        var loaded = await new TaskRegistryStore(file).LoadAsync(default); Assert.True(loaded.CanWrite); Assert.Equal(task.Id, Assert.Single(loaded.Registry.Tasks).Id);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(file)); Assert.Equal(new[] { "SchemaVersion", "Tasks" }, json.RootElement.EnumerateObject().Select(p => p.Name));
        string sentinel = Path.Combine(project, "project.sentinel"); await File.WriteAllTextAsync(sentinel, "fixture");
        await store.SaveAsync(TaskRegistry.Empty, default); Assert.Equal("fixture", await File.ReadAllTextAsync(sentinel));
    }
    [Theory][InlineData("{broken")][InlineData("{\"SchemaVersion\":99,\"Tasks\":[]}")][InlineData("{\"SchemaVersion\":1,\"Tasks\":null}")]
    public async Task InvalidOrFutureFilesArePreserved(string content)
    {
        string file = FileName(); await File.WriteAllTextAsync(file, content); var store = new TaskRegistryStore(file);
        Assert.False((await store.LoadAsync(default)).CanWrite); await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(TaskRegistry.Empty, default)); Assert.Equal(content, await File.ReadAllTextAsync(file));
    }
    [Fact] public async Task ExternalChangeAndCancellationNeverReplaceTheRegistry()
    {
        string file = FileName(); var store = new TaskRegistryStore(file); await store.LoadAsync(default); await store.SaveAsync(new(1, [Definition]), default);
        string before = await File.ReadAllTextAsync(file); using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(TaskRegistry.Empty, cancel.Token)); Assert.Equal(before, await File.ReadAllTextAsync(file));
        await File.WriteAllTextAsync(file, "external"); await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(TaskRegistry.Empty, default)); Assert.Equal("external", await File.ReadAllTextAsync(file));
    }
    [Fact] public async Task ARegistryLockedAgainstReplacementFailsWithoutDeletingTheConfiguration()
    {
        string file = FileName(); var store = new TaskRegistryStore(file); await store.LoadAsync(default); await store.SaveAsync(new(1, [Definition]), default);
        string before = await File.ReadAllTextAsync(file);
        using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(TaskRegistry.Empty, default));
            Assert.Equal(before, await File.ReadAllTextAsync(file));
        }
        await store.SaveAsync(TaskRegistry.Empty, default); Assert.Empty((await new TaskRegistryStore(file).LoadAsync(default)).Registry.Tasks);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReplacementFailurePreservesTheOriginalEvenIfItsNameWasMoved(bool obstructRecovery)
    {
        string file = FileName();
        var task = Definition;
        var store = new TaskRegistryStore(file)
        {
            ReplaceFile = (_, destination, backup) =>
            {
                File.Move(destination, backup);
                if (obstructRecovery) Directory.CreateDirectory(destination);
                throw new IOException("Fixture error after moving the original", unchecked((int)0x80070499));
            }
        };
        await store.LoadAsync(default);
        await store.SaveAsync(new(1, [task]), default);
        byte[] before = await File.ReadAllBytesAsync(file);

        var failure = await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(TaskRegistry.Empty, default));
        Assert.Equal(1177, failure.HResult & 0xffff);
        var backups = Directory.GetFiles(Path.GetDirectoryName(file)!, "*.recovery");
        var reopened = new TaskRegistryStore(file);
        var result = await reopened.LoadAsync(default);
        if (obstructRecovery)
        {
            string backup = Assert.Single(backups);
            Assert.False(result.CanWrite);
            Assert.Contains("recupero", result.Notice);
            await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SaveAsync(TaskRegistry.Empty, default));
            Assert.Equal(before, await File.ReadAllBytesAsync(backup));
        }
        else
        {
            Assert.Empty(backups);
            Assert.True(result.CanWrite);
            Assert.Equal(task.Id, Assert.Single(result.Registry.Tasks).Id);
            Assert.Equal(before, await File.ReadAllBytesAsync(file));
        }
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
    }
}
