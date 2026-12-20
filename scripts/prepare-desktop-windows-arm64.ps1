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

function Refuse([string]$reason) {
  throw "$reason. Refusing desktop input."
}

function Visible($info) {
  if ($info.IsOffscreen) { return $false }
  $bounds = $info.BoundingRectangle
  return $bounds.Width -gt 0 -and $bounds.Height -gt 0
}

function RequireVisibleHeading($window, $headings, [string]$text) {
  foreach ($heading in $headings) {
    if (Visible $heading.Current) { return }
  }

  # A web view can expose a wrapped heading only as separate lines in the raw tree.
  $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
  $types = [System.Windows.Automation.ControlType]
  $cache = New-Object System.Windows.Automation.CacheRequest
  $cache.TreeFilter = [System.Windows.Automation.Automation]::RawViewCondition
  foreach ($property in @($auto::NameProperty, $auto::ControlTypeProperty, $auto::IsOffscreenProperty,
      $auto::BoundingRectangleProperty, $auto::IsTextPatternAvailableProperty)) {
    $cache.Add($property)
  }

  # Cache the properties with each step and bound the work even if the provider keeps returning nodes.
  $parents = New-Object System.Collections.Queue
  $parents.Enqueue($window)
  $seen = $visible = $documents = $providers = 0
  $timer = [Diagnostics.Stopwatch]::StartNew()
  :walk while ($parents.Count -and $timer.Elapsed.TotalSeconds -lt 10) {
    $prefix = ''
    $node = $walker.GetFirstChild($parents.Dequeue(), $cache)
    while ($node -and $timer.Elapsed.TotalSeconds -lt 10) {
      $parents.Enqueue($node)
      $info = $node.Cached
      $seen++
      if ($info.ControlType -eq $types::Document) { $documents++ }
      if ($node.GetCachedPropertyValue($auto::IsTextPatternAvailableProperty)) { $providers++ }

      # Only consecutive visible text siblings can complete a prefix of the exact heading.
      $line = ''
      if (Visible $info) {
        $visible++
        $name = ([string]$info.Name -replace '\s+', ' ').Trim()
        if ($text.Equals($name)) { return }
        if ($info.ControlType -eq $types::Text) { $line = $name }
      }
      if ($line -and $text.StartsWith("$line ", [StringComparison]::Ordinal)) {
        $prefix = $line
      } elseif ($line -and $prefix) {
        $prefix += " $line"
        if ($text.Equals($prefix)) { return }
        if (-not $text.StartsWith("$prefix ", [StringComparison]::Ordinal)) { $prefix = '' }
      } else {
        $prefix = ''
      }

      if ($seen -ge 256 -or $timer.Elapsed.TotalSeconds -ge 10) { break walk }
      $node = $walker.GetNextSibling($node, $cache)
    }
  }
  $limited = $seen -ge 256 -or $timer.Elapsed.TotalSeconds -ge 10
  Refuse "No visible privacy heading (raw nodes $seen, visible $visible, documents $documents, text providers $providers, limit reached $limited)"
}

$handle = [Keypaste.Setup]::GetForegroundWindow()
if ($handle -eq [IntPtr]::Zero) { return }
$auto = [System.Windows.Automation.AutomationElement]
$window = $auto::FromHandle($handle)
$headingText = 'Choose privacy settings for your device'
$heading = New-Object System.Windows.Automation.PropertyCondition($auto::NameProperty, $headingText)
$prompts = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $heading)
if ($prompts.Count -eq 0 -and $window.Current.Name -cne 'Microsoft account') { return }

$owner = Get-Process -Id (OwnerId $handle)
$cloud = "$env:SystemRoot\SystemApps\Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy"
$hosts = @(
  "$env:SystemRoot\System32\ApplicationFrameHost.exe"
  "$env:SystemRoot\System32\WWAHost.exe"
  "$cloud\CloudExperienceHostBroker.exe"
  "$cloud\CloudExperienceHost.exe"
)
if ($owner.SessionId -ne (Get-Process -Id $PID).SessionId) { Refuse 'The setup window belongs to another session' }
if ($owner.Path -notin $hosts) { Refuse 'The window owner is not an expected Windows setup host' }
if ($window.Current.ProcessId -ne $owner.Id) { Refuse 'UI Automation and Windows disagree on the window owner' }
if ($window.Current.Name -cne 'Microsoft account') { Refuse 'The setup window title does not match' }
RequireVisibleHeading $window $prompts $headingText

# The foreground might have changed while UI Automation read the screen.
if ([Keypaste.Setup]::GetForegroundWindow() -ne $handle -or (OwnerId $handle) -ne $owner.Id) {
  Refuse 'The setup window or its owner changed'
}
if (-not [Keypaste.Setup]::ShowWindowAsync($handle, 0)) {
  Refuse 'Could not hide Windows privacy setup'
}
$deadline = [DateTime]::UtcNow.AddSeconds(5)
do {
  if (-not [Keypaste.Setup]::IsWindowVisible($handle) -and [Keypaste.Setup]::GetForegroundWindow() -ne $handle) {
    Write-Output 'Hid Windows privacy setup without answering it.'
    return
  }
  Start-Sleep -Milliseconds 100
} while ([DateTime]::UtcNow -lt $deadline)
Refuse 'Windows privacy setup still covers the desktop'
