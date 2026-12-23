# Security policy

## Reporting a vulnerability

**Please do not open a public issue for a security problem.** A public issue tells everyone at the
same time it tells me, and EVE Console installs update themselves — so there is a window where the
report is public and the fix is not out yet.

Use GitHub's private reporting instead:

**[Report a vulnerability](https://github.com/kernoeve/EveConsole/security/advisories/new)** — or
the *Report a vulnerability* button on the repository's Security tab.

That opens a private advisory only you and I can see. If you would rather not use GitHub, a direct
message to `Kerno` on [Discord](https://discord.gg/H6NaAjJMar) is fine to make first contact — but
please do not put the details in a public channel.

### What to include

Whatever you have — a rough note is better than nothing. The most useful things are:

- The EVE Console version you are running, and your operating system
- Whether you use SQLite (the default) or a shared PostgreSQL database
- What an attacker could do, and what they would need first
- Steps to reproduce it, or a proof of concept if you have one
- Any logs, screenshots or files that show it — with your own tokens and passwords removed

### What happens next

I am one person on a side project, so I cannot promise a response time. I will acknowledge what I
can, and I would rather hear about something small than not hear about it.

Once I have confirmed a problem, I will work on a fix in the private advisory, where you can follow
along and try it. The fix goes out in the next release, and the advisory is published after that so
users know to update — with credit to you, if you would like it.

## Checking a download

Every file of a release, from the first one after 0.9.19, carries build provenance: a signed record that this
repository's release workflow built it, and from which commit. With the [GitHub CLI](https://cli.github.com/):

```
gh attestation verify EveConsole-win-Setup.exe --repo kernoeve/EveConsole
```

A file that was changed after the build, or built anywhere else, fails the check. The same record is
attached to each release as `EveConsole-<version>.intoto.jsonl`.

This is separate from code signing. Windows releases are code-signed from the first one after 0.9.19,
though Windows may still warn about a new release until enough people have downloaded it. The macOS
builds are not signed by Apple yet, so macOS asks you to allow them the first time.

## What is in scope

The desktop application and this repository. Most usefully:

- Anything that lets one person's install read or alter another person's data on a shared
  PostgreSQL database
- Credential handling — ESI tokens, the database password, the Slack and Discord integrations
- The update mechanism, since it runs on every installed copy
- Code execution from data the app parses but does not control: the SDE, Hoboleaks, EVE Ref
  archives, killmails, game and chat logs

## What is not

- **CCP's ESI, EVE Online itself, or the EVE SSO.** Report those to
  [CCP Games](https://www.eveonline.com/support), not here.
- **Third-party dependencies**, unless EVE Console's particular use of one is what creates the
  problem. Dependabot watches the dependency list; a known advisory in a package is already visible
  to me.
- **Anything requiring an attacker to already have your machine or your database credentials.** The
  app is a local client and makes no attempt to defend against someone who is already there.

## Supported versions

The latest release only. EVE Console auto-updates by default, and fixes go out in the next release
rather than being backported.

| Version                 | Supported |
| ----------------------- | --------- |
| Latest 0.9.x release    | Yes       |
| Any older release       | No        |

EVE Console is still in beta (0.9.x), so if you are on an older build, please update and check the
problem is still there before reporting it.
