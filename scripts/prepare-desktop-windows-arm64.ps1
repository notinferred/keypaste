# The Windows 11 Arm runner can start its desktop tests behind first-sign-in privacy setup.
# Hide that one screen without answering it. Windows PowerShell loads UI Automation from the .NET Framework.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ARCH -ne 'ARM64' -or
    $env:GITHUB_JOB -notin @('install', 'exercise')) {
  throw 'Only the hosted Windows Arm desktop install and upgrade jobs can prepare this screen.'
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -Name Setup -Namespace Keypaste -MemberDefinition @'
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int command);
'@

function OwnerId([IntPtr]$handle) {
  [uint32]$ownerId = 0
  [void][Keypaste.Setup]::GetWindowThreadProcessId($handle, [ref]$ownerId)
  return $ownerId
}

$handle = [Keypaste.Setup]::GetForegroundWindow()
if ($handle -eq [IntPtr]::Zero) { return }
$auto = [System.Windows.Automation.AutomationElement]
$window = $auto::FromHandle($handle)
$heading = New-Object System.Windows.Automation.PropertyCondition($auto::NameProperty, 'Choose privacy settings for your device')
$prompt = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $heading)
if (-not $prompt -and $window.Current.Name -cne 'Microsoft account') { return }

$owner = Get-Process -Id (OwnerId $handle)
$cloud = "$env:SystemRoot\SystemApps\Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy"
$hosts = @(
  "$env:SystemRoot\System32\ApplicationFrameHost.exe"
  "$env:SystemRoot\System32\WWAHost.exe"
  "$cloud\CloudExperienceHostBroker.exe"
  "$cloud\CloudExperienceHost.exe"
)
$detail = "process $($owner.Id) ($($owner.Path)), class $($window.Current.ClassName)"
if ($owner.SessionId -ne (Get-Process -Id $PID).SessionId -or $owner.Path -notin $hosts -or
    $window.Current.ProcessId -ne $owner.Id -or $window.Current.Name -cne 'Microsoft account' -or
    -not $prompt -or $prompt.Current.IsOffscreen -or
    $prompt.Current.BoundingRectangle.Width -le 0 -or $prompt.Current.BoundingRectangle.Height -le 0) {
  throw "Cannot verify Windows privacy setup in $detail. Refusing desktop input."
}

# The foreground might have changed while UI Automation read the screen.
if ([Keypaste.Setup]::GetForegroundWindow() -ne $handle -or (OwnerId $handle) -ne $owner.Id) {
  throw "The setup window changed in $detail. Refusing desktop input."
}
if (-not [Keypaste.Setup]::ShowWindowAsync($handle, 0)) {
  throw "Could not hide Windows privacy setup in $detail. Refusing desktop input."
}
$deadline = [DateTime]::UtcNow.AddSeconds(5)
do {
  if (-not [Keypaste.Setup]::IsWindowVisible($handle) -and [Keypaste.Setup]::GetForegroundWindow() -ne $handle) {
    Write-Output "Hid Windows privacy setup in $detail without answering it."
    return
  }
  Start-Sleep -Milliseconds 100
} while ([DateTime]::UtcNow -lt $deadline)
throw "Windows privacy setup still covers the desktop in $detail. Refusing desktop input."
