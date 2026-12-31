# Detective .NET

A .NET rewrite of [Detective](../README.md) — forensic code analysis at the
architectural level — that **runs on .NET**, **analyzes .NET/C# codebases** (via
Roslyn) **together with their Angular clients**, and is presented as a **WPF**
desktop app whose reactive state is built on
[MemoizR](https://github.com/timonkrebs/MemoizR).

Where the original analyzes TypeScript/Angular workspaces and renders in Angular
with `@ngrx/signals`, this port analyzes C# projects and Angular code and renders in
WPF with MemoizR signals and memos.

## What it does

The same five analyses as the original, plus three of its own (hidden coupling, bugfix
hotspots and a Roslyn code x-ray):

| Analysis | Question it answers | Source |
| --- | --- | --- |
| **Coupling** | Which modules depend on each other (statically)? | C#: types and members used, resolved by Roslyn; Angular: imports and templates |
| **Change coupling** | Which modules keep changing *together*? | `git log --numstat` |
| **Hidden coupling** | Which files keep changing together although neither uses the other? | both of the above |
| **Hotspots** | Which files are complex *and* churn a lot? | git churn × McCabe |
| **Bugfix hotspots** | In which files did many of the changes fix a bug? | `git log` messages |
| **Trend analysis** | Which files became more complex, and through which changes? | former versions of the files |
| **Team alignment** | Do team boundaries match module boundaries? | `git log` authors + teams |
| **Code x-ray** | Per-file complexity, nesting, method/type counts (C# only) | Roslyn |

For a .NET repository, **modules ("scopes") are auto-detected as the directories
that contain a `.csproj`** — the natural unit of modularity in .NET — mirroring
how the original inferred modules from an Nx/TypeScript workspace. Without projects,
or with a single one in the root folder, they are the top-level folders. A file
belongs to the module in the closest folder above it; the module `.`, if there is
one, holds what is in no other one.

In **Angular code**, each project of an Angular or Nx workspace is a module, and so is each
folder in its `src/app`. Folders that only group others, such as `features` or `pages`, are
not: there, the folders one level below are the modules.

For C#, **coupling** follows the project files and what they import from the repository, such
as shared projects or `Directory.Build.props`: a project sees only the projects it
references, and files it does not compile, for example because of
`<Compile Remove="…" />`, do not count. Code under `#if` counts when any of the
project's target frameworks or build configurations compiles it. As in MSBuild, each
of these sees the build of a referenced project that fits. **Complexity** and the
other code metrics count the code in every branch of `#if`.

In TypeScript, a file uses what it imports, also behind an `index.ts` or a path of the
`tsconfig.json`. A component also uses the components, directives and pipes in its Angular
template that its `NgModule` or its own `imports` provide. This needs neither Node nor
installed packages. Nothing connects C# with TypeScript, so the static coupling stays
within a language. Which parts of an API and its client belong together is what the change
coupling and the hidden coupling show.

**Hidden coupling** often means that files repeat the same logic, and the compiler does
not remind anyone who changes only one of them. Typical for an API and its client are a
DTO in C# and its counterpart in TypeScript. A pair of files counts when at least 5
commits (adjustable) changed both, and these make up at least 20% of all commits that
changed one or the other. Commits with more than 30 analyzed files say little about any
two of them and do not count. Both files must be in a module. Files outside of all
projects, such as shared source files, are in none unless their folder is added to `scopes`
or selected in the tree of the web app. The files of a module that is switched off there
belong to the one around it: to leave out a folder of an Angular application, switch off
the modules around it, too.

**Bugfix hotspots** are files where a large share of the changes fixed a bug: the next one
may already be in there. At least 3 commits (adjustable) must have fixed something. A
commit counts as a fix if the subject of its message contains *bug* or a form of *fix*,
*bugfix* or *hotfix*. In [Conventional Commits](https://www.conventionalcommits.org) the type
decides, so `test: fix …` does not count. Neither do commits that revert a fix or change
more than 30 analyzed files, nor those whose subject says no more than `Fix tests` or
`Build fix`. Words can mislead, and only English ones are known. That is why the apps and
`--json` list the commits that count. As with the hidden coupling, only files in a module
are considered.

The **trend analysis** compares the complexity of each file in the latest commit with what it
was before the last 100 commits (adjustable, 0 stands for the whole history; the page of the
web app offers up to 10,000 commits instead). It follows the main line of the current branch,
where a merged pull request is a single change: its title tells the reason, and the web app
and `--json` name the authors of its commits, not whoever merged it. A file keeps its history
when it is renamed, and files that no longer exist are left out. A new file starts with its
first version: it did not become more complex by being added. Since a complex file can arrive
in one piece, the CLI and the WPF app mark new files or list them on their own. Both only
consider files in a module, like the two analyses above. The log filters of the configuration
do not apply here, because the values would change for no apparent reason. In a shallow clone,
the analysis begins where the clone does and says so. Who contributed to the first merges is
partly a guess there.

Config and git log cache live in `.detective/dotnet/` of the analyzed repository,
next to those of the TypeScript version, so both can analyze a repository that
holds Angular **and** .NET code. The first run creates `config.json` there and takes
over the teams, aliases and log filters of an existing `.detective/config.json`.

By default, `.cs` files are analyzed and, if there is Angular code, `.ts` files. Others,
such as templates (`**/*.html`), can be added to `filter.files` in the configuration and
then count for everything that is based on the git history, except for the hidden coupling.
A `config.json` that already exists keeps its modules and files. To add new projects to it,
remove the entry `scopes`, and for Angular code `filter.files` as well: they are detected as
long as they are missing.

## Solution layout

```
dotnet/
  src/
    Detective.Core/        net10.0          Analysis engine (git, Roslyn, TypeScript). No UI deps.
    Detective.ViewModels/  net10.0          Reactive store built on MemoizR.
    Detective.Api/         net10.0          ASP.NET Core Web API + Angular host.
    Detective.Cli/         net10.0          Console runner (great for CI / headless).
    Detective.Wpf/         net10.0-windows  WPF/XAML shell (runs on Windows only).
  test/
    Detective.Tests/       net10.0          xUnit tests for Core, ViewModels, Api and Cli.
  action.yml                                GitHub Action that checks pull requests with the Cli.
```

`Core`, `ViewModels`, `Api`, `Cli` and the tests are plain `net10.0` and build/run
on any platform. Only `Detective.Wpf` is Windows-only. The same `Detective.Core`
engine powers all three front ends (CLI, WPF, Web/Angular) — no duplicated logic.

## How MemoizR powers the UI

`DetectiveViewModel` is the state container. It models the UI as a reactive graph
— the .NET counterpart of an `@ngrx/signals` store. The inputs are **signals**, and
every analysis is a **memo** that runs again only when something it reads has changed:

| Memo | Reads | Shown as |
| --- | --- | --- |
| `engine` | `repoPath`, `refresh` | |
| `coupling` | `engine` | `Coupling` |
| `code` | `engine` | `Code` |
| `changeCoupling` | `engine`, `limits` | `ChangeCoupling` |
| `hiddenCoupling` | `engine`, `limits`, `minTogether` | `HiddenCoupling` |
| `hotspots` | `engine`, `limits`, `minScore`, `metric` | `Hotspots` |
| `bugfixHotspots` | `engine`, `limits`, `minFixes` | `BugfixHotspots` |
| `team` | `engine`, `limits`, `byUser` | `TeamAlignment` |
| `trends` | `engine`, `limits` | `Trends` |

```csharp
_minScore = _f.CreateSignal(nameof(_minScore), 0);

_hotspots = _f.CreateMemoizR(nameof(_hotspots), async () =>
{
    var e = await _engine.Get();
    var limits = await _limits.Get();          // dependencies are tracked automatically
    var criteria = new HotspotCriteria { MinScore = await _minScore.Get(), Metric = await _metric.Get() };
    return await RunAsync(() => e.Value!.Hotspots(criteria, limits));
});
```

Because MemoizR tracks dependencies per memo, moving the **min-score slider**
recomputes *only* the hotspots — coupling and team alignment are untouched.

After every input change, `UpdateAsync` asks the memos one after the other and puts the
results into the bound properties. It does so instead of MemoizR's reactions because
MemoizR 0.1.6 can miss an input change when memos are evaluated in parallel.

## Running it

Everything here needs the .NET 10 SDK.

### CLI (any platform)

```bash
cd dotnet
dotnet run --project src/Detective.Cli -- --path /path/to/repo --analysis all
```

Useful options:
`--analysis coupling|change-coupling|hidden-coupling|hotspots|bugfix-hotspots|team-alignment|trend-analysis|code|all`,
`--check <branch>`, `--limit-commits N`, `--limit-months N`, `--min-score N`, `--min-together N`,
`--min-fixes N`, `--metric McCabe|Length`, `--module <scope>`, `--by-user`, `--demo`, `--json`,
`--fill-cache`. (`--help` for the full list.)

For scripts: `--json` prints one JSON document, with `--analysis all` an object that holds
the result of each analysis. Wrong arguments and failed analyses print an error message to
stderr and end with exit code 1.

Example — analyzing the MemoizR repository itself (excerpt):

```
== Coupling (static dependencies) ==
  MemoizR                                  files=30   cohesion=18%
  MemoizR.Reactive                         files=11   cohesion=35%
  MemoizR.StructuredConcurrency            files=11   cohesion=49%

    41×  MemoizR.Reactive  ->  MemoizR
    25×  MemoizR.StructuredConcurrency  ->  MemoizR

== Change coupling (temporal) ==
    61×  MemoizR  <->  MemoizR.Reactive
    54×  MemoizR  <->  MemoizR.StructuredConcurrency
    45×  MemoizR.Reactive  <->  MemoizR.StructuredConcurrency

== Hidden coupling (changed together, but neither uses the other) ==
   76%    34 of 45   commits  MemoizR.StructuredConcurrency/ConcurrentMap.cs  <->  MemoizR.StructuredConcurrency/ConcurrentMapReduce.cs
   76%    16 of 21   commits  MemoizR.StructuredConcurrency/StructuredReduceJob.cs  <->  MemoizR.StructuredConcurrency/StructuredResultsJob.cs
   64%    30 of 47   commits  MemoizR/EagerRelativeSignal.cs  <->  MemoizR/Signal.cs

== Hotspots (churn × complexity) ==
   score  commits  cmplx  file
    2352       42     56  MemoizR/Context.cs
    1633       71     23  MemoizR.Tests/ReactiveTests.cs
    1394       34     41  MemoizR/MemoHandlR.cs

== Bugfix hotspots (a large share of the changes fixed a bug) ==
   35%     6 of 17   commits  MemoizR.StructuredConcurrency/StructuredReduceJob.cs
   33%     4 of 12   commits  MemoizR.StructuredConcurrency/StructuredRaceJob.cs
   33%     3 of 9    commits  MemoizR/MemoBase.cs

== Trend analysis (100 commits on the main line since 2024-04-30) ==
   rise       complexity         lines  changes  file
                                                 and the change that contributed most
    +47        9 -> 56      88 -> 708        15  MemoizR/Context.cs
                                                 +18 on 2026-07-03: Causality Trigger Clock” primitives to prepare MemoizR for …
    +40        1 -> 41      35 -> 595        15  MemoizR/MemoHandlR.cs
                                                 +15 on 2026-06-10: Fix/pr108 review findings (#109)
    +16  new 103 -> 119    609 -> 676         2  MemoizR/CausalityStamp.cs
                                                 +16 on 2026-07-15: Round 2 overhead reduction: mutex-free clean tracked …

         new  complexity  lines  other new file
  2026-07-02         103    438  MemoizR.Analyzers/SendableSymbolClassifier.cs
  2026-07-02          59    438  MemoizR/SendableChecker.cs
```

### Checking a pull request

`--check <branch>` looks only at what changed since the current branch left `<branch>`,
including changes that are not committed yet. (`--check HEAD` looks at nothing but those.)

```
$ dotnet run --project src/Detective.Cli -- --path /path/to/repo --check origin/main

== Possibly forgotten (changed file  ->  file that nearly always changes along) ==
   94%    34 of 36   changes  src/ConcurrentMap.cs  ->  src/ConcurrentMapReduce.cs

== New forbidden dependencies ==
  src/Core/Engine.cs  ->  src/Web/Page.cs  (rule: src/Core -> src/{Api,Web})
```

**Possibly forgotten** is a file that at least 90% of the earlier changes to a changed file
changed, too. There must have been 5 or more of them, and a merged pull request counts as
one change. This is only a hint; it never makes the check fail. The limits are strict to
keep hints rare: in the history of MemoizR, every 14th change to C# code would have gotten
one. In return, only the most obvious cases are found. Hints work across languages, for
example when someone changes an API and forgets its Angular client.

**Forbidden dependencies** break one of the rules in `.detective/dotnet/config.json`. If
there are new ones, the exit code is 2. Older ones are only counted, so a rule can be
introduced before all code follows it.

```json
{
  "forbidden": [
    { "from": "src/Core", "to": "src/{Api,Web}" },
    { "from": "src/Plugins/*", "to": "src/Plugins/*" },
    { "from": "!src/Data", "to": "src/Data/Internal" }
  ]
}
```

These rules say that the core knows neither the API nor the web project, that plugins do not
use each other, and that only the data project uses its internals: `*` stands for any
folder, and `!` for everything outside of one. A rule covers all subfolders, and a folder
may always use itself. Rules also work within a project, where the compiler does not
separate anything, and for the folders of an Angular application. A rule that cannot have
any effect, for example because of a typo or between C# and TypeScript, is reported as an
error.

In GitHub Actions, the results appear in the pull request, as warnings and errors on the
changed files:

```yaml
name: Detective
on: pull_request
jobs:
  check:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v7
        with:
          fetch-depth: 0 # the check needs the whole history
      - uses: timonkrebs/detective/dotnet@main
```

For that, the configuration must be part of the repository (`git add -f` if `.detective`
is ignored), but not the cache `.detective/dotnet/log`. It may consist of the rules alone:
as long as it does not list any `scopes`, the modules are detected in each run.

### WPF app (Windows)

```powershell
cd dotnet
dotnet run --project src\Detective.Wpf -- C:\path\to\repo
```

Enter a repository path, click **Analyze**, and explore the tabs (Hotspots, Bugfix Hotspots,
Trend Analysis, Coupling, Change Coupling, Hidden Coupling, Team Alignment, Code x-ray). The
limits for the git history, the sliders and the metric/by-user toggles update results live
through MemoizR.

### Web API + Angular client

`Detective.Api` exposes the engine over HTTP (the same `/api/*` contract the
existing Angular front end already speaks) and listens on **:3334** — the port
`apps/frontend/proxy.conf.json` already targets. Both versions share the Angular app.
Only the X-Ray dialog for a single file is not ported, so the app does not offer it with
this backend. The pages **Bugfix Hotspots** and **Hidden Coupling**, on the other hand,
appear only with this backend, because the original one does not offer these analyses. To
see which parts of an API and its client belong together, enter `.cs .ts` as the filter of
the hidden coupling.

```bash
# API only (analyzes the given repo); Swagger UI at http://localhost:3334/swagger
DETECTIVE_REPO=/path/to/repo dotnet run --project dotnet/src/Detective.Api

# API + Angular dev server together (proxy forwards /api -> :3334).
# Analyzes this repository unless DETECTIVE_REPO names another one:
./dotnet/dev.sh
```

Endpoints: `/api/coupling`, `/api/change-coupling`, `/api/hidden-coupling`,
`/api/hotspots(+/aggregated)`, `/api/bugfix-hotspots`, `/api/trend-analysis(+/stream)`,
`/api/team-alignment`, `/api/modules`, `/api/folders`, `/api/config` (GET/POST), `/api/status`,
`/api/cache/log(+/update)`, `/api/code`. Query params match the original backend
(`limitCommits`, `limitMonths`, `minScore`, `metric`, `module`, `byUser`, `maxCommits` for the
trend analysis), the hidden coupling also takes `minTogether`, and the bugfix hotspots take
`minFixes`; the repo can be overridden per request with the path of another git repository in
`?path=`.

The result DTOs serialize to the same camelCase shapes as the Angular models
(`CouplingResult`, `HotspotResult`, `TeamAlignmentResult`, …). A changed config applies
to the next request; changed source code needs a restart, as with the original backend.

**Production** is a single artifact: build the Angular app into
`Detective.Api/wwwroot`, then `dotnet publish` — the API serves both `/api/*` and
the SPA (`UseStaticFiles` + `MapFallbackToFile`).

## Building & testing

```bash
cd dotnet
./build.sh        # builds all projects and runs the tests
```

This works on any platform. The WPF app is compiled as well, although it runs on
Windows only.

## Credits

- Concept & original TypeScript implementation: [Detective](../README.md).
- Inspired by Adam Tornhill's *Your Code as a Crime Scene*.
- Reactive state management: [MemoizR](https://github.com/timonkrebs/MemoizR).
