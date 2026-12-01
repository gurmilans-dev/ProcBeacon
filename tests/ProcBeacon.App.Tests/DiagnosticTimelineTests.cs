using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;
namespace ProcBeacon.App.Tests;
public sealed class DiagnosticTimelineTests
{
    internal static readonly DateTimeOffset Epoch = DateTimeOffset.UtcNow.AddMinutes(-10);
    internal static PortSnapshot Snapshot(int second, PortEntry[] entries, bool complete = true) =>
        new(entries, [], Epoch.AddSeconds(second), Epoch.AddSeconds(second).AddMilliseconds(1), endpointsComplete: complete);
    [Fact] public void ConsecutiveCompleteInventoriesObserveChangesWithoutCallingThemCrashes()
    {
        var timeline = new DiagnosticTimeline(); var endpoint = Samples.Entry();
        timeline.Observe(new(1, 1, MonitorState.Complete, Snapshot(1, [endpoint])));
        timeline.Observe(new(2, 2, MonitorState.Complete, Snapshot(2, [endpoint with { Endpoint = endpoint.Endpoint with { State = (TcpState)1337 } }])));
        timeline.Observe(new(3, 3, MonitorState.Complete, Snapshot(3, [])));
        Assert.Contains(timeline.Events, e => e.Kind == DiagnosticEventKind.TcpStateChanged && e.Detail.Contains("1337"));
        Assert.Single(timeline.Events, e => e.Kind == DiagnosticEventKind.EndpointNotObserved && e.Confidence == DiagnosticConfidence.Observed);
        Assert.Null(timeline.Observation(endpoint));
    }
    [Theory]
    [InlineData(MonitorState.Paused)] [InlineData(MonitorState.Error)] [InlineData(MonitorState.Stopped)]
    public void PauseErrorAndStopDoNotInventDisappearances(MonitorState state)
    {
        var timeline = new DiagnosticTimeline();
        timeline.Observe(new(1, 1, MonitorState.Complete, Snapshot(1, [Samples.Entry()])));
        timeline.Observe(new(2, 2, state));
        timeline.Observe(new(3, 3, MonitorState.Complete, Snapshot(3, [])));
        Assert.Contains(timeline.Events, e => e.Confidence == DiagnosticConfidence.Gap);
        Assert.DoesNotContain(timeline.Events, e => e.Kind == DiagnosticEventKind.EndpointNotObserved);
    }
    [Fact] public void PartialSnapshotsNeverDeduceAnExitAndRepeatedCachedFramesDoNotCreateEvents()
    {
        var timeline = new DiagnosticTimeline(); var initial = Snapshot(1, [Samples.Entry()]);
        timeline.Observe(new(1, 1, MonitorState.Complete, initial));
        timeline.Observe(new(2, 2, MonitorState.Complete, initial)); Assert.Single(timeline.Events);
        timeline.Observe(new(3, 3, MonitorState.Partial, Snapshot(3, [], false)));
        timeline.Observe(new(4, 4, MonitorState.Complete, Snapshot(4, [])));
        Assert.DoesNotContain(timeline.Events, e => e.Kind == DiagnosticEventKind.EndpointNotObserved);
        timeline.Observe(new(5, 5, MonitorState.Complete, Snapshot(5, [Samples.Entry()])));
        Assert.Equal(DiagnosticConfidence.Observed, timeline.Events.Last().Confidence);
    }
    [Fact] public void NativeIncarnationsAreDifferentEvenWhenPidIsReused()
    {
        var timeline = new DiagnosticTimeline(); var old = Samples.Entry();
        var fresh = old with { Process = old.Process! with { CreatedAt = old.Process!.CreatedAt!.Value.AddTicks(1) } };
        timeline.Observe(new(1, 1, MonitorState.Complete, Snapshot(1, [old])));
        timeline.Observe(new(2, 2, MonitorState.Complete, Snapshot(2, [fresh])));
        var change = Assert.Single(timeline.Events, e => e.Kind == DiagnosticEventKind.ProcessChanged);
        Assert.Equal(fresh.Process!.Identity, change.Identity); Assert.Equal(DiagnosticConfidence.Observed, change.Confidence);
        timeline.Observe(new(3, 3, MonitorState.Complete, Snapshot(3, [fresh with { Process = null }])));
        Assert.Equal(DiagnosticConfidence.Uncertain, timeline.Events.Last().Confidence);
        Assert.DoesNotContain(timeline.Events, e => e.Kind == DiagnosticEventKind.EndpointNotObserved);
    }
    [Fact] public void HistoryAndEndpointMemoryAreBoundedAndStaleUpdatesAreIgnored()
    {
        var timeline = new DiagnosticTimeline(); var endpoint = Samples.Entry();
        for (int i = 1; i <= 6000; i++)
            timeline.Observe(new(i, i, MonitorState.Complete, Snapshot(1, [endpoint with { Endpoint = endpoint.Endpoint with { State = i % 2 == 0 ? TcpState.Listen : TcpState.Established } }])));
        // Distinct timestamps below exercise the ring; cached timestamps above exercise deduplication.
        Assert.Single(timeline.Events);
        var basis = DateTimeOffset.UtcNow;
        for (int i = 6001; i <= 12010; i++)
            timeline.Observe(new(i, i, MonitorState.Complete, new([endpoint with { Endpoint = endpoint.Endpoint with { State = i % 2 == 0 ? TcpState.Listen : TcpState.Established } }], [], basis.AddMilliseconds(i), basis.AddMilliseconds(i))));
        Assert.Equal(DiagnosticTimeline.EventLimit, timeline.Events.Count);
        Assert.True(timeline.Events.Zip(timeline.Events.Skip(1)).All(p => p.First.Id < p.Second.Id));
        var many = Enumerable.Range(1, 3000).Select(i => Samples.Entry(i)).ToArray();
        timeline.Observe(new(13000, 13000, MonitorState.Partial, new(many, [], basis.AddMinutes(1), basis.AddMinutes(1))));
        Assert.True(timeline.Limited); Assert.Equal(DiagnosticTimeline.EndpointLimit, timeline.TrackedEndpoints);
        int count = timeline.Events.Count;
        timeline.Observe(new(1, 1, MonitorState.Complete, Snapshot(2, []))); Assert.Equal(count, timeline.Events.Count);
        timeline.Observe(new(14000, 14000, MonitorState.Complete, new([], [], basis.AddHours(1), basis.AddHours(1))));
        Assert.All(timeline.Events, e => Assert.True(e.At >= basis.AddMinutes(30)));
    }
}
