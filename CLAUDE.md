<!-- gimli:begin -->
## How work happens here

This repository follows the Gimli development lifecycle. Gimli is a Claude
Code plugin, `gimli@gimli`: its stage skills are `/gimli:<stage>`, its agents
`gimli:<kind>`, and its process documents and scripts ship in the plugin. A
path written `${CLAUDE_PLUGIN_ROOT}/...` below is in the installed plugin,
where the skills read and run it. Claude Code fills that variable in only in
a skill's text: outside a skill, run the stage's `/gimli:<stage>` skill, or
use the plugin's folder that `claude plugin list` shows. How to install the plugin, set a repository
up with `/gimli:setup` and update to a new release is in
[Gimli's installing guide](https://github.com/schalkje/Gimli/blob/main/docs/installing.md).

- Every change starts as a GitHub issue created from the work item template.
  Do not start implementation from an informal request; create or refine an
  issue first.
- Follow the stages in `${CLAUDE_PLUGIN_ROOT}/docs/lifecycle.md` in order:
  Refine, Plan, Build, Test, Evidence, Assess, Review, Merge. Each stage has
  entry and exit criteria. Do not skip a stage or declare one complete
  without meeting its exit criteria. A stage with a skill is run as
  `/gimli:<stage> <issue>`, which hands on to the next stage's skill; the
  table at the end of the lifecycle says which stages have one.
- Assess risk using `${CLAUDE_PLUGIN_ROOT}/docs/risk-assessment.md`. Every
  change gets an AI review; the risk tier decides what human review it needs
  on top of that.
- Mark a pull request ready for review only when the Evidence stage is
  complete: marking it ready starts the AI review on GitHub
  (`.github/workflows/claude-code-review.yml`). It reviews a pull request
  once; if that review skipped, did not finish, or predates later commits,
  run `/code-review <pr>` on the final diff.
  `@claude` in a comment asks Claude for an explanation or a fix. Both
  workflows need the Claude GitHub App and the `CLAUDE_CODE_OAUTH_TOKEN`
  secret.
- Use the `gh` CLI for all GitHub interaction: reading and updating issues,
  commenting, creating pull requests, applying labels.
- Move issues between stages with
  `sh "${CLAUDE_PLUGIN_ROOT}/scripts/stage.sh" <issue> <stage> [note]`, and
  set the risk tier with
  `sh "${CLAUDE_PLUGIN_ROOT}/scripts/risk.sh" <issue> <tier> [note]`, never
  by editing `stage:*` or `risk:*` labels directly. See
  `${CLAUDE_PLUGIN_ROOT}/scripts/README.md`.
- Changes reach `main` only through a squash-merged pull request. Where
  `/gimli:setup --ruleset` has applied the `protect-main` ruleset
  (`${CLAUDE_PLUGIN_ROOT}/scripts/protect-main.sh`), GitHub enforces it with
  no bypass for anyone; see
  `${CLAUDE_PLUGIN_ROOT}/docs/repository-settings.md`. Everything else in
  Review, including human approval, is a process rule GitHub does not check.
- Merge a `risk:high` or higher pull request, or one that adds
  an ADR, only on the owner's explicit instruction in that session, and record
  it in a pull request comment first:
  `Human approval: <owner> instructed the merge on <date>.` `/gimli:merge`
  follows this rule: it merges `risk:low` and `risk:medium` pull requests that
  meet the Review exit criteria with no human step, except one that adds an
  ADR, which stays with the owner. It waits while a person's objection is
  open, and for `risk:medium` records a `Standing approval:` comment first, as
  Review in `${CLAUDE_PLUGIN_ROOT}/docs/lifecycle.md` says.
- Do not change, disable or delete the ruleset or the repository's merge
  settings unless the owner asks in that session. The admin credentials Claude
  runs with could; that is why this rule exists.
- Record decisions and evidence in GitHub, not only in the conversation. Plans
  go on the issue as a `## Plan` comment, which for a large change links to its
  change folder in `docs/changes/`; test evidence goes in the pull request body.
<!-- gimli:end -->

# Pimmer

A Windows app for activating Privileged Identity Management roles. What it
does is in `README.md` and `docs/requirements.md`, how it is built in
`docs/design.md`.

## Testing

The test commands `/gimli:test` proves, by CI or by a local run, from the
repository root. `.github/workflows/app-ci.yml` runs the same commands with
the same text; change both together.

- `dotnet build`: compiles the whole solution, including the Windows app,
  which `dotnet test` does not build. It fails when a direct or transitive
  package has a known high or critical vulnerability (`NU1903`, `NU1904`);
  `docs/design.md`, section 11, says what that check does not cover, and
  what release builds check on top of it.
- `dotnet test`: runs the unit tests of `Pimmer.Core` and of
  `Pimmer.ReleaseCheck`, the tool that checks release builds.

The release scripts have their own tests, which make full builds and need
nuget.org. When you change `scripts/`, `tests/scripts/`,
`tools/Pimmer.ReleaseCheck/`, a `.csproj`, `Directory.Build.props`,
`global.json` or `nuget.config`, run `.\tests\scripts\run.ps1` once in
Windows PowerShell 5.1 (`powershell`) and once in PowerShell 7 (`pwsh`). Two
scripts are excepted, because no release build uses them:
`scripts/demo-screenshots.ps1` and `scripts/claude.ps1`. The tests need
Pester 6.3.0, and `run.ps1` says how to install it.
`.github/workflows/release-scripts.yml` runs it in both, only for those
changes and for every push to `main`. It is not in the list above because
Gimli runs every command there for every pull request.

## Conventions

- Branch names: `<type>/<short-description>`, for example
  `feature/default-pim-link` or `fix/activation-status`. Reference the issue
  number in the pull request.
- Commit messages: imperative mood, one logical change per commit.
