using System.IO;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;

namespace ProcBeacon.App.Tests;

public sealed class ProcessActionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("relative.exe")]
    [InlineData("C:relative.exe")]
    [InlineData("\\\\server\\share\\app.exe")]
    [InlineData("\\\\?\\C:\\app.exe")]
    [InlineData("https://example.org/app.exe")]
    [InlineData("shell:AppsFolder")]
    [InlineData("C:\\app.exe:stream")]
    [InlineData("C:\\app.exe\" /select,c:\\")]
    [InlineData("C:\\app.txt")]
    public void OpeningFoldersRejectsNonLocalOrAmbiguousPaths(string? path) =>
        Assert.Null(ExecutablePathPolicy.NormalizeLocalExecutable(path));

    [Fact]
    public void FolderValidationChecksTheCurrentFilesystemWithoutLaunchingAnything()
    {
        string path = Environment.ProcessPath!;
        Assert.NotNull(ExecutablePathPolicy.NormalizeLocalExecutable(path));
        Assert.Equal(Path.GetDirectoryName(path), ExecutablePathPolicy.ValidateExistingFolder(path));
        Assert.Throws<FileNotFoundException>(() => ExecutablePathPolicy.ValidateExistingFolder(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".exe")));
    }

    [Fact]
    public Task CopyAndOpenCommandsUseOnlyTheSelectedObservedValuesAndReportActionErrors() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var actions = new TestActions();
        var vm = new MainViewModel(monitor, new TestDispatcher(), actions);
        var process = ProcessCpuSamplerTests.Sample() with { ExecutablePath = "C:\\fixture\\app.exe" };
        monitor.Emit(1, ProcessManagerTests.Snapshot([process]));
        vm.Processes.SelectedRow = Assert.Single(vm.Processes.Processes.Cast<ProcessRowViewModel>());
        vm.Processes.CopyPidCommand.Execute(null); Assert.Equal("42", actions.Copied);
        vm.Processes.CopyNameCommand.Execute(null); Assert.Equal("worker", actions.Copied);
        vm.Processes.CopyPathCommand.Execute(null); Assert.Equal(process.ExecutablePath, actions.Copied);
        vm.Processes.OpenFolderCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Assert.Equal(process.ExecutablePath, actions.Opened);
        Assert.Contains("non riuscita", vm.Processes.ActionStatus);
        Assert.Equal(0, monitor.Refreshes);
    });

    private sealed class TestActions : IProcessActions
    {
        internal string? Copied, Opened;
        public void Copy(string text) => Copied = text;
        public Task OpenFolderAsync(string executablePath, CancellationToken cancellationToken)
        { Opened = executablePath; return Task.FromException(new IOException("fixture missing")); }
    }
}
