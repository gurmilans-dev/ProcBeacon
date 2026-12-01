using System.Text.Json;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.Core.Tests;

public sealed class WorkspaceRulesTests
{
    private static readonly ProcessIdentity Identity = new(42, DateTimeOffset.UnixEpoch.AddTicks(1234567));
    private static readonly WorkspaceRegistration Atlas = new(Guid.NewGuid(), "Atlas", @"C:\Dev\Atlas", [new(Guid.NewGuid(), "API", @"apps\api")]);
    private static readonly WorkspaceRegistration Notes = new(Guid.NewGuid(), "Notes", @"C:\Dev\Notes", []);
    private static WorkspaceConfiguration Config => new(1, true, [Atlas, Notes]);
    private static WorkspaceProcessContext Context => new(Identity, WorkspaceContextStatus.Available, "Available", "SameUtcMicrosecond", [new(Atlas.Id, Atlas.Services[0].Id, @"apps\api\server.cjs")], DateTimeOffset.UtcNow);
    [Fact] public void RegistrationDefaultsNeverGrantContextConsent() => Assert.False(WorkspaceConfiguration.Empty.ContextEnabled);
    [Fact] public void ValidRegistrationAndExplicitMonorepoServicesAreAccepted() => Assert.Null(WorkspaceRules.Validate(Config));
    [Theory]
    [InlineData(@"C:\dev\atlas")][InlineData(@"C:\Dev\Atlas\")][InlineData(@"C:\Dev\\Atlas")]
    public void DuplicateRootsAreRejected(string path) => Assert.NotNull(WorkspaceRules.Validate(Config with { Workspaces = [Atlas, Notes with { Directory = path }] }));
    [Fact] public void NestedIndependentRootsStayRegisteredButAmbiguous()
    {
        var nested = Notes with { Directory = @"C:\Dev\Atlas\apps\api" };
        Assert.Null(WorkspaceRules.Validate(Config with { Workspaces = [Atlas, nested] }));
        var association = WorkspaceRules.Attribute(Context with { Claims = [Context.Claims[0], new(nested.Id, null, "server.cjs")] }, Config with { Workspaces = [Atlas, nested] });
        Assert.Equal(WorkspaceAssociationKind.Unknown, association.Kind); Assert.Equal(2, association.Candidates.Count);
    }
    [Theory]
    [InlineData(@"C:\")][InlineData(@"\\server\share\project")][InlineData(@"C:project")][InlineData(@"C:\Dev\..\Elsewhere")][InlineData(@"C:\Dev\project:stream")]
    public void UnsupportedRegistrationPathsAreRejected(string path) => Assert.NotNull(WorkspaceRules.Validate(Config with { Workspaces = [Atlas with { Directory = path }] }));
    [Fact] public void InferProjectAndServiceWithoutClaimingOwnership()
    {
        var result = WorkspaceRules.Attribute(Context, Config);
        Assert.Equal(WorkspaceAssociationKind.Inferred, result.Kind); Assert.Equal(Atlas.Id, result.WorkspaceId); Assert.Equal(Atlas.Services[0].Id, result.ServiceId);
        Assert.Contains(result.Evidence, e => e.Code == "MicrosecondCompatibilityInformationalOnly");
    }
    [Fact] public void WorkspaceCanBeKnownWithoutService()
    {
        var result = WorkspaceRules.Attribute(Context with { Claims = [new(Atlas.Id, null, @"node_modules\tool\entry.cjs")] }, Config);
        Assert.Equal(Atlas.Id, result.WorkspaceId); Assert.Null(result.ServiceId); Assert.Equal("WorkspaceOnly", result.Reason);
    }
    [Theory]
    [InlineData(WorkspaceContextStatus.AccessDenied)][InlineData(WorkspaceContextStatus.Exited)][InlineData(WorkspaceContextStatus.IdentityChanged)]
    [InlineData(WorkspaceContextStatus.Collision)][InlineData(WorkspaceContextStatus.Contradictory)][InlineData(WorkspaceContextStatus.Disabled)]
    public void UnavailableOrContradictoryContextNeverInfers(WorkspaceContextStatus status) => Assert.Equal(WorkspaceAssociationKind.Unknown, WorkspaceRules.Attribute(Context with { Status = status }, Config).Kind);
    [Fact] public void ManualAssociationIsExactAndDoesNotSurviveOneTickPidReuse()
    {
        var manual = new ManualWorkspaceAssociation(Identity, Notes.Id, null);
        Assert.Equal(WorkspaceAssociationKind.Explicit, WorkspaceRules.Attribute(Context, Config, manual).Kind);
        var fresh = Context with { Identity = Identity with { CreatedAt = Identity.CreatedAt.AddTicks(1) } };
        Assert.Equal(WorkspaceAssociationKind.Inferred, WorkspaceRules.Attribute(fresh, Config, manual).Kind);
        Assert.Equal(Atlas.Id, WorkspaceRules.Attribute(fresh, Config, manual).WorkspaceId);
    }
    [Fact] public void ManualChoiceShowsObservedContradiction()
    {
        var result = WorkspaceRules.Attribute(Context, Config, new(Identity, Notes.Id, null));
        Assert.Equal(WorkspaceAssociationKind.Explicit, result.Kind); Assert.Contains(result.Evidence, e => e.Code == "ConflictingContext");
    }
    [Theory][InlineData(@"C:\secret\file.cjs")][InlineData(@"..\secret.cjs")]
    public void UnsafeEvidenceIsNotPublished(string path) => Assert.Equal(WorkspaceAssociationKind.Unknown, WorkspaceRules.Attribute(Context with { Claims = [new(Atlas.Id, null, path)] }, Config).Kind);
    [Theory][InlineData(0)][InlineData(1)][InlineData(5)][InlineData(9)]
    public void QuantizationMatchesOnlyDocumentedMicrosecondRepresentation(int remainder)
    {
        var time = DateTimeOffset.UnixEpoch.AddTicks(1234560 + remainder);
        Assert.Equal(remainder == 0 ? "Exact" : "SameUtcMicrosecond", InformationalCreationMatcher.Compare(time, DateTimeOffset.UnixEpoch.AddTicks(1234560)));
    }
    [Fact] public void OneTickAcrossBucketBoundaryIsRejected()
    { Assert.Equal("DifferentUtcMicrosecond", InformationalCreationMatcher.Compare(DateTimeOffset.UnixEpoch.AddTicks(19), DateTimeOffset.UnixEpoch.AddTicks(20))); }
    [Fact] public void ExactNativeIncarnationIsNeverQuantized()
    {
        Assert.False(InformationalCreationMatcher.Matches(Identity, Identity, Identity with { CreatedAt = Identity.CreatedAt.AddTicks(1) }, true, 42, DateTimeOffset.UnixEpoch.AddTicks(1234560)));
        Assert.False(InformationalCreationMatcher.Matches(Identity, Identity, Identity, false, 42, DateTimeOffset.UnixEpoch.AddTicks(1234560)));
    }
    [Theory][InlineData(null)][InlineData("20261116000000.******+000")][InlineData("20260231000000.000000+000")]
    public void MissingOrInvalidCimIsNotAnIdentity(string? value) => Assert.Null(InformationalCreationMatcher.ParseCimCreation(value));
    [Fact] public void OffsetAndMicrosecondsArePreserved() => Assert.Equal(new DateTimeOffset(2026,11,16,10,0,0,TimeSpan.Zero).AddTicks(1234560), InformationalCreationMatcher.ParseCimCreation("20261116110000.123456+060"));
    [Fact] public void PublicEvidenceHasNoRawArgumentFields()
    { string json = JsonSerializer.Serialize(WorkspaceRules.Attribute(Context, Config)); Assert.DoesNotContain("CommandLine", json); Assert.DoesNotContain(@"C:\Dev", json); }
    [Theory][InlineData("Unavailable")][InlineData("DifferentUtcMicrosecond")][InlineData("UnexpectedWmiPrecision")]
    public void AvailableFlagAloneCannotInventTimestampCompatibility(string comparison) =>
        Assert.Equal("IdentityUnverifiable", WorkspaceRules.Attribute(Context with { TimestampComparison = comparison }, Config).Reason);
}
