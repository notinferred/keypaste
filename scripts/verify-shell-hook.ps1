# Proves the shipped PowerShell hook installs from its one line, never loads outside an interactive console, and that
# keypaste refuses a hook export without one (THREATS.md T-65). PowerShell 5.1 and 7 both run it.
#
# A hosted runner gives PowerShell no console, so the load itself is not exercised here: ShellExportTests sets every
# adversarial value from keypaste's JSON as the hook does, and verify-shell-hook.sh loads through the app's own authority.
#
# NEGATIVE CONTROL: this fails if the install line errors, if a prompt without a console asks anything or sets a
# variable, or if hook export answers a redirected console with anything but an unload.
#
# Usage:  scripts/verify-shell-hook.ps1
# Env:    KEYPASTE_BIN  path to the keypaste binary  (default: the Release build)

$ErrorActionPreference = 'Stop'

function Fail([string]$why) { Write-Error "verify-shell-hook: FAILED - $why"; exit 1 }

# keypaste with its stderr dropped; PowerShell 5.1 under 'Stop' turns a native program's stderr into a terminating error even when redirected.
function Invoke-Keypaste {
    $ErrorActionPreference = 'Continue'
    $input | & $keypaste @args 2>$null
}

$keypaste = $env:KEYPASTE_BIN
if (-not $keypaste) { $keypaste = Join-Path $PSScriptRoot '..\artifacts\bin\Keypaste.Cli\release\keypaste.exe' }
if (-not (Test-Path $keypaste)) { $keypaste = "$keypaste.exe" }
if (-not (Test-Path $keypaste)) { Fail "no keypaste at $keypaste" }
$keypaste = (Resolve-Path $keypaste).Path

$work = Join-Path ([IO.Path]::GetTempPath()) ("kph-" + [Guid]::NewGuid().ToString('n').Substring(0, 8))
New-Item -ItemType Directory -Path (Join-Path $work 'acme'), (Join-Path $work 'home') | Out-Null
$env:KEYPASTE_HOME = Join-Path $work 'home'
$env:KEYPASTE_VAULT = Join-Path $work 'vault.kdbx'
Remove-Item Env:\CLAUDECODE -ErrorAction SilentlyContinue

try {
    $line = Invoke-Keypaste hook pwsh
    if ($line -ne 'keypaste hook init pwsh | Out-String | Invoke-Expression') { Fail "hook pwsh printed '$line'" }

    # A folder file naming a project, so the folder has something the hook could load were a console there; the console check refuses first.
    Set-Content -Path (Join-Path $work 'acme\.env.keypaste') -Value '[acme id=gatefold]' -Encoding ascii

    # The install line, with this build's keypaste in place of the one on PATH.
    & $keypaste hook init pwsh | Out-String | Invoke-Expression
    if (-not (Test-Path Function:\__keypaste_run)) { Fail 'the hook defined no function' }

    Set-Location (Join-Path $work 'acme')
    $env:KP_GATE = 'earlier'
    prompt | Out-Null
    if ($env:KP_GATE -ne 'earlier' -or $global:__keypaste_state -ne 'none') { Fail 'a prompt without a console changed the environment' }

    $state = 'v1.' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(
        '{"folder":"x","loaded":["KP_GATE"],"declined":false,"noted":false}')).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    $answer = 'no console' | Invoke-Keypaste hook export powershell --shell-pid $PID --state $state
    if ($LASTEXITCODE -eq 0) { Fail 'hook export answered without a console' }
    $data = ($answer -join "`n") | ConvertFrom-Json
    if (@($data.set).Count -ne 0 -or @($data.unset) -notcontains 'KP_GATE') { Fail "hook export without a console did not only unload: $answer" }

    # The refused export above left its exit code, which the runner's PowerShell step would report as the script's.
    $global:LASTEXITCODE = 0
    Write-Output 'verify-shell-hook: PASSED'
}
finally {
    Set-Location $PSScriptRoot
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
