namespace ProcBeacon.AttributionExperiment;

internal sealed class FixtureCatalog
{
    internal string RunDirectory { get; }
    internal IReadOnlyList<ProjectRoot> Roots { get; }
    internal IReadOnlyList<(string Name, string Path, string WorkingDirectory, bool Relative, bool Denied, string Project, string Service)> Cases { get; }
    internal double RegistrationSetupMilliseconds { get; }
    internal FixtureCatalog(string root)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        RunDirectory = Path.Combine(root, Guid.NewGuid().ToString("N"));
        string atlas = Path.Combine(RunDirectory, "Atlas project Ω"), notes = Path.Combine(RunDirectory, "Notes project Ω");
        string api = Path.Combine(atlas, "apps", "api"), web = Path.Combine(atlas, "apps", "web"), notesWeb = Path.Combine(notes, "services", "web");
        foreach (string path in new[] { atlas, notes, api, web, notesWeb }) Directory.CreateDirectory(path);
        foreach (string path in new[] { atlas, notes }) File.WriteAllText(Path.Combine(path, "package.json"), "{\"name\":\"same-fixture-name\"}");
        string tool = Path.Combine(web, "node_modules", "e1-fixture-tool", "bin", "tool.cjs");
        Directory.CreateDirectory(Path.GetDirectoryName(tool)!);
        string scriptA = Path.Combine(api, "server.cjs"), scriptB = Path.Combine(notesWeb, "server.cjs");
        foreach (string file in new[] { scriptA, tool, scriptB }) File.WriteAllText(file, OwnedNode.Script);
        Roots = [new("atlas", atlas, [new("api", api), new("web", web)]), new("notes", notes, [new("web", notesWeb)])];
        Cases = [
            ("absolute-script", scriptA, api, false, false, "atlas", "api"),
            ("registered-local-tool", tool, web, false, false, "atlas", "web"),
            ("coherent-project-service-manifest-parent", scriptB, notesWeb, false, false, "notes", "web"),
            ("relative-script", scriptA, api, true, false, "atlas", "api"),
            ("injected-denied-context", scriptB, notesWeb, false, true, "notes", "web")
        ];
        RegistrationSetupMilliseconds = timer.Elapsed.TotalMilliseconds;
    }
}
