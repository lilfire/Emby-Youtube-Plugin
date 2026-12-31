# Regression guide

Run these commands from the repository root in a dedicated checkout. Use the
.NET 8 SDK, PowerShell and the .NET 6 targeting pack. Building may restore
NuGet dependencies. Provider tests use synthetic inputs and do not need API
keys, accounts, a running server or downloaded videos.

## GitHub Actions

[CI](../.github/workflows/ci.yml) runs for pull requests targeting `main`,
pushes to `main` and manual runs. The [draft workflow](../.github/workflows/release.yml)
calls the same jobs on the selected commit.

- Ubuntu builds the solution and runs WatchState.
- Windows checks the pinned native contracts and runs the settings tests
  in headless Edge. It builds a candidate in a separate checkout, exercises
  the package verifier, and runs the full offline suite with `-IncludeStress`
  and `-BaselinePlugin`. The packaged and tested DLL hashes must match.
- Download `test-results-*` from a run for logs and test results (7 days).
  The Windows job also retains `preview-*` for 14 days on success.
  Check both jobs before using an artifact.

The hosted jobs do not install Emby, contact YouTube or need deployment
credentials. Use the optional local server and dashboard paths below to
exercise the native assemblies and Web transformations.

## Commands

| Scope | Command |
| --- | --- |
| Release build | `dotnet build Emby-Youtube-Plugin.sln -c Release` |
| Build, watch state, playback, profiles, metadata and incremental cache | `./verification/Run-Regression.ps1 -Quick` |
| Standard component regression including recovery and access checks | `./verification/Run-Regression.ps1` |
| Include the longer job, process and storage tests | `./verification/Run-Regression.ps1 -IncludeStress` |
| Stress checks alone | `./verification/Run-Stress.ps1` |

On Windows, invoke the script with `powershell.exe -NoProfile -File` if
running from another shell. The test programs are console executables and
fail the run on a nonzero exit code. A solution build alone does not run them.

For the full offline comparison, use a trusted second build of the same
preview and the system directory of Emby Server 4.10.1.0 for Windows.

```powershell
./verification/Run-Regression.ps1 -IncludeStress `
    -BaselinePlugin $previewDll `
    -ServerSystem $embySystem `
    -DashboardPath (Join-Path $embySystem 'dashboard-ui')
```

The paths are optional and resolved from the caller's current directory.
The baseline check loads code from the specified DLL. Use a trusted build
from the same commit with the same embedded resources and line endings.

- `-BaselinePlugin` compares exported types and members, manifest names and
  non-DLL resource bytes. With `-DashboardPath` it also compares the output of
  six dashboard transformations.
- `-DashboardPath` checks the build identifier in module URLs, applies all six
  dashboard patches twice and checks an unsupported item module.
- `-ServerSystem` runs [the native assembly check](Regression/Invoke-EmbySmoke.ps1)
  in a separate process. It copies just the selected Emby assemblies to a
  unique temporary directory. It tests dispatcher wiring, missing hooks,
  settings pages and simulated identities. No daemon is started.
- `-IncludeStress` runs [Stress](Suites/Stress/Program.cs) with synthetic
  media tools and HTTP. It exercises timeouts, process termination, queue
  fairness, concurrent saves and storage limits. Allow several minutes.

## What each suite covers

| Area | Suite |
| --- | --- |
| Watch state, Home, playback, device rules and checkpoint persistence | [WatchState](WatchState/Program.cs) |
| Profiles, keys, virtual catalog, quota, cache, revision checks and transfer leases | [PersonalYouTubeStore](PersonalYouTubeStore/Program.cs) |
| Native discovery, inventory, refresh waits and owner boundaries | [Coverage](Suites/Coverage/Program.cs), [Inventory](Suites/Inventory/Program.cs) |
| Outbound payloads, live references and Sync provenance | [Outbound](Suites/Outbound/Program.cs), [LiveHistory](Suites/LiveHistory/Program.cs), [Provenance](Suites/Provenance/Program.cs) |
| Journal, publication, account cleanup and process interruption | [Publication](Suites/Publication/Program.cs), [StoreChecks](Suites/StoreChecks/Program.cs), [CrashRecovery](Suites/CrashRecovery/Program.cs) |
| Retry policy and quota exhaustion | [Uploads](Suites/Uploads/Program.cs) |
| Settings validation and Harmony behavior | [Validation](Suites/Validation/Program.cs), [PlaybackHooks](Suites/PlaybackHooks/Program.cs) |
| Metadata reader ordering and private scopes | [MetadataChecks](Suites/MetadataChecks/Program.cs), [ScopeChecks](Suites/ScopeChecks/Program.cs) |

## Reading the result

Each run writes logs and a summary under `verification/bin/regression-<id>/`.
The summary records selected options, completed steps, failures and the plugin
SHA-256. Some suites also write their own evidence under their project-local
`bin` directory. Check the exit code before using the summary. Avoid simultaneous
runs in one checkout because builds and a few project-local output files are shared.

See the [verification summary](../docs/verification.md) for scope and limits.

## Integration and release tools

[EmbyFixture](EmbyFixture), [PersonalChannels](PersonalChannels) and
[PrivacyGateway](PrivacyGateway) support isolated server tests. [FollowUp](FollowUp)
contains platform and integration tools. Their paths are shared by fixture
projects and scripts. The standard runner uses [Suites](Suites) directly.

| Directory in FollowUp | Purpose |
| --- | --- |
| A and PrivateInventory | Discovery, paging, list latency and source inventory |
| B and C | Sync, live events, images and subtitles |
| D | Native compatibility, transport, playback and recovery |
| E, F and G | Publication, profiles, tool processes and storage |
| H and I | Client behavior and settings |
| J | Platform tests and [release packaging](RELEASE.md) |

### Home requests during library updates

With the isolated Windows fixture baseline in the primary checkout and the
pinned LinuxServer 4.10.3.0 image available locally, run the following from
the checkout under test.

~~~sh
dotnet build verification/FollowUp/D/Closure/Fixture -c Release
dotnet build verification/FollowUp/A/Fixture -c Release
python verification/FollowUp/A/Test-PlaylistLoad.py --linuxserver-4103 --videos 500 --people 1000 --count 1057 --updates --repeat 1 --verify-after
~~~

The fixture holds the source writer for 1.5 seconds while Emby serves
`HomeSections` and `Views`. Both requests must wait beyond the first 250 ms
and finish without expanding a busy batch into individual playlist checks.
A separate wave exercises eight tile requests during real metadata writes.
See the [timing fields](../docs/architecture.md#list-performance-and-paging).

The [Linux contract input](Contracts/Emby-4.10.0.40-linux.json) is used by
the generator and runtime contract checks. The generated code records the
file digest. Verify it from the repository root with the following command.

~~~sh
python verification/FollowUp/D/Closure/Generate-NativeContractAliases.py --audit verification/Contracts/Emby-4.10.0.40-linux.json --check
~~~

## Isolation and evidence

- Give each concurrent test run a separate worktree, including build outputs
  for all project references. Check scripts for fixed paths, ports,
  container names and external dependencies before running them.
- Use dedicated server data, plugin directories, logs and test accounts.
  Keep production servers, physical clients and other runs' fixtures separate.
  Confirm the plugin hash before and after the run and check cleanup.
- For access checks, include the owner, a second account and applicable
  anonymous, revoked and shared-content controls. Identify simulated services.
- Keep raw logs, observations, credentials and media out of Git. Retain
  evidence for release review separately. Update the single summary with
  the tested revision, environment, scope and remaining limitations.
