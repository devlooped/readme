# AGENTS.md

## Purpose

`Readme` is a development dependency NuGet package that, for packable projects:

1. Auto-packs a project `readme.md` / `$(PackageReadmeFile)` (opt-out: `PackReadme=false`).
2. Resolves `<!-- include ... -->` directives at pack time (local, nested, `#fragment`, HTTP(S)).
3. Applies `$token$` replacements and expands GitHub relative URLs (opt-out: `ReadmeExpandGitHubUrls=false`).
4. Writes the processed readme under `$(BaseIntermediateOutputPath)` and packs **that** file.

Compatible with both SDK Pack and NuGetizer. Does not require NuGetizer.

## Layout

| Path | Role |
|------|------|
| `src/Readme/IncludesResolver.cs` | Pure include-resolution logic (ported from NuGetizer) |
| `src/Readme/TokenReplacer.cs` | Pure `$token$` replacement + placeholder discovery |
| `src/Readme/GitHubUrlExpander.cs` | Pure relative-link expansion via Markdig (ported from NuGetizer) |
| `src/Readme/ProcessPackageReadme.cs` | MSBuild task: includes + tokens + GitHub URLs (no unknown-token warn) |
| `src/Readme/ReplacePackageTokens.cs` | MSBuild task: tokens in arbitrary files (RDM001 on unknown) |
| `src/Readme/build/Readme.props` | Defaults: `PackReadme`, `ReadmeExpandGitHubUrls` |
| `src/Readme/build/Readme.targets` | Auto-pack, `CollectReplacementTokens`, `ProcessPackageReadme`, task UsingTasks |
| `src/Readme/buildTransitive/*` | Re-exports `build/` for transitive imports |
| `src/Readme/buildMultiTargeting/*` | Re-exports `build/` for the outer build of multi-targeted projects |
| `src/ILRepack.targets` | Merges Markdig into `build/Readme.dll` |
| `src/Tests/` | Unit tests on fixtures + SDK Pack / NuGetizer pack scenario tests |

## Design notes

- **Intermediate path packing**: after include expansion, the packed source is always `$(BaseIntermediateOutputPath)$(PackageReadmeFile)` so both pack engines consume identical content.
- **Dual hooks**: include processing always runs before `GenerateNuspec` / `_GetPackageFiles` (SDK Pack) and `GetPackageContents` (NuGetizer, through `RetargetNuGetizerProcessedReadme`, which rewrites `@(PackageFile)` after NuGetizer inference because inference keys off project-directory identity, not intermediate paths).
- **Multi-targeting**: NuGet imports `build/` / `buildTransitive/` only in inner (per-TFM) builds and `buildMultiTargeting/` only in the outer build. SDK Pack packs in the outer build, so its hooks run there once. NuGetizer infers contents in each inner build (its outer `GetPackageContents` only collects them), so `RetargetNuGetizerProcessedReadme` skips `IsCrossTargetingBuild` and every inner build processes into the same intermediate file; `ProcessPackageReadme` writes only changed content, swapping it in with retries, so parallel inner builds don't clash.
- **Warnings not errors**: missing includes / anchors call `Log.LogWarning` and leave markers in place.
- **` ```exclude ` fences**: includes inside fenced code blocks with language `exclude` are left literal (for documenting include syntax).
- **Fragment resolution**: explicit `<!-- #fragment -->` pairs win (placement controls whether a section title is included); otherwise GitHub heading auto-anchors match and **include the heading line** (e.g. `## Usage` for `#usage`).
- **Token replacement**: after includes, `$token$` placeholders are replaced via `@(PackageReplacementToken)` (official NuGet: Id/Version/Author/Title/Description/Copyright/Configuration; plus Authors and Product; consumer-extensible). Case-insensitive names; **last value wins** for duplicates (never fails). Same item name as NuGetizer for coexistence; newer NuGetizers can adopt this model.
- **`CollectReplacementTokens`**: populates default `@(PackageReplacementToken)` items. Depend on it before using tokens. Consumers add items anytime; `AfterTargets="CollectReplacementTokens"` to remove/replace defaults; `$(CollectReplacementTokensDependsOn)` / `BeforeTargets` for pre-work.
- **`ProcessPackageReadme`**: pack-time target (`DependsOnTargets=CollectReplacementTokens;$(ProcessPackageReadmeDependsOn)`) runs the process task then retargets pack items to the intermediate file. Does **not** warn on leftover `$token$` (readme may document that syntax). Target-time `Update`/`Remove` must use `%(Identity)` + a `Condition` (or Remove of a filtered item list); `Update="path"` matches every `None`/`Content` item on Unix and clears `Pack` on license files (NU5030).
- **`ReplacePackageTokens`**: public task for arbitrary InputFile→OutputFile replacement with `Tokens="@(PackageReplacementToken)"`. Emits **RDM001** for remaining unknown placeholders (suppress via `NoWarn`). Suitable for incremental targets (`Inputs`/`Outputs`).
- **GitHub relative URLs**: after tokens, relative Markdown links/images are rewritten to `https://raw.githubusercontent.com/{owner}/{repo}/{commit}/…` when `ReadmeExpandGitHubUrls` is true (default), `RepositoryUrl` is a github.com absolute URL, and a commit is available (`RepositoryCommit` → `RepositorySha` → `SourceRevisionId`). Auto-skips otherwise. Opt out with `ReadmeExpandGitHubUrls=false`. Uses Markdig `LinkInline` + `NormalizeRenderer` (same as NuGetizer).
- **ILRepack Markdig**: Markdig and its polyfill deps are internalized into `build/Readme.dll` so the package ships a single task assembly (no satellite DLLs under `build/`).
- **Package layout**: development dependency (`DevelopmentDependency=true`); task DLL + props/targets under `build/` (and `buildTransitive/`). Primary output is not under `lib/` (`IncludeBuildOutput=false`).
- **Self-private asset** (NuGetizer pattern): `build/Readme.targets` does `<PackageReference Update="Readme" PrivateAssets="all" Pack="false" />`, so NuGetizer (which reads `@(PackageReference)` at pack time) never emits Readme as a dependency. SDK Pack takes dependencies from `project.assets.json`, written by a restore that never imports package targets (`ExcludeRestorePackageImports`), so SDK Pack consumers must set `PrivateAssets="all"` (documented in `readme.md`; `dotnet add package` / VS add it because the package is a `developmentDependency`).
- **Self-pack caveat**: this repo’s `Directory.Build.targets` matches None items with Filename `readme` case-insensitively, which also hits `Readme.props` / `Readme.targets`. `FixBuildPackagePaths` in `Readme.csproj` restores correct `PackagePath` values before NuGetizer packs the package itself.
- **PackReadme=false**: `PackageReadmeFile` is inferred only in targets (after the project file). When `PackReadme=false`, evaluation-time and pre-pack targets clear `PackageReadmeFile` and set Pack=false on readme items so SDK Pack does not hit NU5039.

## Non-goals (not ported from NuGetizer)

- License-file include/token processing, analyzer diagnostics for missing readme.

<!-- exclude -->
