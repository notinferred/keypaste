# First-sign-in setup can cover the hosted Windows Arm desktop even when UI Automation exposes no children.
# Hide only the verified setup window without answering it. Windows PowerShell supplies .NET Framework UI Automation.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ARCH -ne 'ARM64' -or
    $env:GITHUB_JOB -notin @('install', 'exercise')) {
  throw 'Only the hosted Windows Arm desktop install and upgrade jobs can prepare this screen.'
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -Name Setup -Namespace Keypaste -MemberDefinition @'
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int command);
public const int SW_HIDE = 0;

[DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
[DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
private static extern int GetPackageFamilyName(IntPtr process, ref uint length, System.Text.StringBuilder family);

public static bool HasPackageFamily(uint processId, string expected) {
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
    if (process == IntPtr.Zero) return false;
    try {
        uint length = (uint)expected.Length + 1;
        var family = new System.Text.StringBuilder((int)length);
        return GetPackageFamilyName(process, ref length, family) == 0 && family.ToString() == expected;
    } finally {
        CloseHandle(process);
    }
}
'@

function OwnerId([IntPtr]$handle) {
  [uint32]$ownerId = 0
  [void][Keypaste.Setup]::GetWindowThreadProcessId($handle, [ref]$ownerId)
  return $ownerId
}

function Refuse([string]$reason) {
  throw "$reason. Refusing desktop input."
}

function RequireWindowIdentity($window, $owner) {
  if ($window.Current.ProcessId -ne $owner.Id) { Refuse 'UI Automation and Windows disagree on the window owner' }
  if ($window.Current.Name -cne 'Microsoft account') { Refuse 'The setup window title does not match' }
}

function RequireShellState([IntPtr]$desktop, [uint32]$explorerId, [IntPtr]$expectedFront) {
  $shell = Get-Process -Id $explorerId
  if ($shell.Id -ne $explorerId -or $shell.SessionId -ne $owner.SessionId -or $shell.ProcessName -ne 'explorer' -or
      -not [string]::Equals($shell.Path, "$env:SystemRoot\explorer.exe", [StringComparison]::OrdinalIgnoreCase)) {
    Refuse 'Could not verify the Explorer process in the setup session'
  }
  if ([Keypaste.Setup]::GetShellWindow() -ne $desktop -or (OwnerId $desktop) -ne $explorerId -or
      -not [Keypaste.Setup]::IsWindowVisible($desktop) -or (OwnerId $handle) -ne $owner.Id -or
      [Keypaste.Setup]::IsWindowVisible($handle) -or [Keypaste.Setup]::GetForegroundWindow() -ne $expectedFront) {
    Refuse 'The Explorer desktop, hidden setup window or expected foreground changed'
  }
}

function Visible($info) {
  if ($info.IsOffscreen) { return $false }
  $bounds = $info.BoundingRectangle
  return $bounds.Width -gt 0 -and $bounds.Height -gt 0
}

function RequireSetupWindow($window, $headings, [string]$text) {
  if ($null -eq $headings) { Refuse 'The heading query returned no collection' }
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
  # The hosted Arm setup screen can expose no children. Only a complete empty read permits package identity in place of the heading.
  if (-not $limited -and $headings.Count -eq 0 -and $seen -eq 0 -and $null -eq $node) {
    $info = $window.Current
    if (-not [string]::Equals($owner.Path, $wwaHost, [StringComparison]::OrdinalIgnoreCase) -or
        $info.ClassName -cne 'Windows.UI.Core.CoreWindow' -or $info.IsOffscreen -ne $false -or
        -not (Visible $info) -or -not [Keypaste.Setup]::IsWindowVisible($handle)) {
      Refuse 'An empty automation tree requires the visible Windows setup host'
    }
    if (-not [Keypaste.Setup]::HasPackageFamily($owner.Id, $setupFamily)) {
      Refuse 'Could not verify the package family of the Windows setup host'
    }
    if ($null -ne $walker.GetFirstChild($window, $cache) -or $timer.Elapsed.TotalSeconds -ge 10) {
      Refuse 'Could not confirm that the setup automation tree is still empty'
    }
    Write-Output 'Verified the Windows setup package with an empty automation tree.'
    return
  }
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
$setupFamily = 'Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy'
$cloud = "$env:SystemRoot\SystemApps\$setupFamily"
$wwaHost = "$env:SystemRoot\System32\WWAHost.exe"
$hosts = @(
  "$env:SystemRoot\System32\ApplicationFrameHost.exe"
  $wwaHost
  "$cloud\CloudExperienceHostBroker.exe"
  "$cloud\CloudExperienceHost.exe"
)
if ($owner.SessionId -ne (Get-Process -Id $PID).SessionId) { Refuse 'The setup window belongs to another session' }
if ($owner.Path -notin $hosts) { Refuse 'The window owner is not an expected Windows setup host' }
RequireWindowIdentity $window $owner
RequireSetupWindow $window $prompts $headingText

# The window or its owner might have changed while UI Automation read the screen.
RequireWindowIdentity $window $owner
if ([Keypaste.Setup]::GetForegroundWindow() -ne $handle -or (OwnerId $handle) -ne $owner.Id) {
  Refuse 'The setup window or its owner changed'
}
# ShowWindow reports prior visibility. Verify the resulting visibility and focus separately.
if (-not [Keypaste.Setup]::ShowWindow($handle, [Keypaste.Setup]::SW_HIDE)) {
  Refuse 'The Windows setup window was no longer visible at the hide request'
}

# A focus change can briefly leave no foreground window. Wait for a stable handoff to another process.
$deadline = [DateTime]::UtcNow.AddSeconds(5)
$hidden = $away = $false
$previous = [IntPtr]::Zero
$clear = 0
do {
  $visible = [Keypaste.Setup]::IsWindowVisible($handle)
  $front = [Keypaste.Setup]::GetForegroundWindow()
  $foreground = $front -eq $handle
  $frontVisible = $front -ne [IntPtr]::Zero -and [Keypaste.Setup]::IsWindowVisible($front)
  $sameOwner = (OwnerId $handle) -eq $owner.Id
  if (-not $sameOwner -or ($hidden -and $visible) -or ($away -and $foreground)) { break }
  $hidden = -not $visible
  $away = $away -or ($front -ne [IntPtr]::Zero -and -not $foreground)
  if ($front -ne $previous) { $clear = 0 }
  $previous = $front
  if ($hidden -and $front -ne [IntPtr]::Zero -and -not $foreground) {
    $currentOwner = OwnerId $front
    if ($clear -gt 0 -and $frontOwner -ne $currentOwner) { Refuse 'The new foreground window changed owners' }
    $frontOwner = $currentOwner
    if ($frontOwner -eq 0 -or $frontOwner -eq $owner.Id) { Refuse 'The foreground did not pass to another process' }
    if ($frontVisible) { $clear++ } else { $clear = 0 }
    if ($clear -ge 5) {
      $next = $auto::FromHandle($front)
      if (-not $next -or $next.Current.ProcessId -ne $frontOwner -or $null -eq $next.Current.Name -or
          $next.Current.Name -ceq 'Microsoft account') {
        Refuse 'Could not rule out a replacement Windows setup window'
      }
      if ([Keypaste.Setup]::GetForegroundWindow() -ne $front -or [Keypaste.Setup]::IsWindowVisible($handle) -or
          -not [Keypaste.Setup]::IsWindowVisible($front) -or (OwnerId $handle) -ne $owner.Id -or
          (OwnerId $front) -ne $frontOwner) {
        Refuse 'The desktop changed during the final setup check'
      }
      Write-Output 'Hid the verified Windows setup window without answering it.'
      return
    }
  }
  Start-Sleep -Milliseconds 100
} while ([DateTime]::UtcNow -lt $deadline)
# A hidden setup window can retain focus. Only the verified shell desktop may receive one explicit request.
if ($sameOwner -and $hidden -and -not $visible -and $foreground -and -not $frontVisible -and -not $away) {
  $desktop = [Keypaste.Setup]::GetShellWindow()
  if ($desktop -eq [IntPtr]::Zero -or $desktop -eq $handle) { Refuse 'No separate shell desktop is available' }
  $explorerId = OwnerId $desktop
  if ($explorerId -eq 0 -or $explorerId -eq $owner.Id) { Refuse 'No separate shell process is available' }
  RequireWindowIdentity $window $owner
  RequireShellState $desktop $explorerId $handle
  if (-not [Keypaste.Setup]::SetForegroundWindow($desktop)) { Refuse 'Windows denied focus to the Explorer desktop' }
  for ($sample = 0; $sample -lt 5; $sample++) {
    Start-Sleep -Milliseconds 100
    RequireShellState $desktop $explorerId $desktop
  }
  Write-Output 'The verified Explorer desktop took focus while Windows setup stayed hidden.'
  return
}
Refuse "Windows setup did not stay clear (visible $visible, foreground $foreground, same owner $sameOwner, ever hidden $hidden, ever away $away, foreground visible $frontVisible)"
