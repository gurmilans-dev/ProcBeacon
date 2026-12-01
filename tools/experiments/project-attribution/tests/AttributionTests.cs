using System.Text.Json;
using ProcBeacon.Core.Models;

namespace ProcBeacon.AttributionExperiment.Tests;

public sealed class AttributionTests : IDisposable
{
    private static readonly ProcessIdentity Identity = new(12345, new DateTimeOffset(2026, 11, 16, 10, 0, 0, TimeSpan.Zero).AddTicks(1234567));
    private static ContextObservation Available(string? entry, ParentObservation? parent = null) =>
        new(Identity, true, true, "Available", new(entry is null ? "RelativeOrUnsupportedEntry" : "AbsoluteEntry", entry), 0, 777, parent, true, true, true);
    private readonly DirectoryInfo fixtureDirectory = Directory.CreateTempSubdirectory("pbe1-");
    private FixtureCatalog Fixture() => new(fixtureDirectory.FullName);
    public void Dispose() => fixtureDirectory.Delete(recursive: true);

    [Fact]
    public void FiveNodeDecisionTableUsesEvidenceAndLeavesTwoUnknown()
    {
        var fixture = Fixture();
        var observations = fixture.Cases.Select((c, index) => index == 4
            ? new ContextObservation(Identity, true, false, "AccessDenied", new("Unavailable", null), null, null, null, false, false, false)
            : Available(index == 3 ? null : c.Path)).ToArray();
        var actual = observations.Select(o => Attributor.Evaluate(o, fixture.Roots)).ToArray();
        Assert.Equal(new[] { AttributionState.Inferred, AttributionState.Inferred, AttributionState.Inferred, AttributionState.Unknown, AttributionState.Unknown }, actual.Select(a => a.State));
        Assert.Equal(new[] { "atlas", "atlas", "notes", null, null }, actual.Select(a => a.Project));
    }
    [Fact]
    public void SameFilenameAndManifestNameDoNotMergeProjects()
    {
        var f = Fixture();
        Assert.Equal(Path.GetFileName(f.Cases[0].Path), Path.GetFileName(f.Cases[2].Path));
        Assert.Equal("atlas", Attributor.Evaluate(Available(f.Cases[0].Path), f.Roots).Project);
        Assert.Equal("notes", Attributor.Evaluate(Available(f.Cases[2].Path), f.Roots).Project);
    }
    [Fact]
    public void MonorepoServicesAreDistinguishedByExplicitScope()
    {
        var f = Fixture();
        Assert.Equal("api", Attributor.Evaluate(Available(f.Cases[0].Path), f.Roots).Service);
        Assert.Equal("web", Attributor.Evaluate(Available(f.Cases[1].Path), f.Roots).Service);
    }
    [Fact]
    public void HoistedNodeModulesDoesNotChooseAService()
    {
        var f = Fixture(); string file = Path.Combine(f.Roots[0].Directory, "node_modules", "shared", "tool.cjs");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, "// fixture");
        var result = Attributor.Evaluate(Available(file), f.Roots);
        Assert.Equal(AttributionState.Inferred, result.State); Assert.Equal("atlas", result.Project); Assert.Null(result.Service);
    }
    [Fact]
    public void NestedIndependentRootsAreAmbiguous()
    {
        var f = Fixture(); var roots = f.Roots.Append(new ProjectRoot("nested", f.Roots[0].Services[0].Directory, [])).ToArray();
        var result = Attributor.Evaluate(Available(f.Cases[0].Path), roots);
        Assert.Equal(AttributionState.Unknown, result.State); Assert.Equal("AmbiguousRegisteredRoots", result.Reason);
    }
    [Fact]
    public void ContradictoryDirectEvidenceNeverSelectsFirstProject()
    {
        var f = Fixture(); var result = Attributor.Evaluate(Available(f.Cases[0].Path), f.Roots, contradictoryDirectClaims: ["notes"]);
        Assert.Equal(AttributionState.Unknown, result.State); Assert.Null(result.Project);
    }
    [Fact]
    public void ManualConfirmationRequiresExactNativeIncarnation()
    {
        var f = Fixture(); var denied = Available(null) with { ExactWmiIdentity = false, Status = "AccessDenied" };
        var manual = new ManualBinding(Identity, "atlas", "api");
        Assert.Equal(AttributionState.Confirmed, Attributor.Evaluate(denied, f.Roots, manual).State);
        Assert.Equal(AttributionState.Unknown, Attributor.Evaluate(denied with { NativeStable = false }, f.Roots, manual).State);
    }
    [Fact]
    public void SyntheticPidReuseDropsOldManualButReusesProjectRule()
    {
        var f = Fixture(); var old = new ManualBinding(Identity, "notes", "web");
        var fresh = Available(f.Cases[0].Path) with { Expected = Identity with { CreatedAt = Identity.CreatedAt.AddSeconds(1) } };
        var result = Attributor.Evaluate(fresh, f.Roots, old);
        Assert.Equal(AttributionState.Inferred, result.State); Assert.Equal("atlas", result.Project);
    }
    [Fact]
    public void MissingNativeIdentityBlocksManualConfirmation()
    {
        var f = Fixture(); Assert.Equal(AttributionState.Unknown,
            Attributor.Evaluate(Available(f.Cases[0].Path) with { Expected = null }, f.Roots, new(Identity, "atlas", "api")).State);
    }
    [Theory]
    [InlineData("AccessDenied")]
    [InlineData("MissingCommandLine")]
    [InlineData("Exited")]
    [InlineData("IdentityChanged")]
    public void UnavailableMetadataIsNotInvented(string status)
    {
        var f = Fixture(); Assert.Equal(AttributionState.Unknown, Attributor.Evaluate(WmiContextReader.Missing(Identity, status), f.Roots).State);
    }
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)]
    public void DeltaAloneCannotAuthorizeAttribution(long difference)
    {
        var f = Fixture(); var sample = Available(f.Cases[0].Path) with { ExactWmiIdentity = false, Status = "IdentityUnverifiable", CreationDeltaTicks = difference };
        Assert.Equal(AttributionState.Unknown, Attributor.Evaluate(sample, f.Roots).State);
    }
    [Theory]
    [InlineData("ParentUnavailable")]
    [InlineData("ParentExited")]
    [InlineData("ParentNewerThanChild")]
    [InlineData("ParentPidReused")]
    public void InvalidParentDoesNotInheritProjectOrEnterEvidence(string status)
    {
        var f = Fixture(); var parent = new ParentObservation(777, new(777, Identity.CreatedAt.AddSeconds(1)), false, status);
        Assert.Equal(AttributionState.Unknown, Attributor.Evaluate(Available(null, parent), f.Roots).State);
        var result = Attributor.Evaluate(Available(f.Cases[0].Path, parent), f.Roots);
        Assert.Equal(AttributionState.Inferred, result.State); Assert.DoesNotContain(result.Evidence, e => e.Source == "Parent");
    }
    [Fact]
    public void TemporalParentCorroboratesButNeverConfirmsProject()
    {
        var f = Fixture(); var parent = new ParentObservation(777, new(777, Identity.CreatedAt.AddSeconds(-1)), true, "TemporalParentObserved");
        var result = Attributor.Evaluate(Available(f.Cases[0].Path, parent), f.Roots);
        Assert.Equal(AttributionState.Inferred, result.State); Assert.Contains(result.Evidence, e => e.Code == "TemporalOnlyNotProjectProof");
    }
    [Fact]
    public void ManifestAloneCannotIdentifyARelativeEntry()
    {
        var f = Fixture(); Assert.Equal(AttributionState.Unknown, Attributor.Evaluate(Available(null), f.Roots).State);
    }
    [Fact]
    public void EvidenceContainsOnlyRegisteredRelativePaths()
    {
        var f = Fixture(); var result = Attributor.Evaluate(Available(f.Cases[0].Path), f.Roots);
        string report = JsonSerializer.Serialize(result);
        Assert.DoesNotContain(f.RunDirectory, report, StringComparison.Ordinal);
        Assert.All(result.Evidence.Where(e => e.RelativePath is not null), e => Assert.False(Path.IsPathFullyQualified(e.RelativePath!)));
    }
    [Fact]
    public void MisleadingRootPrefixIsNotContainment()
    {
        Assert.False(SafePath.Contains(@"C:\registered\atlas", @"C:\registered\atlas-old\file.cjs"));
        Assert.False(SafePath.Contains(@"C:\registered\Atlas", @"C:\registered\atlas\file.cjs"));
    }
    [Fact]
    public void RejectedEntryStatusCannotBeOverriddenByAResidualPath()
    {
        var f = Fixture(); var context = Available(f.Cases[0].Path) with { Entry = new("UnsupportedOptionOrMode", f.Cases[0].Path) };
        Assert.Equal(AttributionState.Unknown, Attributor.Evaluate(context, f.Roots).State);
    }
    [Fact]
    public void AmbiguousServicesRemainUnassignedWithinKnownWorkspace()
    {
        var f = Fixture(); var project = f.Roots[0] with { Services = [new("a", f.Roots[0].Services[0].Directory), new("b", f.Roots[0].Services[0].Directory)] };
        var result = Attributor.Evaluate(Available(f.Cases[0].Path), [project, f.Roots[1]]);
        Assert.Equal("atlas", result.Project); Assert.Null(result.Service);
    }

    private static ContextObservation Compatible(string path) => Available(path) with
    {
        ExactWmiIdentity = false, InformationalWmiIdentity = true, CreationDeltaTicks = 7
    };

    [Fact]
    public void PrecisionCompatibleContextInfersButNeverConfirmsOwnership()
    {
        var f = Fixture(); var result = Attributor.Evaluate(Compatible(f.Cases[0].Path), f.Roots);
        Assert.Equal(AttributionState.Inferred, result.State);
        Assert.Contains(result.Evidence, e => e.Code == "WmiUtcMicrosecondCompatibilityInformationalOnly");
        Assert.DoesNotContain(result.Evidence, e => e.Code == "ExactNativeAndWmiCreation");
    }

    [Fact]
    public void PrecisionCompatibilityDoesNotOverrideContradictionOrAmbiguity()
    {
        var f = Fixture(); var context = Compatible(f.Cases[0].Path);
        Assert.Equal("ContradictoryDirectEvidence", Attributor.Evaluate(context, f.Roots, contradictoryDirectClaims: ["notes"]).Reason);
        var ambiguous = f.Roots.Append(new ProjectRoot("overlap", f.Roots[0].Directory, [])).ToArray();
        Assert.Equal("AmbiguousRegisteredRoots", Attributor.Evaluate(context, ambiguous).Reason);
    }

    [Fact]
    public void CompatibleContextCannotInheritManualBindingWithinSameMicrosecond()
    {
        var f = Fixture(); var fresh = Compatible(f.Cases[0].Path) with
        { Expected = Identity with { CreatedAt = Identity.CreatedAt.AddTicks(1) } };
        var result = Attributor.Evaluate(fresh, f.Roots, new(Identity, "notes", "web"));
        Assert.Equal(AttributionState.Inferred, result.State); Assert.Equal("atlas", result.Project);
        Assert.Equal(AttributionState.Unknown, Attributor.Evaluate(fresh with { NativeStable = false }, f.Roots).State);
    }
}
