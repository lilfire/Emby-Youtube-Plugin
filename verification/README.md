# Regression guide

Run these commands from the repository root in a dedicated checkout. Use the
.NET 8 SDK, PowerShell and the .NET 6 targeting pack. Building may restore
NuGet dependencies. Provider tests use synthetic inputs and do not need API
keys, accounts, a running server or downloaded videos.

## Commands

| Scope | Command |
| --- | --- |
| Release build | `dotnet build Emby-Youtube-Plugin.sln -c Release` |
| Build, watch state, playback, profiles, metadata and incremental cache | `./verification/Run-Regression.ps1 -Quick` |
| Standard component regression including recovery and access checks | `./verification/Run-Regression.ps1` |
| Include the longer job, process and storage tests | `./verification/Run-Regression.ps1 -IncludeStress` |
| Stress checks alone | `./verification/FollowUp/G/Run-G.ps1` |

On Windows, invoke the script with `powershell.exe -NoProfile -File` if
running from another shell. The test programs are console executables and
fail the run on a nonzero exit code. A solution build alone does not run them.

For the most complete offline comparison, supply a trusted DLL from a previous
checkout and the system directory of Emby Server 4.10.1.0 for Windows.

```powershell
./verification/Run-Regression.ps1 -IncludeStress `
    -BaselinePlugin $previousDll `
    -ServerSystem $embySystem `
    -DashboardPath (Join-Path $embySystem 'dashboard-ui')
```

The paths are optional and resolved from the caller's current directory.
The baseline check loads code from the specified DLL. Use a trusted build
with the same embedded resources and line endings. Builds from before the
text-only Setup Guide include a retired image service and seven extra PNGs,
so a strict comparison across that change will fail. Omit `-BaselinePlugin`
when checking the new guide against Emby alone.

To reproduce the [original refactor comparison](Regression/REPORT.md), run
the script at `94cb730` against a baseline built in a separate worktree at
`184ddab`. Build the baseline `Emby.YouTubePlugin.csproj` directly because
that revision's solution omits the event adapter.

- `-BaselinePlugin` compares exported types and members, manifest names and
  non-DLL resource bytes. With `-DashboardPath` it also compares the output of
  six dashboard transformations.
- `-DashboardPath` runs the item details patch, including repeated application
  and an unsupported module shape.
- `-ServerSystem` runs [the native assembly check](Regression/Invoke-EmbySmoke.ps1)
  in a separate process. It copies just the selected Emby assemblies to a
  unique temporary directory. It tests dispatcher wiring, missing hooks,
  page aliases and simulated identities. No daemon is started.
- `-IncludeStress` runs [G Closure](FollowUp/G/Closure/Program.cs) with synthetic
  media tools and HTTP. It exercises timeouts, process termination, queue
  fairness, concurrent saves and storage limits. Allow several minutes.

## What each suite covers

| Area | Suite |
| --- | --- |
| Watch state, Home, playback, device rules and checkpoint persistence | [WatchState](WatchState/Program.cs) |
| Profiles, keys, virtual catalog, quota, cache, revision checks and transfer leases | [PersonalYouTubeStore](PersonalYouTubeStore/Program.cs) |
| Native discovery, inventory, refresh waits and owner boundaries | [Coverage](FollowUp/A/Coverage/Program.cs), [Probe](FollowUp/PrivateInventory/Program.cs) |
| Outbound payloads, live references and Sync provenance | [Outbound](FollowUp/B/Outbound/Program.cs), [LiveHistory](FollowUp/B/LiveHistory/Program.cs), [Provenance](FollowUp/B/Provenance/Program.cs) |
| Journal, publication, account cleanup and process interruption | [E](FollowUp/E/Program.cs), [F](FollowUp/F/Program.cs), [CrashRecovery](FollowUp/PrivateInventory/CrashRecovery/Program.cs) |
| Retry policy and quota exhaustion | [Uploads](FollowUp/G/Uploads/Program.cs) |
| Settings validation and Harmony behavior | [Validation](FollowUp/I/Program.cs), [J](FollowUp/J/Program.cs) |
| Metadata reader ordering and private scopes | [MetadataChecks](FollowUp/NextFive2/MetadataChecks/Program.cs), [ScopeChecks](FollowUp/NextFive2/ScopeChecks/Program.cs) |

## Reading the result

Each run writes logs and a summary under `verification/bin/regression-<id>/`.
The summary records selected options, completed steps, failures and the plugin
SHA-256. Some suites also write their own evidence under their project-local
`bin` directory. Check the exit code before using the summary. Avoid simultaneous
runs in one checkout because builds and a few project-local output files are shared.

Historical reports in FollowUp describe the named commits and environments.
Some scripts there require an isolated server, a specific test volume or a
frozen build. The old G reproducer is preserved in [the earlier revision](https://github.com/lilfire/Emby-Youtube-Plugin/tree/184ddab/verification/FollowUp/G).
Its checks expected failures that the active Closure tests now guard against.
The [refactor test report](Regression/REPORT.md) records the exercised scope.
