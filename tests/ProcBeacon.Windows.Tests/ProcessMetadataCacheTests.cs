using System.Diagnostics;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;

namespace ProcBeacon.Windows.Tests;

public sealed class ProcessMetadataCacheTests
{
    [Fact]
    public void MachineCapacityIncludesAtLeastTheProcessorsAvailableToThisRuntime() =>
        Assert.True(WindowsProcessorCapacity.GetLogicalProcessorCount() >= Environment.ProcessorCount);

    [Fact]
    public void CacheUsesCreationTimeExpiresAndPreservesDeniedFieldIssues()
    {
        long now = 0; int reads = 0;
        var cache = new ProcessMetadataCache(() => now);
        var identity = new ProcessIdentity(42, DateTimeOffset.UnixEpoch);
        ProcessMetadata Read() { reads++; return new("test", null,
            [new("Process.ExecutablePath", CollectionIssueKind.AccessDenied, "denied", 42, 5)]); }
        var first = cache.Read(identity, Read);
        Assert.Same(first, cache.Read(identity, Read));
        Assert.Single(first.Issues);
        Assert.Equal(1, reads);
        cache.Read(identity with { CreatedAt = identity.CreatedAt.AddSeconds(1) }, Read);
        Assert.Equal(2, reads);
        now = 31 * Stopwatch.Frequency;
        cache.Read(identity, Read);
        Assert.Equal(3, reads);
        cache.Retain(new HashSet<ProcessIdentity>());
        cache.Read(identity, Read);
        Assert.Equal(4, reads);
    }

    [Fact]
    public void UnknownIdentityIsNeverCachedByPidAlone()
    {
        int reads = 0;
        var cache = new ProcessMetadataCache();
        ProcessMetadata Read() { reads++; return new(null, null, []); }
        cache.Read(null, Read); cache.Read(null, Read);
        Assert.Equal(2, reads);
    }
}
