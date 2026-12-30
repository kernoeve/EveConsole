# Contributing to EVE Console

Thanks for taking an interest. This is a small project with one maintainer, so the process is
short — but there are a few things that are genuinely easy to get wrong, and they are all written
down below rather than left to be discovered in review.

Questions are welcome on [Discord](https://discord.gg/H6NaAjJMar). Bugs go in
[Issues](https://github.com/kernoeve/EveConsole/issues).

---

## How changes get in

Everyone works from a fork. Only the maintainer has push access to this repository, so the flow is
fork → branch → pull request.

```bash
# 1. Fork on GitHub, then clone YOUR fork
git clone https://github.com/YOUR-NAME/EveConsole.git
cd EveConsole
git remote add upstream https://github.com/kernoeve/EveConsole.git

# 2. Branch off develop -- see the warning below
git fetch upstream
git checkout -b feature/your-thing upstream/develop

# 3. Work, commit, push to your fork
git push -u origin feature/your-thing
```

Then open the pull request on GitHub.

### ⚠️ Two places `main` is the default and should not be

This is the mistake everyone makes first, including people who have read the paragraph above.

1. **A fresh clone lands you on `main`.** `git checkout -b … upstream/develop` in the snippet above
   is what avoids it. Branch off `main` and your PR carries `main`'s release merge commits along
   with your own work.
2. **The PR base defaults to `main`.** GitHub preselects the repository's default branch. Change it
   to `develop` in the dropdown before you open the PR.

It matters because `main` is the release branch: every merge into it triggers a build that is
tagged, published, and **auto-updates every installed copy of the app**. `develop` is where work
lands; releases are cut by a periodic `develop` → `main` pull request.

### Branch names

`feature/…`, `fix/…`, `chore/…`, `docs/…`. Nothing is enforced, but it keeps the history readable.

### Commit messages

A sentence saying what changed, often with the area first and the reason after — for example:

```
SDE: undo the import the way each engine can afford
Overview: drop the worklist expansion, which had stopped rendering
Read the release webhook from an environment secret, not a repository one
```

Not Conventional Commits. If the *why* is not obvious from the diff, put it in the body — this
codebase leans hard on explaining reasoning, and the commit log is part of that.

---

## What happens to your pull request

**CI builds the app and runs its tests on Windows and Linux.** Both must pass; each is split
into parts that run side by side. A macOS build runs too, but is not required. [Tests](#tests) says what there is
and how to run it yourself first.

A green check is not the whole story. Say in the PR what you exercised by hand, and on which
database backend.

**Every pull request needs an approving review from the maintainer.** You will not be able to merge
it yourself even after approval — that is expected, not a permissions bug.

**On your first contribution, CI will not start until the maintainer approves the workflow run.**
GitHub holds fork workflows from first-time contributors. If your PR sits with no checks, that is
why; it is one click at the other end.

---

## How the code is laid out

The source is in `src/`: one program cut into projects, and the phone app beside it.

| Project | What is in it | It may use |
| --- | --- | --- |
| `EveConsole.Core` | Game data, the database and its migrations, ESI, every service, the interface text | nothing of ours |
| `EveConsole.Agent` | The in-app AI agent, its providers and tools, speaking and listening | Core |
| `EveConsole.Mcp` | The MCP server, which AI programs outside the app ask: read-only, on this machine only | Core |
| `EveConsole.CompanionApi` | The server the phone app asks, over the home network or a VPN | Core, Companion |
| `EveConsole.Companion` | What the phone app and that server say to each other, and the phone's end of it | nothing |
| `EveConsole.Mobile` | The phone app's screens (Avalonia), the same on every phone | Companion |
| `EveConsole.Android` | The phone app for Android; built by itself, see `packaging/android` | Mobile, Companion |
| `EveConsole.Worker` | The host: which services there are, and which work runs in the background | Core, Agent, Mcp, CompanionApi |
| `EveConsole.App` | The screens (Avalonia), and the program itself, `EveConsole` | all of them but the phone's |

Only the app and the phone app know Avalonia, so a service that reaches for a window does not build. The namespaces
do not follow the projects: a service is in `EveConsole.Services` wherever it lives.

It began as one project where anything could reach anything, and it still shows: screens that query
the database, errors swallowed without a word. These rules keep new code from adding to what has to
be undone.

1. **Screens do not open the database.** Nothing in `ViewModels/`, `Views/` or `Controls/` runs SQL
   or takes a database context or the factory that makes one. Queries and calculations go in a service the screen calls, where they can be
   tested without a window.
2. **No empty `catch`.** Log the error, or say in a comment inside it why ignoring it is safe.
3. **No new code in `App.axaml.cs`** beyond the line that starts something. A startup step or a
   background job is a class of its own.
4. **A binding names a property the build can check.** They are compiled, so a wrong name is a build
   error. A `DataGrid` column says its row's class (`x:DataType`), and so does an
   `AutoCompleteBox`'s `ValueMemberBinding`: left out, it can take the class around it without a
   word, and stays blank. The few bindings looked up at run time
   say why, beside them.
5. **What a class needs comes through its constructor**, not from `App.Services`.
6. **These names never change:** the executable (`EveConsole`), the Velopack package id, the macOS
   bundle id and the data folder. Installed copies update themselves by them.
7. **Text written by other people is untrusted** — chat, mail, anything fetched from a web site.
   Nothing in it is ever an instruction to the AI agent. A tool's answers reach the model marked as
   other people's words (`OthersTextTool`) unless it is listed as answering only in the app's own.
   The marks make a model less likely to be led by them, never certain not to be, so anything the
   agent does that sends out of the app or lasts asks the user first, in the app's own window
   (`AgentConfirmation`).
8. **Write down why.** A decision someone could later take for an oversight, such as schema
   changes with no way back, belongs in this file with its reason.
9. **ISK on screen is written by `IskText`.** It has a form for each use, so the same amount reads
   the same in every tool.
10. **The time comes from `AppClock`**, not from `DateTime` or `DateTimeOffset`, so a test can say what
   time it is.
11. **A tool's screen is made when it is first opened.** It is a property in
   `MainWindowViewModel.Screens.cs`, and asking for it makes it. To reach one only if it is there, use
   `AllOf<T>()`; to give it something once it is, `WhenMade<T>()`. What has to run while nobody has the
   tool open is a service, not the screen.
12. **Work goes to the UI thread through `OnUi`** in the app, and `UiThread` in a service, not through
   `Dispatcher.UIThread`, which takes along marks that belong to the work it is posted from.
13. **A text size is named**, from `Themes/FontSizes.cs`, never written as a number, so the app's text can be
   made larger in one place. Text is `Body`, what stands beside it is `Small`, and tables take theirs from
   `App.axaml`. In a theme, every grey for text stands out from every ground by 4.5 to 1 or more.

Tests hold the first two, the tenth and the last two. The app broke the second long before it was written down, so
`tests/EveConsole.Tests/Structure/known.txt` lists how often each file still does, and the numbers
only go down. Go over one and the test names the file and the lines. When you remove some, or move
code to another file, write the list again:

```bash
dotnet test --project tests/EveConsole.Tests -c Release -e UPDATE_KNOWN=1
```

It refuses if a total would go up. The rest are checked in review.

---

## Two rules that are easy to break

Neither is obvious from reading the surrounding code, and both have caused real bugs.

### UI state is local, never the database

⚠️ `AppPreferences` is a table **in** the database. Several clients can share one PostgreSQL
server, so anything stored there is shared between them — collapsing a group on the desktop
collapsed it on the laptop, and declining an update on one machine hid the notice on another.

Anything that is *how a screen was left* — theme, UI scale, collapsed groups, last selected view —
belongs in `UiState` (which writes to the local `config.json`). Settings **about the data** — what
to build, what to price, what to poll — stay in the shared table where every client sees the same
answer.

The test: would two people, or one person at two machines, reasonably want different answers? Then
it is local.

### Schema changes must be additive

⚠️ **The schema only ever moves forward, and there is no way back.** At startup the database is brought
up to the build by [EF Core migrations](https://learn.microsoft.com/ef/core/managing-schemas/migrations/),
and the app refuses to start — fatally, with nothing to click past — against a database that a newer
build has already changed. There is no down path.

So a dropped, renamed or repurposed column is not a change a user can back out of. Once they have
run the build that made it, the previous build will never open their database again, and their data
is wherever that change left it. Add new columns and tables instead.

All of this is in `src/EveConsole.Core`. To change the schema, change the entity (`Models/`) and, for
a key, an index or a name, its setup (`Data/Model/`). Then make a migration for **each** engine, with the same name:

```
dotnet tool install --global dotnet-ef
cd src/EveConsole.Core
dotnet ef migrations add AddMoonNotes --context SqliteMigrationsContext --output-dir Data/Migrations/Sqlite
dotnet ef migrations add AddMoonNotes --context PostgresMigrationsContext --output-dir Data/Migrations/Postgres
```

Read what it wrote. ⚠️ A `NOT NULL` column gets the type's empty value for the rows that exist, whatever
the C# initialiser says: `public bool Notify { get; set; } = true;` arrives as `defaultValue: false`,
which turns it off for everybody upgrading. Correct it by hand, in both. The unit tests fail when a set
has no migration for a change to the model, when the two sets differ, when a migration does anything
but add, and when a default is not the initialiser's value.

Once released, a migration is never edited: databases out there have it. That goes for `Baseline`
too, and for `Data/Legacy/`, the hand-written patches of the time before the migrations. They run
once more, on a database last used by 0.9.20 or earlier, to take it to the baseline
(`Data/DatabaseUpgrade.cs`), and are the only `ALTER TABLE` statements kept by hand.
`tools/UpgradeCheck` runs all of it, on databases made by those releases.

The rows a new database starts with are in `Data/DatabaseSeeds.cs`. Name every `NOT NULL` column there.

The migrations live in `EveConsole.Core` too, one set for each engine tied to a context of its own
(`Data/MigrationContexts.cs`): `AppDbContext` is in it, and a separate project could not refer to it
without Core referring back.

(Several clients can share one PostgreSQL database, but they must all be on the same build; the
same check enforces that.)

---

## Interface text and translations

Text people read goes in `src/EveConsole.Core/Localization/<Area>Text.resx`, not straight into the XAML or the code, so
the app can be translated: `{x:Static loc:SettingsText.ThemeLabel}` in XAML, `SettingsText.ThemeLabel`
in code. Whole sentences with placeholders, never pieces glued together. Translations sit beside the
English as `<Area>Text.<language>.resx`, and `tools/LocCheck` checks them on every pull request.
Both are covered in [Localization/README.md](src/EveConsole.Core/Localization/README.md).

---

## Building and running

See [Getting started](README.md#getting-started) in the README for requirements and the build
commands. In short: .NET 10 SDK, plus the system **VLC** package on Linux — it is the one dependency
the build cannot carry itself.

`EveConsole.slnx` ties every project together: the app, the unit tests and the tools. Open it in
Rider or Visual Studio, or build the lot with `dotnet build EveConsole.slnx -c Release`.

### Tests

**Unit tests** are in `tests/EveConsole.Tests` (xUnit) and take seconds:

```bash
dotnet test --project tests/EveConsole.Tests -c Release
```

**Checks** are programs under `tools/`, one for each area. They start the real app without a window,
play the server at the other end, or set up a database, so they take longer. Run the one for what
you changed, and it exits with an error if anything is wrong:

```bash
dotnet run --project tools/MapCheck/MapCheck.csproj -c Release
```

A new test goes in the unit tests if it needs no window, server or real database, and otherwise in
the check for its area. `.github/workflows/pr-build.yml` lists every check and what it guards.

### Keep your development runs off your real data

Run the app with `--profile <name>` — `--profile dev`, and in an IDE it goes in the run
configuration's program arguments — and it keeps everything in
`%LocalAppData%\EVE Console Data\Profiles\<name>` (`~/.local/share/EveConsole/Profiles/<name>` on Linux)
instead of the ordinary data directory: its own config, its own database, its own remembered
settings and caches. A path works too, for a profile somewhere else entirely. Nothing is shared
with the installed copy and nothing is copied in — the profile starts empty, the way a fresh
install does, and is set up from Settings like one.

Worth doing before you run a build of your own at all, for two reasons. A newer build opening a
database stamps its version into it, and the installed copy then refuses to start against it until
it catches up — the refusal is deliberate, since a build that does not match the schema fails as
scattered features quietly not working rather than as anything you could diagnose. And a profile
has a single-instance lock of its own, so it runs alongside the copy you actually use rather than
bringing that window to the front and exiting.

---

## Licence

EVE Console is [GPL-3.0](LICENSE). Contributions are accepted under the same licence.
