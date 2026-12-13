# Glasstake

**How-to videos and guides for Windows apps that stay current with every release.**

Glasstake films your native Windows app from a shot list, turns the take into a video (MP4, GIF, APNG) and a text
guide (Markdown with one screenshot per step), and keeps both up to date: when you ship a new build, Glasstake checks
every published video against it, re-shoots the ones that changed, carries your captions, highlights and redactions
over to the new take, and proposes the result to your docs repository for approval.

> **Status:** in development, not released yet. "Glasstake" is a working name.
<!-- TODO (attorney): add one neutral history line here only if the attorney asks for it. -->

## What it does

- **Shot lists anchored to the UI.** A shot list is a sequence of steps ("click Export", "type the customer name")
  that find their controls through UI Automation, with a picture fallback for controls UI Automation cannot see.
  Works with WPF, WinForms and Electron apps.
- **Edits that survive a re-shoot.** Captions, highlights, cuts and redactions are anchored to steps, not to
  seconds, so they land in the right place on the next build's take.
- **Drift check.** For every step Glasstake reports whether the element is unchanged, moved, changed or missing, and
  compares how the window looks (per-step visual diff with masks for clocks and other noise).
- **Review before apply.** Every change an agent or the pipeline proposes waits for a person: in Glasstake Studio
  for edits, as a pull request (or `glasstake approve`) for re-shot videos.
- **Privacy Shield.** Local text recognition and secret detectors find passwords, tokens, e-mail addresses and the
  like in frames and guides, and redact them. Nothing leaves your computer for this.

## Install

Download `Glasstake-Setup-<version>-x64.exe` from the releases and run it. It installs for the current user (no admin
rights) into `%LOCALAPPDATA%\Programs\Glasstake` and includes everything it needs (no separate .NET install).

Options in the setup:
- **Add the glasstake command line to PATH** for scripts and CI.
- **Connect Glasstake to Claude** (see below).

Requirements: Windows 10 version 2004 (build 19041) or newer, x64.

## Connect to Claude

Glasstake includes an MCP server, so Claude can record, edit and direct videos for you. Connect it once:

- in the setup, keep **Connect Glasstake to Claude** checked, or
- run `glasstake connect`.

This registers the server with Claude Code and Claude Desktop (including the Microsoft Store version). Existing
configuration is backed up and running it twice changes nothing. Restart Claude Desktop, or run `/mcp` in Claude Code,
afterwards.

## Director mode

Tell Claude in one sentence what the video should show, for example *"Make a video that shows how to export an
invoice as PNG in MyApp."* Claude then:

1. looks at the running app and drafts a shot list; Glasstake checks every step against the app (found, ambiguous,
   in a later dialog, not found),
2. opens the draft in Studio: you see the goal and the steps in plain words, edit the captions, and approve, reject
   or send feedback,
3. films the approved shot list, adds a caption per step, and asks you to review the result in Studio,
4. exports the video and the text guide.

Everything Claude can do over MCP also has a manual control in Studio, which is a full editor of its own (timeline,
trim, captions, highlights, redaction, look and export presets).

## Command line

`glasstake.exe` runs shot lists without a desktop session of your own, for scripts and CI. Exit code 2 means a person
is needed.

```text
glasstake baseline|drift|film|reshoot|guide <shot list folder> [options]
glasstake check [<registry>] [--reshoot] [--video <id>] [--preset youtube|help-center|email|gif-docs]
glasstake status|approve|reject ...
glasstake publish [<registry>] [--dry-run] [--video <id>] ...
glasstake connect
```

`glasstake --help` lists all options. The **video registry** `glasstake.json` lists your videos, their shot lists,
where they are published and how strictly they are checked (see `docs/registry.md`).

## Release pipeline (GitHub Action)

Add Glasstake to the workflow that builds your app. On every release it checks every video in the registry against the
new build, re-shoots the changed ones and proposes them to your docs as pull requests:

```yaml
- uses: actions/checkout@v4
  with:
    fetch-depth: 0
- name: Build the app
  run: dotnet build src/MyApp.csproj -c Release -o build
- uses: <TODO: owner>/glasstake/action@v1   # TODO: final action location after the repository move
  with:
    registry: docs/glasstake.json
    app: build/MyApp.exe
  env:   # secrets for setup steps and password fields
    APP_TEST_PASSWORD: ${{ secrets.APP_TEST_PASSWORD }}
```

The job fails only when a video marked `blockRelease` needs a person (broken, or changed without an approved
version). Everything else is reported in the job summary. Details: `docs/approval.md`.

## Publishing into your docs repository

`glasstake publish` (and the action) proposes each approved video (MP4, optional GIF, text guide with images) as **one
pull request per video** in your docs repository. Merging the pull request is the approval. Nothing is published
without approval unless you opt in per video (`auto-below-threshold`). Details: `docs/publish.md`.

## Privacy

- Recording, OCR, secret detection and redaction run on your computer.
- Glasstake sends data only where you tell it to: to the AI assistant you connected (under that service's terms) and
  to your git host when you publish.
- Secrets for reproducible app state are read from environment variables (`${env:NAME}`), may only be typed in setup
  steps and password fields, and are masked in reports.
- Exports and guides warn when the privacy scan found something; approving a version with a privacy finding needs
  an explicit `glasstake approve <video> --accept-privacy`.
- Never point Glasstake at a screen with private content you do not want filmed; re-shoot in a VM or CI runner.

## Build from source

Requirements: Windows 10 2004+ and the .NET 9 SDK.

```powershell
dotnet build Glasstake.sln -c Release
dotnet test Glasstake.Mcp.Tests -c Release --no-build
```

The installer is built with `installer/build.ps1` (needs Inno Setup 6).

## License

Copyright © 2026 Amir. All rights reserved. Glasstake is proprietary software; see [LICENSE](LICENSE). Third-party
components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
