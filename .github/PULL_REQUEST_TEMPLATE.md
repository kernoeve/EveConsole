<!--
Thanks for the contribution. CONTRIBUTING.md has the detail; this is just the short check.
-->

## What this changes

<!-- What it does, and why. If the "why" is not obvious from the diff, it belongs here. -->

## How it was tested

<!--
CI builds on Windows, Linux and macOS and runs the check programs under tools/ (schema install and
upgrade, worklist, intel, chat protocols and more), plus CodeQL (SonarQube looks at develop once a night). They cover only what
they were written for, so say what you exercised by hand too. Which screens, which backend?
-->

- [ ] SQLite
- [ ] PostgreSQL
- [ ] Windows
- [ ] Linux

## Checks

- [ ] Based on `develop`, and the PR base above is set to `develop` (**not** `main` — a merge into
      `main` cuts a release that auto-updates every install)
- [ ] No UI state written to `AppPreferences` — theme, scale, collapsed panels and the like go in
      `UiState` / `config.json`, because the preference table is shared between clients
- [ ] Schema changes are additive: no column deleted, renamed or repurposed, and every new
      `NOT NULL` column has a `DEFAULT`
- [ ] New or changed behaviour has a check under `tools/` where one can be written (an existing
      check extended, or a new one added to `.github/workflows/pr-build.yml`)
- [ ] No credentials, tokens, connection strings or personal paths in the diff
