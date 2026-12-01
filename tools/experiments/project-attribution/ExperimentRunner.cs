using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;

namespace ProcBeacon.AttributionExperiment;

internal static class ExperimentRunner
{
    internal static async Task<object> RunAsync(string node, int repetitions, CancellationToken token)
    {
        using var windowsIdentity = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(windowsIdentity).IsInRole(WindowsBuiltInRole.Administrator);
        if (elevated) throw new InvalidOperationException("E1RequiresNonElevatedContext");
        var fixture = new FixtureCatalog(Path.GetFullPath(Path.Combine(".tools", "e1", "fixtures")));
        List<ScenarioResult> results = [];
        List<CheckResult> checks = [];
        List<OwnedNode> allChildren = [];
        List<bool> restartRecognition = [];
        List<RestartResult> restartResults = [];
        var processCollector = new WindowsProcessCollector();
        using var reader = new WmiContextReader();
        string canary = "E1-ONLY-" + Guid.NewGuid().ToString("N");
        for (int repetition = 1; repetition <= repetitions; repetition++)
        {
            List<OwnedNode> batch = [];
            try
            {
                foreach (var item in fixture.Cases)
                {
                    var child = await OwnedNode.StartAsync(node, item.Path, item.WorkingDirectory, item.Relative, canary);
                    batch.Add(child); allChildren.Add(child);
                }
                for (int index = 0; index < batch.Count; index++)
                {
                    var item = fixture.Cases[index]; var child = batch[index];
                    var basic = await processCollector.CollectAsync(child.Id, token);
                    var image = basic.Items.SingleOrDefault(p => p.Identity == child.Identity);
                    var timer = Stopwatch.StartNew();
                    var context = await reader.ReadAsync(child, token, item.Denied);
                    double elapsed = timer.Elapsed.TotalMilliseconds;
                    var attribution = Attributor.Evaluate(context, fixture.Roots);
                    bool matches = index < 3
                        ? attribution.State == AttributionState.Inferred && attribution.Project == item.Project && attribution.Service == item.Service
                        : attribution.State == AttributionState.Unknown;
                    results.Add(new(repetition, item.Name, item.Denied ? "WindowsNativeWithInjectedMetadataDenial" : "RealWindowsWmi",
                        attribution.State, attribution.Reason, attribution.Project, attribution.Service, attribution.Evidence,
                        context.NativeStable, context.ExactWmiIdentity, context.CreationDeltaTicks,
                        context.NameAvailable, image?.ExecutablePath is not null, context.CommandLineAvailable,
                        context.CreationAvailable, context.ParentPid.HasValue, context.Parent?.Status ?? "NotUsedWithoutTrustedIdentity", matches, elapsed)
                    { Timestamp = context.Timestamp });
                    if (index == 3 || item.Denied)
                    {
                        using var manualValidation = new NativeProbe(child.Id);
                        bool current = manualValidation.Valid && manualValidation.Alive && manualValidation.Read() == child.Identity;
                        var manual = new ManualBinding(child.Identity, item.Project, item.Service);
                        var confirmed = Attributor.Evaluate(context with { NativeStable = current }, fixture.Roots, manual);
                        checks.Add(new($"manual-exact-incarnation-{repetition}-{index}", confirmed.State == AttributionState.Confirmed, "RealNativeIdentityAndExplicitFixtureAssignment"));
                    }
                }
                // Cooperative cancellation checked before query and after actual WMI has returned.
                using (var canceled = new CancellationTokenSource())
                {
                    canceled.Cancel();
                    bool rejected = false;
                    try { _ = await reader.ReadAsync(batch[0], canceled.Token); } catch (OperationCanceledException) { rejected = true; }
                    checks.Add(new($"cancellation-before-query-{repetition}", rejected, "RealReader"));
                }
                using (var canceled = new CancellationTokenSource())
                {
                    bool rejected = false;
                    try { _ = await reader.ReadAsync(batch[0], canceled.Token, beforePublicationForTest: canceled.Cancel); }
                    catch (OperationCanceledException) { rejected = true; }
                    checks.Add(new($"cancellation-before-publication-{repetition}", rejected, "RealWmiWithDeterministicCancellationHook"));
                }
                var first = batch[0];
                using var retained = new NativeProbe(first.Id);
                var oldIdentity = first.Identity;
                await first.DisposeAsync();
                checks.Add(new($"graceful-exit-signaled-{repetition}", !retained.Alive, "RetainedNativeHandle"));
                var exited = await reader.ReadAsync(first, token);
                checks.Add(new($"exited-child-not-requeried-{repetition}", exited.Status == "Exited", "RealExitedFixture"));
                var replacement = await OwnedNode.StartAsync(node, fixture.Cases[0].Path, fixture.Cases[0].WorkingDirectory, false, canary);
                batch.Add(replacement); allChildren.Add(replacement);
                var fresh = await reader.ReadAsync(replacement, token);
                var freshAttribution = Attributor.Evaluate(fresh, fixture.Roots, new(oldIdentity, "notes", "web"));
                bool recognized = freshAttribution.State == AttributionState.Inferred && freshAttribution.Project == "atlas" && freshAttribution.Service == "api";
                restartRecognition.Add(recognized);
                restartResults.Add(new(repetition, freshAttribution.State,
                    freshAttribution.Reason, freshAttribution.Project, freshAttribution.Service, freshAttribution.Evidence,
                    fresh.NativeStable, fresh.ExactWmiIdentity, fresh.Timestamp, recognized));
                checks.Add(new($"restart-new-incarnation-{repetition}", replacement.Identity != oldIdentity && replacement.Id != oldIdentity.ProcessId, "RealRestart"));
                checks.Add(new($"stale-manual-not-confirmed-{repetition}", freshAttribution.State != AttributionState.Confirmed, "RealRestartWithStaleAssignment"));
            }
            finally
            {
                foreach (var child in batch) await child.DisposeAsync();
            }
        }
        bool cleanup = allChildren.All(c => c.CleanupConfirmed);
        string provisional = JsonSerializer.Serialize(new { results, restartResults, checks });
        bool canaryAbsent = !provisional.Contains(canary, StringComparison.Ordinal);
        bool invariants = cleanup && canaryAbsent && checks.All(c => c.Passed) && reader.MaximumConcurrentQueries <= 1;
        var supported = results.Where(r => r.Scenario is "absolute-script" or "registered-local-tool" or "coherent-project-service-manifest-parent").ToArray();
        int falseAttributions = results.Count(r => r.State == AttributionState.Inferred && !r.MatchesGroundTruth)
            + restartResults.Count(r => r.State == AttributionState.Inferred && !r.MatchesGroundTruth);
        bool nativeRecognition = supported.Count(r => r.MatchesGroundTruth) >= Math.Ceiling(supported.Length * .7);
        bool restartGate = restartRecognition.Count(v => v) >= Math.Ceiling(restartRecognition.Count * .8);
        bool negativeGate = results.Where(r => r.Scenario is "relative-script" or "injected-denied-context").All(r => r.MatchesGroundTruth);
        string decision = !invariants || falseAttributions != 0 || !negativeGate ? "NO-GO" : nativeRecognition && restartGate ? "GO P0" : "PIVOT";
        return new
        {
            Experiment = "E1.1", Date = "2026-11-16", Baseline = "e596bf0", Decision = decision,
            Scope = "Only controlled Node fixtures; no user PID scans, network listeners, UI or destructive APIs",
            Elevated = elevated, LogicalProcessors = Environment.ProcessorCount, OsVersion = Environment.OSVersion.Version.ToString(),
            Runtime = Environment.Version.ToString(), Repetitions = repetitions, FixtureChildrenCreated = allChildren.Count,
            NodeVersion = FileVersionInfo.GetVersionInfo(node).ProductVersion,
            CooperativeCleanupConfirmed = cleanup, CanaryAbsentFromPublicReport = canaryAbsent,
            MaximumConcurrentWmiQueries = reader.MaximumConcurrentQueries, reader.CompletedQueryScopes, InvariantsPassed = invariants,
            NativeRecognitionGate = nativeRecognition, RestartRecognitionGate = restartGate, NegativeScenarioGate = negativeGate,
            RestartRecognition = restartRecognition, RestartResults = restartResults,
            FalseAutomaticAttributions = falseAttributions,
            SupportedRecognitionCases = results.Count(r => r.Scenario is "absolute-script" or "registered-local-tool" or "coherent-project-service-manifest-parent"),
            SupportedCasesRecognized = results.Count(r => r.State == AttributionState.Inferred && r.MatchesGroundTruth),
            RegistrationSetup = new { fixture.RegistrationSetupMilliseconds, Kind = "MachineGeneratedFixtureAndTwoRegistrationsNotHumanSetupTime" },
            ExactOnlyShadowSupportedRecognized = supported.Count(r => r.MatchesGroundTruth && r.WmiExactIdentity),
            ExactOnlyShadowRestartRecognized = restartResults.Count(r => r.MatchesGroundTruth && r.WmiExactIdentity),
            Results = results, Checks = checks,
            Limitations = new[] { "Injected denial is not a real OS/PPL denial test", "No real PID reuse induced", "No user study or time-saved measurement", "WMI microsecond compatibility is informational inference, not exact native identity or action authorization", "Sub-microsecond stale WMI timestamp collisions cannot be distinguished from the timestamp alone", "Provider enumeration timeout is not a guaranteed hard cancellation deadline" }
        };
    }
}
