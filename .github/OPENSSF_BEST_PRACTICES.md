# OpenSSF Best Practices badge: answers

Prepared answers for the "passing" level of the OpenSSF Best Practices badge, to paste in at
https://www.bestpractices.dev (sign in with GitHub, "Get Your Badge Now!", project URL
https://github.com/kernoeve/EveConsole). Each line is the criterion, the suggested answer and the
justification to paste. Review before submitting: the form asks you to confirm each one.

The project is entry 18039 (https://www.bestpractices.dev/projects/18039, edit at
https://www.bestpractices.dev/en/projects/18039/passing/edit); its badge is in the README, and
Scorecard's CII-Best-Practices check reads the level on its next run.

## Basics

| Criterion | Answer | Justification |
|---|---|---|
| description_good | Met | README: "A local-first, free, open-source desktop companion for EVE Online." https://github.com/kernoeve/EveConsole#readme |
| interact | Met | Issues (bug and feature templates), pull requests, Discord https://discord.gg/H6NaAjJMar |
| contribution | Met | https://github.com/kernoeve/EveConsole/blob/develop/CONTRIBUTING.md |
| contribution_requirements | Met | CONTRIBUTING.md: branch off develop, commit message style, schema changes additive, all eight languages for interface text. |
| floss_license | Met | GPL-3.0 |
| floss_license_osi | Met | GPL-3.0 is OSI approved. |
| license_location | Met | https://github.com/kernoeve/EveConsole/blob/develop/LICENSE |
| documentation_basics | Met | https://docs.eveconsole.com/ |
| documentation_interface | Met | https://docs.eveconsole.com/ (the interface is the application's windows; each tool is documented there). |
| sites_https | Met | github.com, eveconsole.com and docs.eveconsole.com are HTTPS only. |
| discussion | Met | GitHub issues and pull requests (searchable, URL-addressable, open to anyone). |
| english | Met | All documentation, issues and code are in English; the interface also ships in seven more languages. |
| maintained | Met | Regular releases (v0.9.19 on 2026-11-14) and commits most days. |

## Change control

| Criterion | Answer | Justification |
|---|---|---|
| repo_public | Met | https://github.com/kernoeve/EveConsole |
| repo_track | Met | Git. |
| repo_interim | Met | Every change goes through a pull request into develop; develop is public. |
| repo_distributed | Met | Git. |
| version_unique | Met | Each release has a unique version (v0.9.x) and Git tag. |
| version_semver | Met | Semantic versioning (0.9.x while in beta). |
| version_tags | Met | Releases are tagged (v0.9.19 and earlier). |
| release_notes | Met | Every GitHub release has notes listing the changes since the previous one. https://github.com/kernoeve/EveConsole/releases |
| release_notes_vulns | N/A | No publicly known vulnerabilities have been fixed yet; fixes for future ones are announced in the release notes and a GitHub security advisory (SECURITY.md). |

## Reporting

| Criterion | Answer | Justification |
|---|---|---|
| report_process | Met | Bug reports through GitHub issues with a template: https://github.com/kernoeve/EveConsole/issues/new/choose |
| report_tracker | Met | GitHub issues. |
| report_responses | Met | Bug reports are answered, usually within days. |
| enhancement_responses | Met | Feature requests are answered in their issue. |
| report_archive | Met | GitHub issues are public and archived. |
| vulnerability_report_process | Met | https://github.com/kernoeve/EveConsole/blob/develop/SECURITY.md |
| vulnerability_report_private | Met | GitHub private vulnerability reporting is on (Security tab, "Report a vulnerability"). |
| vulnerability_report_response | Met | SECURITY.md commits to a first response; no reports received in the last six months. |

## Quality

| Criterion | Answer | Justification |
|---|---|---|
| build | Met | `dotnet build EveConsole.csproj`; documented in the README "Building" section. |
| build_common_tools | Met | .NET SDK. |
| build_floss_tools | Met | .NET SDK (MIT). |
| test | Met | 25+ check programs under tools/ run in CI on every pull request (pr-build.yml): fresh install, schema upgrade, worklist, PI engine, intel, chat protocols and more. |
| test_invocation | Met | `dotnet run --project tools/<Check>/<Check>.csproj -c Release`, listed in .github/workflows/pr-build.yml. |
| test_most | Met | Coverage of the main assembly is measured by SonarQube Cloud from those checks. |
| test_continuous_integration | Met | GitHub Actions on every pull request and every push to develop. |
| test_policy | Met | The pull request template asks for a check under tools/ with new or changed behaviour; CI (required checks build, linux, macos) runs them before any merge. https://github.com/kernoeve/EveConsole/blob/develop/.github/PULL_REQUEST_TEMPLATE.md |
| tests_are_added | Met | Recent changes add checks (e.g. WorklistBuyListCheck cases with the buy-route work, PRs #213 and #215). |
| tests_documented_added | Met | The pull request template's checklist. |
| warnings | Met | .NET analyzers at latest-recommended; the build is kept at zero warnings. |
| warnings_fixed | Met | Zero warnings on develop. |
| warnings_strict | Met | AnalysisLevel latest-recommended, nullable reference types on. |

## Security

| Criterion | Answer | Justification |
|---|---|---|
| know_secure_design | Met | The maintainer knows secure design principles; secrets (ESI tokens, passwords) are kept in the OS secret store (Windows DPAPI, macOS Keychain, Linux libsecret), and data stays local. |
| know_common_errors | Met | The maintainer knows the common error classes (injection, path traversal, unsafe deserialization); CodeQL security-extended scans every pull request. |
| crypto_published | Met | Only standard .NET cryptography; nothing home-made. |
| crypto_call | Met | Calls platform cryptography (.NET, OS keychains); does not implement primitives. |
| crypto_floss | Met | .NET is open source. |
| crypto_keylength | Met | No project-chosen key lengths below current recommendations. |
| crypto_working | Met | No broken algorithms for security purposes. SHA-1 appears only where a protocol mandates it (XEP-0153 avatar hashes, SCRAM-SHA-1 fallback when a server offers nothing stronger, Mumble texture hashes). |
| crypto_weaknesses | Met | As above. |
| crypto_pfs | Met | TLS through the OS/.NET stack, which negotiates forward-secret suites. |
| crypto_password_storage | N/A | The app does not store user passwords for its own authentication; third-party passwords are kept in the OS keychain. |
| crypto_random | Met | System.Security.Cryptography.RandomNumberGenerator wherever randomness matters for security. |
| delivery_mitm | Met | Releases are delivered over HTTPS from GitHub; the auto-updater downloads over HTTPS. |
| delivery_unsigned | Met | No unsigned hashes are retrieved over HTTP. |
| vulnerabilities_fixed_60_days | Met | No unpatched vulnerabilities of medium or higher severity known for over 60 days. |
| vulnerabilities_critical_fixed | Met | None outstanding. |
| no_leaked_credentials | Met | No credentials in the repository; GitHub secret scanning with push protection is on. |

## Analysis

| Criterion | Answer | Justification |
|---|---|---|
| static_analysis | Met | CodeQL (security-extended) on every pull request and push; SonarQube Cloud on develop and pull requests; .NET analyzers in every build. |
| static_analysis_common_vulnerabilities | Met | CodeQL security-extended queries. |
| static_analysis_fixed | Met | Medium and higher findings are fixed promptly. |
| static_analysis_often | Met | On every pull request and every push to develop, plus weekly. |
| dynamic_analysis | Unmet or N/A | No fuzzing or sanitizer runs; the CI check programs exercise the code at runtime. Answer "Unmet" if unsure: it is a SUGGESTED criterion and does not block the passing badge. |
| dynamic_analysis_unsafe | N/A | C# is memory-safe; the few unsafe blocks are native interop for audio and window handling. |
| dynamic_analysis_enable_assertions | Unmet | SUGGESTED only. |
| dynamic_analysis_fixed | N/A | No dynamic-analysis findings. |
