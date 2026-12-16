# Building and contributing

Build and test (needs the .NET 10 SDK, and the .NET 8/10 runtimes and, on Windows, .NET Framework 4.8 for tests;
elsewhere, select a modern target with `dotnet test IfcHopper.sln -f net8.0` and `-f net10.0`):

```sh
dotnet build IfcHopper.sln
powershell -File tools/FetchTestFixtures.ps1
dotnet test IfcHopper.sln
```

The `net8.0` target serves Rhino 8 running on .NET 8; `net10.0` serves Rhino 8 on .NET 10 and Rhino 9, and `net48` Rhino 8 in .NET Framework mode. The minimum Rhino 8 release comes from the pinned SDK (below), not from the targets. Running the `net8.0` tests requires the .NET 8 runtime, which reached [end of support on November 10, 2026](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/).

`global.json` selects a stable .NET 10 SDK feature band. Use `dotnet restore IfcHopper.sln --force-evaluate` to refresh package lock files after an intentional dependency change, and include the updated files with that change. CI restores in locked mode and treats warnings as errors.

The plugin and SampleBuilder explicitly reference McNeel's Grasshopper SDK
`8.20.25147.11001-rc`, which pins RhinoCommon to the same version. This is the last
published 8.20 SDK package; NuGet marks it unlisted and labels it `-rc`, so keep the
explicit pin rather than choosing the latest listed package. Visual Studio restores
these references through NuGet; installing the full Rhino 8.20 application is not
required to compile. The plugin targets `net8.0;net10.0;net48` and Core `net8.0;net48`; Core tests execute on
.NET 8, .NET 10 and .NET Framework 4.8. The net48 targets compile the same source at the C# language level of the
net8.0 build, so new code must avoid APIs missing from .NET Framework (for example `Math.Clamp`, `double.IsFinite`,
default interface implementations); the net48 build reports them as compile errors.

Compiling against this SDK checks the 8.20 API baseline, which makes Rhino 8.20 the
stated minimum; Yak derives the `rh8_20` distribution tag from it. It does not establish
host loading: the maintainers test the current Rhino 8 and Rhino 9 on Windows, and
earlier Rhino 8 releases and macOS are supported but not tested. `RHINO_SYSTEM_DIR` can
point SampleBuilder at a separate installation; current local host regressions use Rhino 8.37.

### .NET Framework mode (Rhino 8 on Windows)

