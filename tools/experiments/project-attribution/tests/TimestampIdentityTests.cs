using System.Management;
using ProcBeacon.Core.Models;

namespace ProcBeacon.AttributionExperiment.Tests;

public sealed class TimestampIdentityTests
{
    private static readonly DateTimeOffset Whole = new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero);
    private static readonly ProcessIdentity Native = new(12345, Whole.AddTicks(1234567));
    private static IdentityComparison Match(DateTimeOffset? wmi) =>
        InformationalIdentityMatcher.Match(Native, Native, Native, true, Native.ProcessId, wmi);

    [Fact]
    public void IdenticalAlignedTimestampMatchesExactly()
    {
        var aligned = Native with { CreatedAt = Whole.AddTicks(1234560) };
        var match = InformationalIdentityMatcher.Match(aligned, aligned, aligned, true, aligned.ProcessId, aligned.CreatedAt);
        Assert.True(match.Accepted); Assert.Equal("Exact", match.Reason);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)]
    public void KnownMicrosecondProjectionPreservesInformationalMatch(int remainder)
    {
        var identity = Native with { CreatedAt = Whole.AddTicks(1234560 + remainder) };
        var match = InformationalIdentityMatcher.Match(identity, identity, identity, true, identity.ProcessId, Whole.AddTicks(1234560));
        Assert.True(match.Accepted); Assert.Equal("SameUtcMicrosecond", match.Reason);
        Assert.NotEqual(identity.CreatedAt, Whole.AddTicks(1234560));
    }

    [Theory]
    [InlineData(1234550)] [InlineData(1234570)] [InlineData(1234580)] [InlineData(0)]
    public void OtherMicrosecondsAreNeverAccepted(long wmiTicks)
    {
        var match = Match(Whole.AddTicks(wmiTicks));
        Assert.False(match.Accepted); Assert.Equal("DifferentUtcMicrosecond", match.Reason);
    }

    [Fact]
    public void OneTickAcrossMicrosecondBoundaryFailsInsteadOfUsingAbsoluteTolerance()
    {
        var identity = Native with { CreatedAt = Whole.AddTicks(1234569) };
        Assert.False(InformationalIdentityMatcher.Match(identity, identity, identity, true, identity.ProcessId, Whole.AddTicks(1234570)).Accepted);
    }

    [Fact]
    public void NearestMicrosecondRoundingUpIsNotSilentlyAccepted()
    {
        long rounded = ((Native.CreatedAt.UtcTicks + 5) / 10) * 10;
        Assert.Equal(Whole.AddTicks(1234570), new DateTimeOffset(rounded, TimeSpan.Zero));
        Assert.False(Match(new DateTimeOffset(rounded, TimeSpan.Zero)).Accepted);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(4)] [InlineData(5)] [InlineData(9)]
    public void InstalledManagementConverterUsesTruncationForUtcDates(int remainder)
    {
        var original = Whole.AddTicks(1234560 + remainder);
        string dmtf = ManagementDateTimeConverter.ToDmtfDateTime(original.UtcDateTime);
        Assert.Equal("20261116100000.123456+000", dmtf);
        Assert.Equal(Whole.AddTicks(1234560), WmiContextReader.ParseCreation(dmtf));
    }

    [Theory]
    [InlineData("20261116110000.123456+060")]
    [InlineData("20261116050000.123456-300")]
    [InlineData("20261116100000.123456+000")]
    public void ExplicitOffsetsNormalizeToSameUtcMicrosecond(string dmtf)
    {
        var parsed = WmiContextReader.ParseCreation(dmtf);
        Assert.Equal(Whole.AddTicks(1234560), parsed);
        Assert.True(Match(parsed).Accepted);
        Assert.Equal(parsed!.Value.UtcDateTime, ManagementDateTimeConverter.ToDateTime(dmtf).ToUniversalTime());
    }

    [Fact]
    public void WrongOffsetIsARealDifference()
    {
        Assert.False(Match(WmiContextReader.ParseCreation("20261116110000.123456+000")).Accepted);
    }

    [Fact]
    public void DstRepeatedWallTimeUsesExplicitOffsetInsteadOfLocalZoneInference()
    {
        var summer = WmiContextReader.ParseCreation("20261025023000.123456+120");
        var winter = WmiContextReader.ParseCreation("20261025023000.123456+060");
        Assert.Equal(TimeSpan.FromHours(1), winter - summer);
        Assert.Equal("DifferentUtcMicrosecond", InformationalIdentityMatcher.CompareCreation(summer, winter));
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("20261116100000.******+000")]
    [InlineData("20261116100000.123456+***")] [InlineData("20261116100000.123456+999")]
    [InlineData("20260231000000.000000+000")] [InlineData("20261116100000.123456:000")]
    public void MissingOrMalformedCreationNeverMatches(string? dmtf)
    {
        var created = WmiContextReader.ParseCreation(dmtf);
        Assert.Null(created); Assert.False(Match(created).Accepted);
        Assert.Equal("CreationMissingOrInvalid", Match(created).Reason);
    }

    [Fact]
    public void MissingNativeTimeCannotBeRecoveredFromWmi()
    {
        Assert.Equal("CreationMissingOrInvalid", InformationalIdentityMatcher.CompareCreation(null, Whole));
    }

    [Fact]
    public void UnexpectedSubMicrosecondWmiInputIsRejected()
    {
        Assert.False(Match(Native.CreatedAt).Accepted);
        Assert.Equal("UnexpectedWmiPrecision", Match(Native.CreatedAt).Reason);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SamePidWithDifferentNativeCreationFailsEvenWithinSameMicrosecond(bool changeBefore)
    {
        var changed = Native with { CreatedAt = Native.CreatedAt.AddTicks(1) };
        var match = InformationalIdentityMatcher.Match(Native, changeBefore ? changed : Native,
            changeBefore ? Native : changed, true, Native.ProcessId, Whole.AddTicks(1234560));
        Assert.False(match.Accepted); Assert.False(match.NativeStable);
        Assert.Equal("NativeIdentityChanged", match.Reason);
        Assert.NotEqual(Native, changed);
    }

    [Fact]
    public void ExitedProcessCannotUseCompatibleWmiRow()
    {
        var match = InformationalIdentityMatcher.Match(Native, Native, Native, false, Native.ProcessId, Whole.AddTicks(1234560));
        Assert.False(match.Accepted); Assert.Equal("Exited", match.Reason);
    }

    [Theory]
    [InlineData(null)] [InlineData(12346)]
    public void WrongOrMissingWmiPidFails(int? pid)
    {
        Assert.False(InformationalIdentityMatcher.Match(Native, Native, Native, true, pid, Whole.AddTicks(1234560)).Accepted);
    }

    [Fact]
    public void QuantizationIsLossyAndMustNeverDefineNativeIdentity()
    {
        var other = Native with { CreatedAt = Native.CreatedAt.AddTicks(1) };
        Assert.NotEqual(Native, other);
        // WMI alone cannot resolve a hypothetical stale row from the same microsecond.
        Assert.Equal("SameUtcMicrosecond", InformationalIdentityMatcher.CompareCreation(other.CreatedAt, Whole.AddTicks(1234560)));
    }
}
