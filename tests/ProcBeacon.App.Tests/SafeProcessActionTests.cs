using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class SafeProcessActionTests
{
    private static ProcessSnapshot Observed => new(123456, "fixture QA", @"C:\Fixture QA\app.exe", null, DateTimeOffset.UnixEpoch);
    [Fact]
    public async Task NoAutomaticActionAndDecliningConfirmationDisposesThePreparedHandle()
    {
        var monitor = new TestMonitor(); var service = new Service(); var confirm = new Confirmation { Accepted = false };
        var vm = new SafeProcessActionsViewModel(monitor, service, confirm, () => Observed);
        Assert.Equal(0, service.Prepares); Assert.Equal(0, service.Session.Executions);
        await vm.ForceTerminateCommand.ExecuteAsync(null);
        Assert.Equal(1, confirm.Calls); Assert.Equal(0, service.Session.Executions); Assert.True(service.Session.Disposed);
        Assert.Contains("annullata", vm.Status); Assert.Equal(0, monitor.Refreshes);
    }
    [Fact]
    public async Task ConfirmationFreezesTheTargetDespiteSelectionChangesAndRefreshesAfterVerifiedExecution()
    {
        var monitor = new TestMonitor(); var service = new Service(); ProcessSnapshot selected = Observed;
        var confirm = new Confirmation { OnConfirm = () => selected = Observed with { ProcessId = 999999, CreatedAt = DateTimeOffset.UtcNow } };
        var vm = new SafeProcessActionsViewModel(monitor, service, confirm, () => selected);
        await vm.ForceTerminateCommand.ExecuteAsync(null);
        Assert.Equal(Observed.Identity, confirm.Target!.Identity);
        Assert.Equal(Observed.Identity, service.Session.Target.Identity); Assert.True(service.Session.Confirmed);
        Assert.Equal(1, service.Session.Executions); Assert.Contains("123456", vm.Status); Assert.Equal(1, monitor.Refreshes);
        Assert.True(service.Session.Disposed);
    }
    [Fact]
    public async Task MissingIdentityOrProtectedTargetCannotEvenPrepareAnAction()
    {
        var service = new Service(); var confirm = new Confirmation();
        foreach (var selected in new[] { Observed with { CreatedAt = null }, Observed with { ProcessId = 4 }, Observed with { ProcessId = Environment.ProcessId }, Observed with { Name = "csrss" } })
        {
            var vm = new SafeProcessActionsViewModel(new TestMonitor(), service, confirm, () => selected);
            Assert.False(vm.ForceTerminateCommand.CanExecute(null));
            await vm.ForceTerminateCommand.ExecuteAsync(null);
        }
        Assert.Equal(0, service.Prepares); Assert.Equal(0, confirm.Calls);
    }
    [Fact]
    public async Task PreparationFailureNeverAsksForConfirmationAndDoesNotClaimSuccess()
    {
        var service = new Service { Failure = new(ProcessControlOutcome.AccessDenied, "Accesso negato: nessuna richiesta inviata.") };
        var confirm = new Confirmation(); var vm = new SafeProcessActionsViewModel(new TestMonitor(), service, confirm, () => Observed);
        await vm.ForceTerminateCommand.ExecuteAsync(null);
        Assert.Equal(0, confirm.Calls); Assert.Equal(0, service.Session.Executions); Assert.Contains("Accesso negato", vm.Status);
    }
    [Fact]
    public async Task UnverifiedNativeRequestRemainsUnverifiedInUiAndUnexpectedConfirmationErrorsDispose()
    {
        var service = new Service(); service.Session.Result = new(ProcessControlOutcome.RequestUnverified, "Richiesta inviata, uscita non verificata.", true);
        var vm = new SafeProcessActionsViewModel(new TestMonitor(), service, new Confirmation(), () => Observed);
        await vm.ForceTerminateCommand.ExecuteAsync(null); Assert.Contains("non verificata", vm.Status);
        var second = new Service(); var confirm = new Confirmation { Error = new InvalidOperationException("fixture dialog failed") };
        var failed = new SafeProcessActionsViewModel(new TestMonitor(), second, confirm, () => Observed);
        await failed.ForceTerminateCommand.ExecuteAsync(null);
        Assert.True(second.Session.Disposed); Assert.Equal(0, second.Session.Executions); Assert.Contains("non confermata", failed.Status);
    }
    [Fact]
    public async Task StopCancelsPendingConfirmationWaitsForDisposalAndPreventsLateExecution()
    {
        var service = new Service(); var confirm = new Confirmation { WaitForCancellation = true };
        var monitor = new TestMonitor(); var vm = new SafeProcessActionsViewModel(monitor, service, confirm, () => Observed);
        Task action = vm.ForceTerminateCommand.ExecuteAsync(null);
        await confirm.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await vm.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)); await action;
        Assert.True(service.Session.Disposed); Assert.Equal(0, service.Session.Executions); Assert.Equal(0, monitor.Refreshes);
        Assert.False(vm.ForceTerminateCommand.CanExecute(null));
    }
    private sealed class Service : IProcessControlService
    {
        internal int Prepares; internal readonly Session Session = new(); internal ProcessControlResult? Failure;
        public Task<ProcessPreparation> PrepareAsync(ProcessSnapshot observed, ProcessControlKind kind, CancellationToken cancellationToken)
        { Prepares++; Assert.Equal(ProcessControlKind.ForceTerminate, kind); cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(new ProcessPreparation(Failure is null ? Session : null, Failure)); }
    }
    private sealed class Session : IProcessControlSession
    {
        public ProcessActionTarget Target { get; } = new(Observed.Identity!.Value, Observed.Name!, Observed.ExecutablePath!);
        internal int Executions; internal bool Disposed, Confirmed;
        internal ProcessControlResult Result = new(ProcessControlOutcome.Exited, "Uscita confermata sullo stesso handle.", true);
        public Task<ProcessControlResult> ExecuteAsync(bool explicitlyConfirmed, CancellationToken cancellationToken)
        { Executions++; Confirmed = explicitlyConfirmed; return Task.FromResult(Result); }
        public void Dispose() => Disposed = true;
    }
    private sealed class Confirmation : IProcessActionConfirmation
    {
        internal bool Accepted = true, WaitForCancellation; internal Action? OnConfirm; internal Exception? Error;
        internal int Calls; internal ProcessActionTarget? Target;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<bool> ConfirmAsync(ProcessActionTarget target, ProcessControlKind kind, CancellationToken cancellationToken)
        {
            Calls++; Target = target; Entered.TrySetResult(); OnConfirm?.Invoke();
            if (Error is not null) throw Error;
            if (WaitForCancellation) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return Accepted;
        }
    }
}
