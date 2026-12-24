using Keypaste.Core.Ipc;

namespace Keypaste.Core.Shell;

/// <summary>
/// The hook each shell runs at its prompt, and the one line a person adds to their shell's startup file to install it.
/// keypaste prints both and never edits a startup file.
/// </summary>
/// <remarks>
/// <para>
/// Each script calls <c>keypaste</c> by the absolute path of the program that printed it, so a later change to
/// <c>PATH</c>, such as a project's own <c>bin</c>, cannot choose what the hook runs (THREATS.md T-39).
/// </para>
/// <para>
/// Everything stays in the shell's memory: no here-document or here-string, which some shells write to a temporary file,
/// and tracing is off while the hook runs, so <c>set -x</c> never prints a value. The hook runs only from the prompt
/// (zsh's <c>precmd</c>, bash's <c>PROMPT_COMMAND</c>, fish's <c>fish_prompt</c> event, PowerShell's <c>prompt</c>) and, in a
/// project folder, once more as a typed command is about to start (<c>preexec</c>, the <c>DEBUG</c> trap, <c>fish_preexec</c>,
/// PSReadLine's <c>PSConsoleHostReadLine</c>), and
/// checks each time that the shell is interactive with a terminal, so <c>zsh -c</c> and scripts never load anything.
/// PowerShell reads keypaste's answer as JSON data and sets each variable with
/// <c>[Environment]::SetEnvironmentVariable</c>; nothing it is sent is run as code.
/// </para>
/// <para>
/// <c>keypaste stage</c> changes the shell itself, which no program it starts can, so zsh, bash and fish answer it with a function
/// and PowerShell reads it from the typed line. A PowerShell function named <c>keypaste</c> would lose a <c>--</c> and piped input.
/// </para>
/// <para>
/// Before an AI agent's command line tool starts, zsh, bash and fish stop exporting the names loaded, so the agent does
/// not inherit them, and export them again at the next prompt. <c>KEYPASTE_HOOK_STRIP</c> lists those tools; set it
/// before the install line to change the list, or to empty to turn this off. It reads the command as typed, so a tool
/// started any other way still inherits the values.
/// </para>
/// </remarks>
public static class ShellScripts
{
    /// <summary>The AI tools whose commands start without the loaded names unless <c>KEYPASTE_HOOK_STRIP</c> says otherwise.</summary>
    public static IReadOnlyList<string> AgentPrograms { get; } = ["claude", "codex", "cursor-agent", "aider"];

