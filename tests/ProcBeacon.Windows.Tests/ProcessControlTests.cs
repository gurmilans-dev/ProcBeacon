using System.ComponentModel;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;
using ProcBeacon.Windows.Services;

namespace ProcBeacon.Windows.Tests;

public sealed class ProcessControlTests
{
    private static ProcessSnapshot Observed => new(123456, "fixture", @"C:\Fixture QA\fixture.exe", null, DateTimeOffset.UnixEpoch);
    private static ProcessFacts Facts => new(Observed.Identity!.Value, Observed.ExecutablePath!, false);
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(-1)]
    public async Task ReservedPidsNeverOpenAHandle(int pid)
    {
        var factory = new Factory(); var service = new WindowsProcessControlService(factory);
        var result = await service.PrepareAsync(Observed with { ProcessId = pid }, ProcessControlKind.ForceTerminate, default);
        Assert.Equal(ProcessControlOutcome.Blocked, result.Failure!.Outcome); Assert.Equal(0, factory.Opens);
    }
    [Theory]
    [InlineData("System")]
    [InlineData("CSRSS.exe")]
    [InlineData("wininit")]
    [InlineData("lsass")]
    [InlineData("svchost")]
    [InlineData("ProcBeacon.App")]
    public async Task ProtectedNamesAreBlockedBeforeOpenAndAgainFromHandleMetadata(string name)
    {
        var factory = new Factory(); var service = new WindowsProcessControlService(factory);
        Assert.NotNull((await service.PrepareAsync(Observed with { Name = name }, ProcessControlKind.ForceTerminate, default)).Failure);
        Assert.Equal(0, factory.Opens);
        factory.Handle.Facts = Facts with { Path = $@"C:\Windows\System32\{name}.exe" };
        Assert.Equal(ProcessControlOutcome.Blocked, (await service.PrepareAsync(Observed with { ExecutablePath = null }, ProcessControlKind.ForceTerminate, default)).Failure!.Outcome);
        Assert.Equal(0, factory.Handle.Terminations); Assert.True(factory.Handle.Disposed);
    }
    [Fact]
    public async Task SelfMissingCreationAndUnsupportedGracefulCloseCannotReachNativeAction()
    {
        var factory = new Factory(); var service = new WindowsProcessControlService(factory);
        Assert.Equal(ProcessControlOutcome.Blocked, (await service.PrepareAsync(Observed with { ProcessId = Environment.ProcessId }, ProcessControlKind.ForceTerminate, default)).Failure!.Outcome);
        Assert.Equal(ProcessControlOutcome.Blocked, (await service.PrepareAsync(Observed with { CreatedAt = null }, ProcessControlKind.ForceTerminate, default)).Failure!.Outcome);
        Assert.Equal(ProcessControlOutcome.Unsupported, (await service.PrepareAsync(Observed, ProcessControlKind.CloseGracefully, default)).Failure!.Outcome);
        Assert.Equal(0, factory.Opens);
    }
    [Fact]
    public async Task ReusedPidOrDifferentPathDoesNotPrepareAndCriticalStatusMustBeReadable()
    {
        foreach (var facts in new[] { Facts with { Identity = new(Observed.ProcessId, DateTimeOffset.UnixEpoch.AddSeconds(1)) }, Facts with { Path = @"C:\Fixture QA\other.exe" }, Facts with { Critical = true } })
        {
            var factory = new Factory(); factory.Handle.Facts = facts;
            var preparation = await new WindowsProcessControlService(factory).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default);
            Assert.Null(preparation.Session); Assert.NotNull(preparation.Failure); Assert.Equal(0, factory.Handle.Terminations); Assert.True(factory.Handle.Disposed);
        }
        var unreadable = new Factory(); unreadable.Handle.ReadError = new Win32Exception(5);
        Assert.Equal(ProcessControlOutcome.AccessDenied, (await new WindowsProcessControlService(unreadable).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Failure!.Outcome);
        Assert.True(unreadable.Handle.Disposed);
    }
    [Fact]
    public async Task RevalidationAfterConfirmationUsesTheSameHandleAndStopsOnIdentityOrCriticalChanges()
    {
        foreach (bool critical in new[] { false, true })
        {
            var factory = new Factory(); var preparation = await new WindowsProcessControlService(factory).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default);
            using var session = preparation.Session!;
            factory.Handle.Facts = critical ? Facts with { Critical = true } : Facts with { Identity = new(Observed.ProcessId, DateTimeOffset.UtcNow) };
            var result = await session.ExecuteAsync(true, default);
            Assert.False(result.ExitConfirmed); Assert.False(result.RequestIssued); Assert.Equal(0, factory.Handle.Terminations); Assert.Equal(1, factory.Opens);
        }
    }
    [Fact]
    public async Task MissingConfirmationAndCancellationDoNotSendARequestAndSessionCannotBeReplayed()
    {
        var factory = new Factory(); var service = new WindowsProcessControlService(factory);
        using var session = (await service.PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Session!;
        Assert.Equal(ProcessControlOutcome.Blocked, (await session.ExecuteAsync(false, default)).Outcome);
        Assert.Equal(ProcessControlOutcome.Blocked, (await session.ExecuteAsync(true, default)).Outcome);
        Assert.Equal(0, factory.Handle.Terminations);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PrepareAsync(Observed, ProcessControlKind.ForceTerminate, cancel.Token));
        Assert.Equal(1, factory.Opens);
    }
    [Fact]
    public async Task CancellationBetweenPreparationAndExecutionReturnsAnOutcomeWithoutARequest()
    {
        var factory = new Factory();
        var service = new WindowsProcessControlService(factory);
        using var session = (await service.PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Session!;
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        var outcome = await session.ExecuteAsync(true, cancel.Token);
        Assert.Equal(ProcessControlOutcome.Cancelled, outcome.Outcome);
        Assert.False(outcome.RequestIssued);
        Assert.False(outcome.ExitConfirmed);
        Assert.Equal(0, factory.Handle.Terminations);
        Assert.Equal(ProcessControlOutcome.Blocked, (await session.ExecuteAsync(true, default)).Outcome);
    }
    [Fact]
    public async Task AcceptedNativeRequestIsNotSuccessUntilTheHandleSignalsAndCancellationAfterRequestIsExplicit()
    {
        var factory = new Factory();
        using var cancel = new CancellationTokenSource();
        factory.Handle.OnTerminate = () => cancel.Cancel();
        using var session = (await new WindowsProcessControlService(factory).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Session!;
        var result = await session.ExecuteAsync(true, cancel.Token);
        Assert.Equal(ProcessControlOutcome.RequestUnverified, result.Outcome); Assert.True(result.RequestIssued); Assert.False(result.ExitConfirmed);
        Assert.Equal(1, factory.Handle.Terminations); Assert.Equal(2, factory.Handle.Reads);
    }
    [Fact]
    public async Task AlreadyExitedHandleIsNotTerminatedAndAccessDeniedHasItsOwnResult()
    {
        var factory = new Factory();
        using var session = (await new WindowsProcessControlService(factory).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Session!;
        factory.Handle.Exited = true;
        Assert.Equal(ProcessControlOutcome.AlreadyExited, (await session.ExecuteAsync(true, default)).Outcome);
        Assert.Equal(0, factory.Handle.Terminations);
        var denied = new Factory { OpenError = new Win32Exception(5) };
        Assert.Equal(ProcessControlOutcome.AccessDenied, (await new WindowsProcessControlService(denied).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Failure!.Outcome);
    }
    [Fact]
    public async Task NativeRefusalAndExitRacingWithTheRequestHaveDistinctResults()
    {
        var denied = new Factory(); denied.Handle.OnTerminate = () => throw new Win32Exception(5);
        using var deniedSession = (await new WindowsProcessControlService(denied).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Session!;
        Assert.Equal(ProcessControlOutcome.AccessDenied, (await deniedSession.ExecuteAsync(true, default)).Outcome);
        var exited = new Factory(); exited.Handle.OnTerminate = () => { exited.Handle.Exited = true; throw new Win32Exception(5); };
        using var exitedSession = (await new WindowsProcessControlService(exited).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Session!;
        var result = await exitedSession.ExecuteAsync(true, default);
        Assert.Equal(ProcessControlOutcome.AlreadyExited, result.Outcome); Assert.False(result.RequestIssued);
    }
    [Fact]
    public async Task RealForceTerminationTargetsOnlyTheCreatedAndIdentifiedFixture()
    {
        await using var child = await ControlledProcess.StartAsync(openEndpoints: false);
        var collector = new WindowsProcessCollector();
        var observed = Assert.Single((await collector.CollectAsync(child.Process.Id)).Items);
        Assert.Equal(new DateTimeOffset(child.Process.StartTime.ToUniversalTime()), observed.CreatedAt);
        var service = new WindowsProcessControlService();
        var stale = await service.PrepareAsync(observed with { CreatedAt = observed.CreatedAt!.Value.AddTicks(1) }, ProcessControlKind.ForceTerminate, default);
        Assert.Equal(ProcessControlOutcome.IdentityChanged, stale.Failure!.Outcome); Assert.False(child.Process.HasExited);
        using var session = (await service.PrepareAsync(observed, ProcessControlKind.ForceTerminate, default)).Session!;
        Assert.Equal(observed.Identity, session.Target.Identity); Assert.Equal(child.Process.Id, session.Target.Identity.ProcessId);
        var result = await session.ExecuteAsync(true, default);
        if (result.RequestIssued) child.ExpectedExitCode = 1;
        Assert.Equal(ProcessControlOutcome.Exited, result.Outcome); Assert.True(result.ExitConfirmed); Assert.True(child.Process.HasExited);
        Assert.Equal(ProcessControlOutcome.Blocked, (await session.ExecuteAsync(true, default)).Outcome);
    }
    [Fact]
    public async Task RealFixtureMayExitCooperativelyWhileConfirmationIsPending()
    {
        for (int iteration = 0; iteration < 16; iteration++)
        {
        await using var child = await ControlledProcess.StartAsync(openEndpoints: false);
        var observed = Assert.Single((await new WindowsProcessCollector().CollectAsync(child.Process.Id)).Items);
        using var session = (await new WindowsProcessControlService().PrepareAsync(observed, ProcessControlKind.ForceTerminate, default)).Session!;
        await child.StopAsync();
        var result = await session.ExecuteAsync(true, default);
        Assert.Equal(ProcessControlOutcome.AlreadyExited, result.Outcome); Assert.False(result.RequestIssued);
        }
    }
    [Fact]
    public async Task UnsignaledExitWithInaccessibleFactsFailsClosedWithoutMisreportingConfirmedExit()
    {
        var factory = new Factory();
        using var session = (await new WindowsProcessControlService(factory).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default)).Session!;
        factory.Handle.ReadError = new Win32Exception(5);
        var result = await session.ExecuteAsync(true, default);
        Assert.Equal(ProcessControlOutcome.AccessDenied, result.Outcome);
        Assert.False(result.RequestIssued); Assert.False(result.ExitConfirmed); Assert.Equal(0, factory.Handle.Terminations);
        factory.Handle.Exited = true;
        var exited = await new WindowsProcessControlService(factory).PrepareAsync(Observed, ProcessControlKind.ForceTerminate, default);
        Assert.Equal(ProcessControlOutcome.AlreadyExited, exited.Failure!.Outcome);
    }
    private sealed class Factory : IProcessActionHandleFactory
    {
        internal readonly Handle Handle = new(); internal int Opens; internal Exception? OpenError;
        public IProcessActionHandle Open(int pid) { Opens++; if (OpenError is not null) throw OpenError; return Handle; }
    }
    private sealed class Handle : IProcessActionHandle
    {
        internal ProcessFacts Facts = ProcessControlTests.Facts; internal bool Disposed, Exited; internal int Reads, Terminations;
        internal Exception? ReadError; internal Action? OnTerminate;
        public bool WaitForExit(uint milliseconds) => Exited;
        public ProcessFacts ReadFacts() { Reads++; if (ReadError is not null) throw ReadError; return Facts; }
        public void Terminate() { Terminations++; OnTerminate?.Invoke(); }
        public void Dispose() => Disposed = true;
    }
}
