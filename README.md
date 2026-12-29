<p align="center">
  <img src="assets/pimmer-logo.png" alt="Pimmer — Privileged access. Simplified." width="480">
</p>

A fast, local Windows app for Microsoft Entra **PIM**. It covers Entra roles, PIM for Groups and Azure resource roles, for one or more accounts side by side.

Features:
- Search, with Ctrl+K and Enter to activate
- Favorites
- Custom groups, with one-click group activation
- Recent activations
- Active view with countdowns, extend and deactivate
- Pending requests
- Policy-aware activation dialog (always shown, Enter confirms) for duration, justification and ticket requirements
- Justifications are remembered per role, group or resource, and per custom group: only messages used there before are offered, to pick or to change, and one can be the default
- Conditional Access step-up

No app registration and no backend: it signs in as you via the Windows broker (WAM), using the Microsoft Graph PowerShell and Azure PowerShell client IDs. Both are configurable in Settings.

## Screenshots

These show demo mode, with made-up accounts and roles.

All roles, of every type and account, in one list:

![The All view of Pimmer: Entra roles, PIM groups and Azure resource roles of two accounts in one list, with two active, one waiting for approval and the others ready to activate](assets/all-roles.png)

Active roles, with the time left and buttons to extend or deactivate:

![The Active view of Pimmer: three active roles, each with a countdown, an Extend button and a stop button, and a message that Contributor on rg-webshop-test was activated](assets/active.png)

## Run

Requires the .NET 10 SDK and the WebView2 runtime.

```powershell
dotnet run --project src\Pimmer.App
# isolated second instance / data folder:
dotnet run --project src\Pimmer.App -- --profile admin
dotnet test
```

To try the app or check a change to its user interface without a tenant, start it in demo mode, with made-up accounts and roles:

```powershell
dotnet run --project src\Pimmer.App -- --demo
# go through an activation and save screenshots of it, in artifacts\screenshots or in -OutDir <folder>:
.\scripts\demo-screenshots.ps1
```

Demo mode never signs in, does not touch your own Pimmer data, and shows a **DEMO** badge. It exists only in debug builds, such as those of `dotnet run`, not in the installed app.

Click **Sign in** and use **＋** in the top bar to add your second (admin) account. Account labels and colours are set in ⚙ Settings. Data is stored in `%LOCALAPPDATA%\Pimmer`. Tokens stay in the DPAPI-protected MSAL/WAM cache.

Pimmer requests only permissions your tenant has already granted to these Microsoft apps (`/.default`), so no consent or approval screen should appear. If you see "Approval required", cancel it and check that you're running the latest build. Tokens are delegated: Pimmer can never do more than your account can do in the portal.

## Work on Pimmer with Claude Code

```powershell
.\scripts\claude.ps1             # starts Claude Code in this checkout, from any folder
.\scripts\claude.ps1 --continue  # extra arguments go to claude
```

## Install (installer)

`Pimmer-Setup-<version>.exe` installs per user (no admin rights, no .NET needed) to `%LOCALAPPDATA%\Programs\Pimmer`, with a Start menu entry, optional desktop shortcut and uninstaller. Upgrading in place keeps your data in `%LOCALAPPDATA%\Pimmer`. The installer is unsigned, so SmartScreen may warn.

Silent install, optionally pre-seeding settings for a department rollout:

```powershell
.\Pimmer-Setup-1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TenantId=contoso.com /GraphClientId=<guid> /ArmClientId=<guid>
```

Those values are written to `defaults.json` in the install folder (a `defaults.json` next to the installer is copied instead if no switches are given). They only seed Settings on a user's first run and never overwrite existing settings. A silent uninstall keeps user data; add `/REMOVEDATA` to delete it.

Build it with [Inno Setup](https://jrsoftware.org/inno-setup/downloads) 6 or 7 installed:

```powershell
.\scripts\build-installer.ps1 -Version 1.0.0   # → artifacts\Pimmer-Setup-1.0.0.exe
```

Pushing a `v*` tag builds it in GitHub Actions and attaches it to a release.

The build needs access to nuget.org. It fails when a package or the bundled .NET runtime has a known high or critical vulnerability, or when that could not be checked. [Design](docs/design.md), section 11, says what to do then.

## Install (shortcut)

```powershell
.\scripts\publish.ps1                 # Release build → %LOCALAPPDATA%\Programs\Pimmer + Start menu & desktop shortcuts
.\scripts\publish.ps1 -SelfContained  # bundle the .NET runtime (for machines without .NET 10)
```

Re-run the script to update; it stops a running installed instance before replacing it. It makes the same vulnerability checks as the installer build, before it touches the installed app. The bundled runtime is only checked with `-SelfContained`; otherwise keep .NET 10 on the machine up to date yourself. For a second isolated instance, copy the shortcut and add `--profile admin` to its target.

Run the published app via the **Pimmer** Start menu/desktop shortcut, or:

```powershell
& "$env:LOCALAPPDATA\Programs\Pimmer\Pimmer.exe"
& "$env:LOCALAPPDATA\Programs\Pimmer\Pimmer.exe" --profile admin   # isolated second instance
```

From cmd.exe or Win+R use `%LOCALAPPDATA%\Programs\Pimmer\Pimmer.exe` instead.

## Docs

- [Research](docs/research.md)
- [Requirements](docs/requirements.md)
- [Design](docs/design.md). §12 lists what the MVP implements and where it deviates.

## Copyright

Copyright © 2026 schalken.net
