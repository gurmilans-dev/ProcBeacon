using ProcBeacon.Core.Sessions;
namespace ProcBeacon.Core.Tests;
public sealed class DevelopmentTaskTests
{
    internal static DevelopmentTask TaskDefinition => new(Guid.NewGuid(), Guid.NewGuid(), "Frontend", @"C:\Runtime\node.exe", [@"C:\My Project\server.cjs", "space & | % \" quote"], @"C:\My Project");
    [Theory]
    [InlineData("npm.cmd")] [InlineData(@"C:\Runtime\npm.cmd")] [InlineData(@"C:\Runtime\tool.bat")]
    [InlineData(@"C:\Runtime\cmd.exe")] [InlineData(@"C:\Runtime\pwsh.exe")] [InlineData(@"C:\Runtime\powershell.exe")]
    [InlineData(@"\\server\share\tool.exe")] [InlineData(@"C:\Runtime\node.exe:ads")] [InlineData(@"C:\Runtime\..\node.exe")]
    public void UnsupportedLaunchersAndAmbiguousPathsAreRejected(string executable) => Assert.NotNull(DevelopmentTaskRules.Validate(TaskDefinition with { Executable = executable }));
    [Fact] public void StructuredArgumentsAndIdentitySurviveFreezingWithoutShellParsing()
    {
        string[] args = ["", "two words", "&|;%!", "quotes\"\\tail\\"];
        var original = TaskDefinition with { Arguments = args }; var frozen = DevelopmentTaskRules.Freeze(original); args[1] = "changed";
        Assert.Null(DevelopmentTaskRules.Validate(frozen)); Assert.Equal("two words", frozen.Arguments[1]); Assert.Equal(original.Id, frozen.Id);
        Assert.NotNull(DevelopmentTaskRules.Validate(original with { Arguments = ["bad\0arg"] }));
        Assert.NotNull(DevelopmentTaskRules.Validate(new TaskRegistry(1, [original, original])));
    }
    [Fact] public void OutputRecordsAndCharactersAreBoundedAndClearingDoesNotEraseIncompleteStatus()
    {
        var output = new TaskOutputBuffer();
        for (int i = 0; i < 2000; i++) output.Append(TaskOutputStream.Stderr, new string('x', 10000));
        var snapshot = output.Snapshot();
        Assert.True(snapshot.Lines.Count <= TaskOutputBuffer.LineLimit); Assert.True(snapshot.Lines.Sum(r => r.Text.Length) <= TaskOutputBuffer.CharacterLimit);
        Assert.All(snapshot.Lines, r => Assert.True(r.Truncated && r.Text.Length <= TaskOutputBuffer.LineLength));
        Assert.True(snapshot.DroppedLines > 0); output.MarkIncomplete(); output.Clear();
        Assert.Empty(output.Snapshot().Lines); Assert.True(output.Snapshot().Incomplete);
    }
}
