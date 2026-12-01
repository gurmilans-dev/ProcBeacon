using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Windows.Interop;
using ProcBeacon.Windows.Sessions;

namespace ProcBeacon.Windows.Tests;
public sealed class ManagedTaskTests
{
    private static string Gate() { string directory = Path.GetFullPath(Path.Combine(".tools", "p2-fixtures", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(directory); return Path.Combine(directory, "exit.flag"); }
    private static DevelopmentTask Definition(string mode, params string[] extra)
    {
        string runtime = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));
        return new(Guid.NewGuid(), Guid.NewGuid(), "Controlled fixture", runtime,
            new[] { typeof(ManagedTaskTests).Assembly.Location, "--managed", mode }.Concat(extra).ToArray(), Path.GetDirectoryName(typeof(ManagedTaskTests).Assembly.Location)!);
    }
    private static async Task<ManagedSessionSnapshot> Until(WindowsManagedTaskService service, Guid id, Func<ManagedSessionSnapshot, bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (true) { var snapshot = service.Snapshot().Single(s => s.SessionId == id); if (predicate(snapshot)) return snapshot; await Task.Delay(20, timeout.Token); }
    }
    [Fact] public async Task RealStructuredLaunchHasNativeIdentityArgumentsExitCodeAndNoReattachment()
    {
        using var service = new WindowsManagedTaskService();
        string[] arguments = ["two words", "&|;%!", "quotes\"and\\tail\\", "Ω unicode 🔧", ""];
        var task = Definition("echo", arguments);
        var launch = await service.StartAsync(task, true, default); Guid id = launch.SessionId!.Value;
        var ended = await Until(service, id, s => !s.Active);
        Assert.Equal(ManagedSessionState.Exited, ended.State); Assert.Equal(17, ended.ExitCode); Assert.NotNull(ended.Identity);
        string data = string.Concat(service.Output(id).Lines.Where(l => l.Stream == TaskOutputStream.Stdout).Select(l => l.Text));
        using var json = JsonDocument.Parse(data); Assert.Equal(arguments, json.RootElement.GetProperty("Arguments").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(task.WorkingDirectory, json.RootElement.GetProperty("Directory").GetString());
        using var restarted = new WindowsManagedTaskService(); Assert.Empty(restarted.Snapshot());
    }
    [Fact] public async Task ConcurrentStreamsFloodAndLongLinesAreDrainedWithoutUnboundedMemory()
    {
        using var service = new WindowsManagedTaskService(); var launch = await service.StartAsync(Definition("flood"), true, default);
        var ended = await Until(service, launch.SessionId!.Value, s => !s.Active);
        var output = service.Output(ended.SessionId);
        Assert.Equal(7, ended.ExitCode); Assert.True(output.DroppedLines > 0); Assert.True(output.TruncatedLines > 0);
        Assert.True(output.Lines.Count <= TaskOutputBuffer.LineLimit); Assert.True(output.Lines.Sum(l => l.Text.Length) <= TaskOutputBuffer.CharacterLimit);
        service.ClearOutput(ended.SessionId); Assert.Empty(service.Output(ended.SessionId).Lines);
    }
    [Fact] public async Task ExplicitConfirmationDuplicateAndPidReuseGuardsCannotAffectAnotherProcess()
    {
        string gate = Gate(); using var service = new WindowsManagedTaskService();
        try
        {
            var task = Definition("hold", gate);
            Assert.Null((await service.StartAsync(task, false, default)).SessionId);
            var launch = await service.StartAsync(task, true, default); Guid id = launch.SessionId!.Value;
            var running = await Until(service, id, s => s.State == ManagedSessionState.Running);
            Assert.Equal("DuplicateSession", (await service.StartAsync(task, true, default)).Code); Assert.False(service.TryBeginClose());
            using var root = Process.GetProcessById(running.Identity!.Value.ProcessId);
            Assert.True(ProcessControlNative.GetProcessTimes(root.SafeHandle, out long created, out _, out _, out _));
            Assert.Equal(DateTimeOffset.FromFileTime(created), running.Identity.Value.CreatedAt);
            Assert.False((await service.ForceTerminateAsync(running.Target!, false, default)).RequestIssued);
            Assert.False((await service.ForceTerminateAsync(running.Target! with { Identity = running.Identity.Value with { CreatedAt = running.Identity.Value.CreatedAt.AddTicks(1) } }, true, default)).RequestIssued);
            Assert.False((await service.ForceTerminateAsync(running.Target! with { SessionId = Guid.NewGuid() }, true, default)).RequestIssued);
            Assert.False(root.HasExited);
            await File.WriteAllTextAsync(gate, "exit"); await Until(service, id, s => !s.Active);
            Assert.Equal(ProcessControlOutcome.AlreadyExited, (await service.ForceTerminateAsync(running.Target!, true, default)).Outcome);
            Assert.True(service.TryBeginClose());
        }
        finally { await File.WriteAllTextAsync(gate, "exit"); foreach (var row in service.Snapshot()) await Until(service, row.SessionId, s => !s.Active); }
    }
    [Fact] public async Task OwnedHandleForceTerminatesOnlyTheCreatedRootAndNeverTheChildTree()
    {
        string gate = Gate(); using var service = new WindowsManagedTaskService();
        Process? child = null;
        try
        {
            var launch = await service.StartAsync(Definition("parent", gate), true, default); Guid id = launch.SessionId!.Value;
            var running = await Until(service, id, s => s.Identity.HasValue);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string data;
            do { data = string.Concat(service.Output(id).Lines.Select(l => l.Text)); if (!data.Contains("CHILD:", StringComparison.Ordinal)) await Task.Delay(20, timeout.Token); } while (!data.Contains("CHILD:", StringComparison.Ordinal));
            string number = new(data[(data.IndexOf("CHILD:", StringComparison.Ordinal) + 6)..].TakeWhile(char.IsAsciiDigit).ToArray());
            child = Process.GetProcessById(int.Parse(number));
            var result = await service.ForceTerminateAsync(running.Target!, true, default);
            Assert.True(result.ExitConfirmed); Assert.True(result.RequestIssued);
            var ended = await Until(service, id, s => !s.Active); Assert.Equal(1, ended.ExitCode);
            Assert.Equal(258u, ProcessControlNative.WaitForSingleObject(child.SafeHandle, 0)); Assert.True(service.Output(id).Incomplete);
        }
        finally
        {
            await File.WriteAllTextAsync(gate, "exit");
            if (child is not null) { Assert.Equal(0u, await Task.Run(() => ProcessControlNative.WaitForSingleObject(child.SafeHandle, 20000))); child.Dispose(); }
            foreach (var row in service.Snapshot()) await Until(service, row.SessionId, s => !s.Active);
        }
    }
    [Fact] public async Task FastLauncherIsExitedRatherThanPretendingItsChildIsManaged()
    {
        string gate = Gate(); using var service = new WindowsManagedTaskService();
        try
        {
            var launch = await service.StartAsync(Definition("launcher", gate), true, default);
            var ended = await Until(service, launch.SessionId!.Value, s => !s.Active);
            Assert.Equal(ManagedSessionState.Exited, ended.State); Assert.Equal(0, ended.ExitCode); Assert.Single(service.Snapshot()); Assert.True(service.Output(ended.SessionId).Incomplete);
        }
        finally { await File.WriteAllTextAsync(gate, "exit"); }
    }
    [Fact] public async Task InvalidResourcesAndCancellationBeforeCreationDoNotRunAnything()
    {
        using var service = new WindowsManagedTaskService(); var task = Definition("echo");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Null((await service.StartAsync(task, true, cancelled.Token)).SessionId);
        Assert.Null((await service.StartAsync(task with { Executable = @"C:\not-a-native-wrapper.cmd" }, true, default)).SessionId);
        foreach (var invalid in new[] { task with { Executable = @"C:\ProcBeacon-fixture-missing\missing.exe" }, task with { WorkingDirectory = @"C:\ProcBeacon-fixture-missing\cwd" } })
        {
            var launch = await service.StartAsync(invalid, true, default);
            var ended = await Until(service, launch.SessionId!.Value, s => !s.Active); Assert.Equal(ManagedSessionState.Failed, ended.State); Assert.Null(ended.Identity);
        }
    }
    [Fact] public async Task ExplicitMultipleInstancesAndTheActiveLimitAreEnforcedWithoutAutomaticRetries()
    {
        string gate = Gate(); using var service = new WindowsManagedTaskService();
        try
        {
            var task = Definition("hold", gate) with { AllowMultipleInstances = true };
            for (int i = 0; i < WindowsManagedTaskService.ActiveLimit; i++)
            {
                var launch = await service.StartAsync(task, true, default); Assert.NotNull(launch.SessionId);
                await Until(service, launch.SessionId.Value, s => s.State == ManagedSessionState.Running);
            }
            Assert.Equal("ActiveLimit", (await service.StartAsync(task, true, default)).Code);
            Assert.Equal(WindowsManagedTaskService.ActiveLimit, service.Snapshot().Count(s => s.Active));
        }
        finally { await File.WriteAllTextAsync(gate, "exit"); foreach (var session in service.Snapshot()) await Until(service, session.SessionId, s => !s.Active); }
    }
    [Fact] public async Task CancellationAfterCreationDoesNotAbandonOrTerminateTheManagedProcess()
    {
        string gate = Gate(); using var service = new WindowsManagedTaskService(); using var cancel = new CancellationTokenSource();
        try
        {
            var launch = await service.StartAsync(Definition("hold", gate), true, cancel.Token);
            var running = await Until(service, launch.SessionId!.Value, s => s.State == ManagedSessionState.Running);
            cancel.Cancel(); Assert.True(service.Snapshot().Single().Active); Assert.False(service.TryBeginClose());
            using var process = Process.GetProcessById(running.Identity!.Value.ProcessId); Assert.Equal(258u, ProcessControlNative.WaitForSingleObject(process.SafeHandle, 0));
        }
        finally { await File.WriteAllTextAsync(gate, "exit"); foreach (var session in service.Snapshot()) await Until(service, session.SessionId, s => !s.Active); }
    }
    [Fact] public async Task FailedLaunchHistoryIsBoundedAndAnInvalidPeNeverBecomesRunning()
    {
        string gate = Gate(); string invalidPe = Path.Combine(Path.GetDirectoryName(gate)!, "not-an-executable.exe"); await File.WriteAllTextAsync(invalidPe, "fixture invalid PE");
        using var service = new WindowsManagedTaskService(); var task = Definition("echo") with { Executable = invalidPe };
        for (int i = 0; i < WindowsManagedTaskService.HistoryLimit + 2; i++)
        {
            var launch = await service.StartAsync(task, true, default); var ended = await Until(service, launch.SessionId!.Value, s => !s.Active);
            Assert.Equal(ManagedSessionState.Failed, ended.State); Assert.Null(ended.Identity);
        }
        Assert.Equal(WindowsManagedTaskService.HistoryLimit, service.Snapshot().Count);
    }
}
