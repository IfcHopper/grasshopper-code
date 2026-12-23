# Releasing

How an IfcHopper release is made. What each release contains is in the [Release plan](DEVELOPMENT.md#release-plan); the rules for component inputs and outputs are in [Compatibility after 1.0](DEVELOPMENT.md#compatibility-after-10).

## Versions

- Semantic versions: `1.0.0-beta.1`, `1.0.0-beta.2`, … then `1.0.0`, `1.1.0`, …
- Each release is a git tag `vX.Y.Z[-beta.N]` on `main` with a GitHub Release; betas are marked as pre-release.
- A fix for an older release while `main` has moved on gets a `release/X.Y` branch from its tag.

## Steps

1. **Scope and version.** Merge accepted issue fixes into `main` through PRs. Keep individual fixes independent of the release version bump; set `<Version>` in `IfcHopper/IfcHopper.csproj` only when preparing the release candidate. Grasshopper shows it in full (`IfcHopperInfo.AssemblyVersion`). Track remaining work in [BETA2.md](BETA2.md).
2. **Check.** All must pass:

   ```sh
   dotnet build IfcHopper.sln -c Release
   powershell -File tools/FetchTestFixtures.ps1
   dotnet test IfcHopper.sln -c Release --no-build
   # Regenerate and solve the samples against the Release build, in Rhino 8 and in Rhino 9:
   dotnet run --project tools/SampleBuilder -f net8.0-windows -- --configuration Release
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-runtime-messages
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-custom-preview
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-cut-bodies
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-profiles
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-solids
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-geometry
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-added-parameters
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-alignments
   dotnet run --project tools/SampleBuilder -f net10.0-windows -- --configuration Release --check-alignment-views
   ```

   The [CI workflow](../.github/workflows/ci.yml) runs the build, the fixture fetch and the Core tests on every pull request and push to `main`, and compiles SampleBuilder and IconRenderer; it has no Rhino, so the SampleBuilder runs stay manual. SampleBuilder prints the path of the plugin it loaded; confirm it is `IfcHopper/bin/Release/<framework>`. Without `--configuration Release` it loads the Debug build, which may be stale. After packaging (step 4), repeat the checks against the extracted ZIP by setting `IFCHOPPER_PLUGIN_DIR` to its `IfcHopper/net8.0` (Rhino 8) or `IfcHopper/net10.0` (Rhino 9) folder; see [samples](../samples/README.md#regenerating).

   Commit intentional regenerated sample changes. External fixtures come only from the pinned public buildingSMART specification-models repository; never require private manual-testing models. Record skipped tests; do not describe them as passed. For blocked template downloads, use the [offline build procedure](BUILDING.md) and record source/version. Check a fresh build cache as well as an incremental build.
3. **Prepare docs and notes** using the workflow below, including changed parameter icons/visibility, samples downloads, highlights, installation, compatibility/migrations, known issues and bug reporting. Validate the docs build before release; publish in coordination with the release.
4. **Package and validate:** `powershell -File tools/Package/Package.ps1` builds in Release and writes `artifacts/IfcHopper-<version>.zip`: an `IfcHopper` folder with the plugin and its DLLs (no `.pdb`), `LICENSE.txt`, `INSTALL.txt` and `THIRD-PARTY-NOTICES.txt` (from `tools/Package/`). Update notices for dependency changes. Inspect archive contents and embedded version; exclude host assemblies and stale outputs. Test the ZIP in a clean installation on Windows with the current Rhino 8 and Rhino 9: loading, solving, preview, bake, save/reopen, undo, update/uninstall. macOS and earlier Rhino 8 releases are supported but not tested by the maintainers; list them as untested rather than as release gates. Record actual coverage and outstanding limits. Close Rhino before rebuilding loaded DLLs.
5. **Freeze and tag only after validation.** Commit all intended release changes, merge into `main`, confirm a clean working tree, and build the final packages from that exact commit, in a fresh clone (see [Check the hashes by rebuilding](#check-the-hashes-by-rebuilding)). If the commit changes, repeat affected checks and packaging. Then tag and push: `git tag v1.0.0-beta.2`, `git push origin main v1.0.0-beta.2`. Never move an already published tag to repair a release.
6. **Publish** a GitHub Release for that tag: title `IfcHopper <version>`, prepared notes and the validated ZIP attached; mark betas as pre-release. Verify the release and its downloadable ZIP first; then push the prepared docs to deploy them immediately afterward. Confirm the deployment and sample ZIP download. Tagging/publication require explicit release authorization, not merely successful local checks.

## Check the hashes by rebuilding

`tools/Package/Distribute.ps1` gives byte-identical ZIP, Yak and samples packages each time it runs on the same commit, in any folder. To check a release made after 1.0.0-rc.1, rebuild it from its tag and compare the printed SHA-256 hashes with the published ones:

```powershell
git clone -c core.autocrlf=true --branch v<version> https://github.com/IfcHopper/grasshopper-code.git ifchopper-check
cd ifchopper-check
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Package/Distribute.ps1
```

- Use the same .NET SDK (`dotnet --version`) and Rhino 9 Yak version as the release, and Windows PowerShell as above; other versions can compile or compress differently. Record the SDK and Yak versions with the hashes.
- Use a fresh clone with the line endings set above. Source checksums are part of the assemblies, so files with other line endings, or uncommitted changes, change the hashes. The script warns about uncommitted changes.
- The commit hash is part of the assemblies, so every commit gives different packages, even when only documentation changed. Hashes therefore cannot be written into the tagged commit itself; record them in the GitHub release.
- The packaged `IfcHopper.gha` and `IfcHopper.Core.dll` are identical to those in `IfcHopper/bin/Release/<framework>/` after `dotnet build IfcHopper.sln -c Release` on the same commit.
- Releases up to 1.0.0-rc.1 cannot be checked this way: their packages contain build times and the path of the build folder.

## Docs

The [docs site](https://github.com/IfcHopper/grasshopper-documentation) is a Docusaurus site, deployed by GitHub Actions on every push to its `main`. Clone it next to this repository (`../grasshopper-documentation`).

- `docs/` is the current IfcHopper version, served at the site root and labelled by `versions.current.label` in `docusaurus.config.js` (now `v1.0-beta`). Older versions are frozen in `versioned_docs/` (`0.1`, IfcHopperShell).
- `docs/components/` and `static/img/components/` are **generated** from the plugin; never edit them by hand:

  ```sh
  dotnet run --project tools/SampleBuilder -f net8.0-windows -- --docs ../grasshopper-documentation
  ```

- The [Work with alignments](https://github.com/IfcHopper/grasshopper-documentation/blob/docs/alignments/docs/getting-started/alignments.md) guide has generated definitions, IFC file and images: `--guide-images ../grasshopper-documentation` writes them to `static/files/getting-started-alignment*` and `static/img/getting-started/alignment-*`. Headless Rhino has no display to capture, so the run writes the previews of the plan, profile and 3D views to `%TEMP%\ifchopper-guide-views\*.3dm`; then run [GuideViewCapture.csx](../tools/SampleBuilder/GuideViewCapture.csx) in the script editor of a new Rhino 9 document (set `SITE` first). It draws them as the components do and writes `alignment-4-plan.png`, `-profile.png` and `-3d.png`. Its IFC text is copied by hand from the written files, which the run also leaves in the temporary folder.
- The other pages (introduction, getting started, how it works, samples) are written by hand.
- The samples download is `static/files/ifchopper-samples-<version>.zip`: the `.gh`, `.3dm`, `README.md` and `ifc/` of `samples/`, in an `IfcHopper samples` folder. The local distribution script creates it under `artifacts/` and prints its SHA-256 hash. Replace the site download when the samples change and update the link on the samples page.
- Check with `npm ci` and `npm run build` (fails on broken links), preview with `npm start`, then push.

## Release 1.0

- Version `1.0.0`, a normal (not pre-release) GitHub Release.
- Docs: set `versions.current.label` to `v1.0` and update the beta wording (introduction notice, samples zip name).
- When 1.1 development starts, freeze 1.0 in the docs with `npm run docusaurus docs:version 1.0`.
- From 1.0 on, component inputs and outputs follow [Compatibility after 1.0](DEVELOPMENT.md#compatibility-after-10).

## Release 1.2

- Version `1.2.0`; [release notes](RELEASE_NOTES.md#120), whose Validation section is completed with the release checks.
- The version in `IfcHopper/IfcHopper.csproj` is still 1.1.0, so the packages are named after it (`IfcHopper-1.1.0.zip`): set it first.
- Docs: 1.2 is developed in `docs/` (labelled Unreleased) on a branch of the docs site; at release, freeze it with `npm run docusaurus docs:version 1.2` and make it `lastVersion`. The samples download becomes `ifchopper-samples-1.2.0.zip`, with sample 20.
- Getting-started guides: `--guide-files ../grasshopper-documentation` upgrades the old components in `static/files/getting-started-{create,edit,delete}.gh` (it writes back only the files it changed). It also writes the create guide's file after each of its steps 1 to 9, then the edit and delete files, to `%TEMP%\ifchopper-guide-files\` and copies the last create file to `static/files/getting-started.ifc`. The listings in the three guides are copied from those files by hand, shortened where the guides say so.

## Release 1.1

- Version `1.1.0`, a normal GitHub Release; [release notes](RELEASE_NOTES.md#110).
- Docs: the `docs/alignments` branch of the docs site holds the 1.1 pages, including the [Work with alignments](https://ifchopper.github.io/grasshopper-documentation/getting-started/alignments) guide. 1.1 is frozen with `npm run docusaurus docs:version 1.1`, added to `versions` and made `lastVersion` in `docusaurus.config.js`; the samples download is `ifchopper-samples-1.1.0.zip`.
- Patch releases of 1.1 update `versioned_docs/version-1.1` (generate the component pages into `docs/` and copy the changed ones).