    /// <summary>The word <c>keypaste hook</c> takes for a shell.</summary>
    /// <param name="shell">The shell.</param>
    /// <returns>Its word.</returns>
    public static string Word(ShellKind shell) => shell switch
    {
        ShellKind.Zsh => "zsh",
        ShellKind.Bash => "bash",
        ShellKind.Fish => "fish",
        ShellKind.PowerShell => "pwsh",
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "not a shell the hook supports"),
    };

    /// <summary>The shell a word of <c>keypaste hook</c>'s names: <c>zsh</c>, <c>bash</c>, <c>fish</c>, <c>pwsh</c> or <c>powershell</c>.</summary>
    /// <param name="word">The word.</param>
    /// <returns>The shell, or <see cref="ShellKind.Unknown"/>.</returns>
    public static ShellKind Parse(string? word) => word switch
    {
        "pwsh" => ShellKind.PowerShell,
        _ => ShellKinds.Parse(word),
    };

    /// <summary>The line a person adds to their shell's startup file, the same in Settings and in <c>keypaste hook</c>.</summary>
    /// <param name="shell">The shell.</param>
    /// <returns>One line, without its newline.</returns>
    /// <remarks>It names <c>keypaste</c> on <c>PATH</c>, as the person types it; the script it prints names its own absolute path.</remarks>
    public static string InstallLine(ShellKind shell) => shell switch
    {
        ShellKind.Zsh => "eval \"$(keypaste hook init zsh)\"",
        ShellKind.Bash => "eval \"$(keypaste hook init bash)\"",
        ShellKind.Fish => "keypaste hook init fish | source",
        ShellKind.PowerShell => "keypaste hook init pwsh | Out-String | Invoke-Expression",
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "not a shell the hook supports"),
    };

    /// <summary>The startup file <see cref="InstallLine"/> belongs in, as a person names it.</summary>
    /// <param name="shell">The shell.</param>
    /// <returns>The file, such as <c>~/.zshrc</c>.</returns>
    public static string RcFile(ShellKind shell) => shell switch
    {
        ShellKind.Zsh => "~/.zshrc",
        ShellKind.Bash => "~/.bashrc",
        ShellKind.Fish => "~/.config/fish/config.fish",
        ShellKind.PowerShell => "$PROFILE",
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "not a shell the hook supports"),
    };

    /// <summary>The hook for one shell, calling <paramref name="keypastePath"/>.</summary>
    /// <param name="shell">The shell.</param>
    /// <param name="keypastePath">The absolute path of the <c>keypaste</c> the hook runs.</param>
    /// <returns>The script.</returns>
    /// <exception cref="ArgumentException"><paramref name="keypastePath"/> is not absolute or holds a line break.</exception>
    public static string Hook(ShellKind shell, string keypastePath)
    {
        ArgumentNullException.ThrowIfNull(keypastePath);

        if (!Path.IsPathFullyQualified(keypastePath) || keypastePath.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            throw new ArgumentException("the hook needs keypaste's absolute path", nameof(keypastePath));
        }

        var agents = string.Join(' ', AgentPrograms);

        return shell switch
        {
            ShellKind.Zsh => _zsh.Replace("@KEYPASTE@", ShellExport.PosixQuoted(keypastePath), StringComparison.Ordinal)
                .Replace("@AGENTS@", agents, StringComparison.Ordinal),
            ShellKind.Bash => _bash.Replace("@KEYPASTE@", ShellExport.PosixQuoted(keypastePath), StringComparison.Ordinal)
                .Replace("@AGENTS@", agents, StringComparison.Ordinal),
            ShellKind.Fish => _fish.Replace("@KEYPASTE@", ShellExport.FishQuoted(keypastePath), StringComparison.Ordinal)
                .Replace("@AGENTS@", agents, StringComparison.Ordinal),
            ShellKind.PowerShell => _powerShell.Replace("@KEYPASTE@", ShellExport.PowerShellQuoted(keypastePath), StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "not a shell the hook supports"),
        };
    }

    private const string _zsh = """
        # keypaste's shell hook: loads a project folder's stage while keypaste is unlocked. `keypaste hook zsh` prints the install line.
        if [[ -o interactive ]] && (( ! ${+functions[_keypaste_hook]} )); then
          typeset -g _KEYPASTE_FOLDER='' _KEYPASTE_LOADED='' _KEYPASTE_STRIPPED=''
          typeset -g +x _KEYPASTE_FOLDER _KEYPASTE_LOADED _KEYPASTE_STRIPPED
          (( ${+KEYPASTE_HOOK_STRIP} )) || typeset -g KEYPASTE_HOOK_STRIP='@AGENTS@'
          _keypaste_reexport() {
            [[ -n $_KEYPASTE_STRIPPED ]] || return 0
            _KEYPASTE_STRIPPED=''
            local n
            for n in ${(z)_KEYPASTE_LOADED}; do (( ${+parameters[$n]} )) && export $n; done
          }
          _keypaste_run() {
            setopt localoptions localtraps noxtrace noverbose
            trap : INT
            _keypaste_reexport
            local out
            out="$(@KEYPASTE@ hook export zsh --shell-pid $$ --state "${KEYPASTE_HOOK_STATE:-none}" "$@")"
            local rc=$?
            [[ -n $out ]] && eval "$out"
            return $rc
          }
          _keypaste_hook() {
            local s=$?
            setopt localoptions noxtrace noverbose
            [[ -o interactive && -t 0 && -t 2 ]] && _keypaste_run
            return $s
          }
          _keypaste_before() {
            setopt localoptions noxtrace noverbose
            [[ -n $_KEYPASTE_FOLDER ]] || return 0
            local -a words
            words=(${(z)2})
            while (( $#words )) && [[ ${words[1]} == [A-Za-z_]*=* || ${words[1]} == (command|exec|nohup|time|env|noglob|builtin) ]]; do
              shift words
            done
            (( $#words )) || return 0
            [[ -o interactive && -t 0 && -t 2 ]] && _keypaste_run --before="${words[1]:t}"
            [[ -n $_KEYPASTE_LOADED && -n $KEYPASTE_HOOK_STRIP ]] || return 0
            if (( ${${(z)KEYPASTE_HOOK_STRIP}[(Ie)${words[1]:t}]} )); then
              typeset -g +x ${(z)_KEYPASTE_LOADED}
              _KEYPASTE_STRIPPED=1
            fi
          }
          keypaste() {
            if [[ $1 == stage && $# -eq 2 ]]; then
              _keypaste_run --stage "$2"
            else
              command keypaste "$@"
            fi
          }
          autoload -Uz add-zsh-hook
          add-zsh-hook precmd _keypaste_hook
          add-zsh-hook preexec _keypaste_before
        fi

        """;

    private const string _bash = """
        # keypaste's shell hook: loads a project folder's stage while keypaste is unlocked. `keypaste hook bash` prints the install line.
        case $- in *i*)
        if ! declare -F _keypaste_hook >/dev/null; then
          _KEYPASTE_FOLDER=''; _KEYPASTE_LOADED=''; _KEYPASTE_STRIPPED=''; _KEYPASTE_TYPED=''
          export -n _KEYPASTE_FOLDER _KEYPASTE_LOADED _KEYPASTE_STRIPPED _KEYPASTE_TYPED
          [ -n "${KEYPASTE_HOOK_STRIP+x}" ] || KEYPASTE_HOOK_STRIP='@AGENTS@'
          _keypaste_reexport() {
            [ -n "$_KEYPASTE_STRIPPED" ] || return 0
            _KEYPASTE_STRIPPED=''
            local n
            for n in $_KEYPASTE_LOADED; do [ -n "${!n+x}" ] && export "$n"; done
          }
          _keypaste_run() {
            local o=$- out rc pid=$$
            set +xv
            # Git Bash numbers its processes apart from Windows; keypaste checks the Windows one.
            [ -r /proc/$$/winpid ] && read -r pid < /proc/$$/winpid
            _keypaste_reexport
            out=$(@KEYPASTE@ hook export bash --shell-pid "$pid" --state "${KEYPASTE_HOOK_STATE:-none}" "$@")
            rc=$?
            [ -n "$out" ] && eval "$out"
            case $o in *x*) set -x ;; esac
            case $o in *v*) set -v ;; esac
            return $rc
          }
          _keypaste_hook() {
            local s=$?
            case $- in *i*) [ -t 0 ] && [ -t 2 ] && _keypaste_run ;; esac
            return $s
          }
          _keypaste_ready() {
            local s=$?
            _KEYPASTE_TYPED=1
            return $s
          }
          _keypaste_before() {
            [ -n "$_KEYPASTE_FOLDER" ] && [ -z "$COMP_LINE" ] || return 0
            # The prompt's own commands run through here too, before anything is typed.
            case ";${PROMPT_COMMAND[*]};" in *"$BASH_COMMAND"*) return 0 ;; esac
            local re='^[[:space:]]*(([A-Za-z_][A-Za-z0-9_]*=[^[:space:]]*|command|exec|nohup|time|env|builtin)[[:space:]]+)*([^[:space:]]+)'
            [[ $BASH_COMMAND =~ $re ]] || return 0
            local prog=${BASH_REMATCH[3]##*/}
            if [ -n "$_KEYPASTE_TYPED" ]; then
              _KEYPASTE_TYPED=''
              [ -t 0 ] && [ -t 2 ] && _keypaste_run --before="$prog"
            fi
            [ -n "$_KEYPASTE_LOADED" ] && [ -n "$KEYPASTE_HOOK_STRIP" ] || return 0
            case " $KEYPASTE_HOOK_STRIP " in
              *" $prog "*) export -n $_KEYPASTE_LOADED; _KEYPASTE_STRIPPED=1 ;;
            esac
          }
          keypaste() {
            if [ "$1" = stage ] && [ $# -eq 2 ]; then
              _keypaste_run --stage "$2"
            else
              command keypaste "$@"
            fi
          }
          PROMPT_COMMAND="_keypaste_hook${PROMPT_COMMAND:+;$PROMPT_COMMAND}"
          case $(declare -p PROMPT_COMMAND) in
            'declare -a'*) PROMPT_COMMAND+=(_keypaste_ready) ;;
            *) PROMPT_COMMAND="$PROMPT_COMMAND;_keypaste_ready" ;;
          esac
          # Another DEBUG trap stays; then agents' tools inherit the loaded names, and nothing is checked before a command.
          [ -z "$(trap -p DEBUG)" ] && trap '_keypaste_before' DEBUG
        fi
        ;; esac

        """;

    private const string _fish = """
        # keypaste's shell hook: loads a project folder's stage while keypaste is unlocked. `keypaste hook fish` prints the install line.
        if status is-interactive; and not functions -q _keypaste_hook
          set -gu _KEYPASTE_FOLDER ''
          set -gu _KEYPASTE_LOADED
          set -gu _KEYPASTE_STRIPPED
          set -q KEYPASTE_HOOK_STRIP; or set -g KEYPASTE_HOOK_STRIP @AGENTS@
          function _keypaste_reexport
            test -n "$_KEYPASTE_STRIPPED"; or return 0
            set -gu _KEYPASTE_STRIPPED
            for n in $_KEYPASTE_LOADED
              set -q $n; and set -gx $n $$n
            end
          end
          function _keypaste_run
            set -l fish_trace
            _keypaste_reexport
            set -l state $KEYPASTE_HOOK_STATE
            test -n "$state"; or set state none
            @KEYPASTE@ hook export fish --shell-pid $fish_pid --state $state $argv | source
          end
          function _keypaste_hook --on-event fish_prompt
            status is-interactive; or return
            test -t 0; and test -t 2; or return
            _keypaste_run
          end
          function _keypaste_before --on-event fish_preexec
            test -n "$_KEYPASTE_FOLDER"; or return 0
            set -l words (string split -n ' ' -- $argv[1])
            while set -q words[1]; and string match -qr '^([A-Za-z_][A-Za-z0-9_]*=.*|command|exec|env|nohup|time|builtin)$' -- $words[1]
              set -e words[1]
            end
            set -q words[1]; or return 0
            set -l prog (string replace -r '.*/' '' -- $words[1])
            if status is-interactive; and test -t 0; and test -t 2
              _keypaste_run --before=$prog
            end
            test -n "$_KEYPASTE_LOADED"; and test -n "$KEYPASTE_HOOK_STRIP"; or return 0
            if contains -- $prog (string split -n ' ' -- "$KEYPASTE_HOOK_STRIP")
              for n in $_KEYPASTE_LOADED
                set -q $n; and set -gu $n $$n
              end
              set -gu _KEYPASTE_STRIPPED 1
            end
          end
          function keypaste
            if test (count $argv) -eq 2; and test "$argv[1]" = stage
              _keypaste_run --stage $argv[2]
            else
              command keypaste $argv
            end
          end
        end

        """;

    private const string _powerShell = """
        # keypaste's shell hook: loads a project folder's stage while keypaste is unlocked. `keypaste hook pwsh` prints the install line.
        if (-not (Test-Path Function:\__keypaste_run)) {
          $global:__keypaste_folder = $false
          $global:__keypaste_prompt = $function:prompt
          $global:__keypaste_read = $function:PSConsoleHostReadLine
          $global:__keypaste_seen = 0
          function global:__keypaste_run {
            if ([Console]::IsInputRedirected -or [Console]::IsErrorRedirected) { return }
            # Started directly rather than with &, which inside prompt hands keypaste a pipe for its errors, not the console.
            $start = New-Object System.Diagnostics.ProcessStartInfo @KEYPASTE@
            $start.Arguments = "hook export powershell --shell-pid $PID --state $(if ($env:KEYPASTE_HOOK_STATE) { $env:KEYPASTE_HOOK_STATE } else { 'none' })"
            foreach ($word in $args) { $start.Arguments += ' "' + ([string]$word).Replace('"', '') + '"' }
            # PowerShell's location is its own; keypaste reads the folder from the directory it starts in.
            $start.WorkingDirectory = $executionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
            $start.UseShellExecute = $false
            $start.RedirectStandardOutput = $true
            $keypaste = [System.Diagnostics.Process]::Start($start)
            $answer = $keypaste.StandardOutput.ReadToEnd()
            $keypaste.WaitForExit()
            if (-not $answer) { return }
            # Data only: each value is set as it came, and nothing in it is run.
            $data = $answer | ConvertFrom-Json
            # Removed as PowerShell removes one: set to nothing, a variable stays, empty, on some versions.
            foreach ($name in $data.unset) {
              $earlier = [Environment]::GetEnvironmentVariable("KEYPASTE_EARLIER_$name", 'Process')
              Remove-Item -LiteralPath "Env:KEYPASTE_EARLIER_$name", "Env:$name" -ErrorAction SilentlyContinue
              if ($null -ne $earlier) { [Environment]::SetEnvironmentVariable($name, $earlier, 'Process') }
            }
            foreach ($pair in $data.set) {
              $earlier = [Environment]::GetEnvironmentVariable($pair.n, 'Process')
              if ($null -ne $earlier -and -not (Test-Path -LiteralPath "Env:KEYPASTE_EARLIER_$($pair.n)")) {
                [Environment]::SetEnvironmentVariable("KEYPASTE_EARLIER_$($pair.n)", $earlier, 'Process')
              }
              [Environment]::SetEnvironmentVariable($pair.n, $pair.v, 'Process')
            }
            $global:__keypaste_folder = $data.folder
            $env:KEYPASTE_HOOK_STATE = $data.state
          }
          function global:__keypaste_typed([string]$line) {
            if ($line -match '^\s*keypaste(\.exe)?\s+stage\s+["'']?([^\s"'';|&]+)["'']?\s*$') {
              __keypaste_run --stage $Matches[2]
            } elseif ($global:__keypaste_folder -and $line -match '^\s*&?\s*(?:"([^"]+)"|''([^'']+)''|([^\s"'';|&()]+))') {
              $program = ($Matches[1] + $Matches[2] + $Matches[3]) -split '[\\/]' | Select-Object -Last 1
              if ($program) { __keypaste_run "--before=$program" }
            }
          }
          if ($global:__keypaste_read) {
            function global:PSConsoleHostReadLine {
              $line = & $global:__keypaste_read
              __keypaste_typed $line
              $line
            }
          }
          function global:prompt {
            # Without PSReadLine nothing sees a command before it runs, so keypaste stage is read from the history here.
            $last = if (-not $global:__keypaste_read) { Get-History -Count 1 }
            if ($last -and $last.Id -ne $global:__keypaste_seen -and $last.CommandLine -match '^\s*keypaste(\.exe)?\s+stage\s') {
              $global:__keypaste_seen = $last.Id
              __keypaste_typed $last.CommandLine
            } else {
              __keypaste_run
            }
            if ($global:__keypaste_prompt) { & $global:__keypaste_prompt } else { "PS $($executionContext.SessionState.Path.CurrentLocation)$('>' * ($nestedPromptLevel + 1)) " }
          }
        }

        """;
}