Rhino 8 on Windows can run on .NET Framework 4.8 instead of modern .NET. Some
Trimble Tekla Live Link setups require it, as Trimble documents for
[Tekla Structures](https://support.tekla.com/ja/help/tekla-structures/not-version-specific/grasshopperteklalink)
and [Tekla Structural Designer](https://support.tekla.com/cs/node/96668). Rhino then
loads IfcHopper's `net48` folder. To switch, run the `SetDotNetRuntime` command in
Rhino 8, choose .NET Framework and restart Rhino; run it again to switch back. For a
single session, start Rhino 8 with the `/netfx` command-line switch instead. Rhino 9
and macOS have no .NET Framework mode.

In this mode every plugin shares one AppDomain and Rhino.exe.config has no binding
redirects. A second copy of a shared library such as System.Memory or
System.Threading.Tasks.Extensions breaks type identity, and whether one loads
depended on load order in testing. The net48 build therefore ships none of the
libraries Rhino 8 provides in its System folder (`RhinoProvidedFrameworkAssemblies`
in IfcHopper.csproj), and `RhinoFrameworkAssemblies` binds every requested version
of them to Rhino's copy. IfcHopper still ships xBIM, ManagedEsent and the
Microsoft.Extensions libraries xBIM uses. Rhino resolves those by name, so a plugin
that loaded a different version first, such as Tekla Live Link, decides which copy
both plugins get. Check IfcHopper together with the other plugins actually used,
and report the Rhino service release, the other plugins and their versions with
any loading error.

The build produces `IfcHopper.gha` in `IfcHopper/bin/<Configuration>/net8.0/`; add that folder to the Grasshopper library paths to load it. The first build automatically downloads the pinned buildingSMART templates in the [developer reference](DEVELOPMENT.md#reference-ifc-43-add2-specification) and verifies their SHA-256 checksum before extraction. No local reference files or manual template setup are required; subsequent builds reuse the ignored cache.

For offline builds, supply a copy of the pinned archive or its extracted XML folder (absolute paths recommended):

```sh
dotnet build IfcHopper.sln -p:PsdArchive="C:/reference/annex-a-psd.zip"
dotnet build IfcHopper.sln -p:PsdDir="C:/reference/annex-a-psd"
```

Use either option. Archives must match the pinned checksum; `PsdDir` embeds XML directly from the supplied folder, whose integrity/provenance is the caller's responsibility. Preserve upstream notices and do not substitute templates from a moving branch. A mirror serving the identical archive can be selected with `-p:PsdUrl=...`.

Contributions are licensed under the same licence as the project.


Rhino 9 development uses IfcHopper/bin/<Configuration>/net10.0/ and the Rhino 9
launch profile. Select the corresponding target framework before debugging.
SampleBuilder requires -f net8.0-windows for Rhino 8 or -f net10.0-windows
for Rhino 9. Keep all framework folders (net8.0, net10.0, net48) together in
distribution packages.
See [packaging](../tools/Package/README.md).

### VS Code launch profiles

Open either the repository folder (grasshopper-code) or its IfcHopper project
folder in VS Code. Both include matching launch/tasks configurations. In Run and
Debug, choose "Rhino 9 - GH1" and press F5. This builds Debug/net10.0 and passes
that exact directory to RHINO_PACKAGE_DIRS before starting Rhino 9 with GH1.
"Rhino 8 - GH1" builds and loads Debug/net8.0 instead. Restart an already running
Rhino to pick up changed environment variables. Avoid other installed copies of
IfcHopper while debugging.

The previous project-folder VS Code configuration only launched Rhino 8 and
pointed at bin/Debug, rather than an explicit framework output. The Visual Studio
launchSettings profiles do not replace VS Code's separate launch.json profiles.

### Visual Studio launch profiles

Use "Rhino 8 - netcore" or "Rhino 9 - netcore" and build both target frameworks.
Both profiles set RHINO_PACKAGE_DIRS to bin/<Configuration>, the parent of the
net8.0 and net10.0 folders. Rhino selects the folder matching its active runtime.
Rhino 8.36+ uses .NET 10 by default, so a Rhino 8 profile restricted to net8.0 can
build successfully yet leave IfcHopper undiscovered. Earlier supported Rhino 8
versions use the net8.0 build. See McNeel's [runtime guide](https://developer.rhino3d.com/guides/rhinocommon/moving-to-dotnet-core/)
and [multi-target package layout](https://developer.rhino3d.com/guides/yak/creating-a-multi-targeted-rhino-plugin-package/).
Select the matching framework in Visual Studio for debugging (.NET 10 for current
Rhino 8 and Rhino 9). Stop debugging and restart Rhino after changing profiles;
reload the project if Visual Studio retains the old settings.

Before building or switching profiles, close Rhino instances that loaded the
development output. Grasshopper keeps the plugin and its dependencies loaded until
Rhino exits, so rebuilding can fail with MSB3021/MSB3027 or "file is being used by
another process". Building the solution builds both frameworks: an open Rhino 9
can therefore block a build started for the Rhino 8 launch profile too. Stop the
debugging session and check that Rhino has exited before rebuilding.

To compile just one host target from a terminal, use:

```sh
dotnet build IfcHopper/IfcHopper.csproj -f net8.0
dotnet build IfcHopper/IfcHopper.csproj -f net10.0
dotnet build IfcHopper/IfcHopper.csproj -f net48
```

To load the net48 build during development, start Rhino 8 with `/netfx` and set
RHINO_PACKAGE_DIRS to bin/<Configuration> (Rhino selects net48) or to its net48 folder.
