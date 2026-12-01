# WPF design probe

Run from the root of a Windows checkout. Build the production App and pass its Release assembly directory to the probe. Use a new private destination for each render.

~~~powershell
./scripts/dotnet.ps1 build ProcBeacon.sln -c Release
$app = (Resolve-Path src/ProcBeacon.App/bin/Release/net10.0-windows).Path
./scripts/dotnet.ps1 build tools/ProcBeacon.DesignProbe -c Release "-p:AppAssemblyDirectory=$app"
$probe = 'tools/ProcBeacon.DesignProbe/bin/Release/net10.0-windows/ProcBeacon.DesignProbe.dll'
./scripts/dotnet.ps1 $probe --ux-review .tools/review/workspaces-and-views
./scripts/dotnet.ps1 $probe --b7 .tools/review/system
~~~

The explicit modes above render real WPF controls offscreen with synthetic process, endpoint, workspace and performance fixtures. Results include PNGs, a JSON summary and reported binding errors. The first mode covers navigation, inspector, palette and dialogs. The second covers resource details and the combined System overview.

Additional explicit modes in Program.cs exercise ports, processes, search, sessions and load. The default positional mode performs historical performance measurements. Rendering does not test native monitor scaling, keyboard focus, Narrator, installer behavior or first launch. Keep generated output outside version control.
