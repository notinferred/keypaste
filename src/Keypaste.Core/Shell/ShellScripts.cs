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
/// (zsh's <c>precmd</c>, bash's <c>PROMPT_COMMAND</c>, fish's <c>fish_prompt</c> event, PowerShell's <c>prompt</c>), and
/// checks each time that the shell is interactive with a terminal, so <c>zsh -c</c> and scripts never load anything.
/// PowerShell reads keypaste's answer as JSON data and sets each variable with
/// <c>[Environment]::SetEnvironmentVariable</c>; nothing it is sent is run as code.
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
          typeset -g _KEYPASTE_HOOK='' _KEYPASTE_LOADED='' _KEYPASTE_STRIPPED=''
          typeset -g +x _KEYPASTE_HOOK _KEYPASTE_LOADED _KEYPASTE_STRIPPED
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
            out="$(@KEYPASTE@ hook export zsh --shell-pid $$ --state "${_KEYPASTE_HOOK:-none}" "$@")"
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
          _keypaste_strip() {
            setopt localoptions noxtrace noverbose
            [[ -n $_KEYPASTE_LOADED && -n $KEYPASTE_HOOK_STRIP ]] || return 0
            local -a words
            words=(${(z)2})
            while (( $#words )) && [[ ${words[1]} == [A-Za-z_]*=* || ${words[1]} == (command|exec|nohup|time|env|noglob|builtin) ]]; do
              shift words
            done
            (( $#words )) || return 0
            if (( ${${(z)KEYPASTE_HOOK_STRIP}[(Ie)${words[1]:t}]} )); then
              typeset -g +x ${(z)_KEYPASTE_LOADED}
              _KEYPASTE_STRIPPED=1
            fi
          }
          keypaste() {
            if [[ $1 == stage && $# -eq 2 ]]; then
              _keypaste_run --stage "$2"
            elif [[ $1 == run ]]; then
              KEYPASTE_HOOK_STATE="${_KEYPASTE_HOOK:-none}" command keypaste "$@"
            else
              command keypaste "$@"
            fi
          }
          autoload -Uz add-zsh-hook
          add-zsh-hook precmd _keypaste_hook
          add-zsh-hook preexec _keypaste_strip
        fi

        """;

    private const string _bash = """
        # keypaste's shell hook: loads a project folder's stage while keypaste is unlocked. `keypaste hook bash` prints the install line.
        case $- in *i*)
        if ! declare -F _keypaste_hook >/dev/null; then
          _KEYPASTE_HOOK=''; _KEYPASTE_LOADED=''; _KEYPASTE_STRIPPED=''
          export -n _KEYPASTE_HOOK _KEYPASTE_LOADED _KEYPASTE_STRIPPED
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
            out=$(@KEYPASTE@ hook export bash --shell-pid "$pid" --state "${_KEYPASTE_HOOK:-none}" "$@")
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
          _keypaste_strip() {
            [ -n "$_KEYPASTE_LOADED" ] && [ -n "$KEYPASTE_HOOK_STRIP" ] || return 0
            local re='^[[:space:]]*(([A-Za-z_][A-Za-z0-9_]*=[^[:space:]]*|command|exec|nohup|time|env|builtin)[[:space:]]+)*([^[:space:]]+)'
            [[ $BASH_COMMAND =~ $re ]] || return 0
            local prog=${BASH_REMATCH[3]##*/}
            case " $KEYPASTE_HOOK_STRIP " in
              *" $prog "*) export -n $_KEYPASTE_LOADED; _KEYPASTE_STRIPPED=1 ;;
            esac
          }
          keypaste() {
            if [ "$1" = stage ] && [ $# -eq 2 ]; then
              _keypaste_run --stage "$2"
            elif [ "$1" = run ]; then
              KEYPASTE_HOOK_STATE="${_KEYPASTE_HOOK:-none}" command keypaste "$@"
            else
              command keypaste "$@"
            fi
          }
          PROMPT_COMMAND="_keypaste_hook${PROMPT_COMMAND:+;$PROMPT_COMMAND}"
          # Another DEBUG trap stays; then agents' tools inherit the loaded names.
          [ -z "$(trap -p DEBUG)" ] && trap '_keypaste_strip' DEBUG
        fi
        ;; esac

        """;

    private const string _fish = """
        # keypaste's shell hook: loads a project folder's stage while keypaste is unlocked. `keypaste hook fish` prints the install line.
        if status is-interactive; and not functions -q _keypaste_hook
          set -gu _KEYPASTE_HOOK ''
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
            set -l state $_KEYPASTE_HOOK
            test -n "$state"; or set state none
            @KEYPASTE@ hook export fish --shell-pid $fish_pid --state $state $argv | source
          end
          function _keypaste_hook --on-event fish_prompt
            status is-interactive; or return
            test -t 0; and test -t 2; or return
            _keypaste_run
          end
          function _keypaste_strip --on-event fish_preexec
            test -n "$_KEYPASTE_LOADED"; and test -n "$KEYPASTE_HOOK_STRIP"; or return 0
            set -l words (string split -n ' ' -- $argv[1])
            while set -q words[1]; and string match -qr '^([A-Za-z_][A-Za-z0-9_]*=.*|command|exec|env|nohup|time|builtin)$' -- $words[1]
              set -e words[1]
            end
            set -q words[1]; or return 0
            set -l prog (string replace -r '.*/' '' -- $words[1])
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
            else if test "$argv[1]" = run
              begin
                set -lx KEYPASTE_HOOK_STATE $_KEYPASTE_HOOK
                command keypaste $argv
              end
            else
              command keypaste $argv
            end
          end
        end

        """;

    private const string _powerShell = """
        # keypaste's shell hook: loads a project folder's stage while keypaste is unlocked. `keypaste hook pwsh` prints the install line.
        if (-not (Test-Path Function:\__keypaste_run)) {
          $global:__keypaste_state = 'none'
          $global:__keypaste_earlier = @{}
          $global:__keypaste_prompt = $function:prompt
          function global:__keypaste_run {
            if ([Console]::IsInputRedirected -or [Console]::IsErrorRedirected) { return }
            # Started directly rather than with &, which inside prompt hands keypaste a pipe for its errors, not the console.
            $start = New-Object System.Diagnostics.ProcessStartInfo @KEYPASTE@
            $start.Arguments = "hook export powershell --shell-pid $PID --state $global:__keypaste_state"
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
            foreach ($name in $data.unset) {
              if ($global:__keypaste_earlier.ContainsKey($name)) {
                [Environment]::SetEnvironmentVariable($name, $global:__keypaste_earlier[$name], 'Process')
                $global:__keypaste_earlier.Remove($name)
              } else {
                [Environment]::SetEnvironmentVariable($name, $null, 'Process')
              }
            }
            foreach ($pair in $data.set) {
              $earlier = [Environment]::GetEnvironmentVariable($pair.n, 'Process')
              if ($null -ne $earlier -and -not $global:__keypaste_earlier.ContainsKey($pair.n)) { $global:__keypaste_earlier[$pair.n] = $earlier }
              [Environment]::SetEnvironmentVariable($pair.n, $pair.v, 'Process')
            }
            $global:__keypaste_state = $data.state
          }
          function global:prompt {
            __keypaste_run
            if ($global:__keypaste_prompt) { & $global:__keypaste_prompt } else { "PS $($executionContext.SessionState.Path.CurrentLocation)$('>' * ($nestedPromptLevel + 1)) " }
          }
          function global:keypaste {
            if ($args.Count -eq 2 -and $args[0] -eq 'stage') {
              __keypaste_run --stage $args[1]
            } else {
              $program = Get-Command -Name keypaste -CommandType Application -ErrorAction Stop | Select-Object -First 1
              if ($args.Count -ge 1 -and $args[0] -eq 'run') {
                $env:KEYPASTE_HOOK_STATE = $global:__keypaste_state
                try { & $program @args } finally { Remove-Item Env:\KEYPASTE_HOOK_STATE -ErrorAction SilentlyContinue }
              } else {
                & $program @args
              }
            }
          }
        }

        """;
}
