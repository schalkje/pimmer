# Start Claude Code in the root of this checkout, from any folder.
# Extra arguments go to claude, for example: .\scripts\claude.ps1 --continue
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot) -ErrorAction Stop
try { claude @args } finally { Pop-Location }
exit $LASTEXITCODE
