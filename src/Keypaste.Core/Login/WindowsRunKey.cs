using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace Keypaste.Core.Login;

/// <summary>The string values under a per-user Run key, by name.</summary>
public interface IRunKey
{
    /// <summary>Gets whether Windows policy allows the current user's Run list.</summary>
    bool IsAllowed => true;

    /// <summary>Reads a value.</summary>
    /// <param name="name">The value's name.</param>
    /// <returns>The value, null when absent, or an empty string for an unreadable or non-string value.</returns>
    string? Read(string name);

    /// <summary>Writes a value.</summary>
    /// <param name="name">The value's name.</param>
    /// <param name="value">What it holds.</param>
    /// <returns><see langword="false"/> when it could not be written.</returns>
    bool Write(string name, string value);

    /// <summary>Removes a value; an absent one is already removed.</summary>
    /// <param name="name">The value's name.</param>
    /// <returns><see langword="false"/> when it could not be removed.</returns>
    bool Delete(string name);
}

/// <summary>
/// The system's own switch for a login entry, which turns it off without removing it: the one Windows' Task Manager
/// and Settings › Apps › Startup set, or launchd's list of disabled agents.
/// </summary>
public interface IStartupApproval
{
    /// <summary>Whether the system has turned an entry off.</summary>
    /// <param name="name">The Run value's name, or the LaunchAgent's label.</param>
    /// <returns><see langword="true"/> when the system will not start it at login.</returns>
    bool IsDisabled(string name);

    /// <summary>Reads the switch for an automatic registration, which needs a definite answer.</summary>
    /// <param name="name">The value's name or the agent's label.</param>
    /// <returns>Whether disabled, or null when unknown.</returns>
    bool? DisabledState(string name) => IsDisabled(name);

    /// <summary>Forgets the system's switch for an entry, so the entry starts at login again.</summary>
    /// <param name="name">The Run value's name, or the LaunchAgent's label.</param>
    /// <returns><see langword="false"/> when it could not be cleared.</returns>
    bool Clear(string name);
}

/// <summary>Opens at login on Windows through a value under HKCU's Run key, which needs no elevation.</summary>
public sealed class WindowsRunKey : ILoginItem
{
    /// <summary>The value's name.</summary>
    public const string ValueName = "keypaste";

    private static readonly string _tail = "\" " + LoginItems.BackgroundFlag;

    private readonly IRunKey _key;
    private readonly IStartupApproval _approval;
    private readonly string _program;

    /// <summary>Initializes the entry for one program.</summary>
    /// <param name="key">Where the value lives.</param>
    /// <param name="approval">Where Windows keeps its own switch for the value.</param>
    /// <param name="program">The executable a login starts.</param>
    public WindowsRunKey(IRunKey key, IStartupApproval approval, string program)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentException.ThrowIfNullOrEmpty(program);

        _key = key;
        _approval = approval;
        _program = program;
        Command = $"\"{program}\" {LoginItems.BackgroundFlag}";
    }

    /// <summary>Gets the command line the value holds.</summary>
    public string Command { get; }

    /// <inheritdoc/>
    public bool IsEnabled =>
        _key.IsAllowed && string.Equals(_key.Read(ValueName), Command, StringComparison.Ordinal) && !_approval.IsDisabled(ValueName);

    /// <inheritdoc/>
    /// <remarks>keypaste's value is a quoted program, which never holds a quote, then <see cref="LoginItems.BackgroundFlag"/>; any other value is the person's.</remarks>
    public LoginEntry Entry => _key.Read(ValueName) switch
    {
        null => LoginEntry.None,
        ['"', .. var quoted] when quoted.EndsWith(_tail, StringComparison.Ordinal)
            && quoted[..^_tail.Length] is { Length: > 0 } program
            && !program.Contains('"', StringComparison.Ordinal) => LoginEntry.Keypaste,
        _ => LoginEntry.NotKeypaste,
    };

    /// <inheritdoc/>
    public string Place => $@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run\{ValueName}";

    /// <inheritdoc/>
    public LoginChange AddByDefault()
    {
        if (Entry != LoginEntry.None || _approval.DisabledState(ValueName) != false)
        {
            return LoginChange.Unchanged;
        }

        // Only a person's explicit change is allowed to clear StartupApproved.
        return Write() ? LoginChange.Added : LoginChange.Refused;
    }

    /// <inheritdoc/>
    /// <remarks>A program path holding a quote cannot be quoted on a Windows command line, so it is refused.</remarks>
    public bool Enable() => Write() && _approval.Clear(ValueName);

    private bool Write() => _key.IsAllowed && !_program.Contains('"', StringComparison.Ordinal) && _key.Write(ValueName, Command);

    /// <inheritdoc/>
    public bool Disable() => _key.Delete(ValueName);
}

/// <summary>The current user's registry, under <see cref="RunSubKey"/> unless a test names another key.</summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryRunKey : IRunKey
{
    /// <summary>The per-user Run key.</summary>
    public const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly string _subKey;

    /// <summary>Initializes access to one key under HKCU.</summary>
    /// <param name="subKey">The key, <see cref="RunSubKey"/> unless a test names another.</param>
    public RegistryRunKey(string subKey = RunSubKey) => _subKey = subKey;

    /// <inheritdoc/>
    public bool IsAllowed
    {
        get
        {
            const string Policy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
            try
            {
                using var machine = Registry.LocalMachine.OpenSubKey(Policy);
                using var user = Registry.CurrentUser.OpenSubKey(Policy);
                return machine?.GetValue("DisableCurrentUserRun") is null or 0
                    && user?.GetValue("DisableCurrentUserRun") is null or 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                return false;
            }
        }
    }

    /// <inheritdoc/>
    public string? Read(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_subKey);
            return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
            {
                null => null,
                string value => value,
                _ => string.Empty,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return string.Empty;
        }
    }

    /// <inheritdoc/>
    public bool Write(string name, string value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_subKey, writable: true);
            key.SetValue(name, value, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public bool Delete(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_subKey, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }
}

/// <summary>The switches Windows keeps under HKCU for the Run key's values, under <see cref="ApprovedSubKey"/> unless a test names another key.</summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryStartupApproval : IStartupApproval
{
    /// <summary>Where Task Manager and Settings keep the per-user Run values' switches.</summary>
    public const string ApprovedSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly string _subKey;

    /// <summary>Initializes access to one key under HKCU.</summary>
    /// <param name="subKey">The key, <see cref="ApprovedSubKey"/> unless a test names another.</param>
    public RegistryStartupApproval(string subKey = ApprovedSubKey) => _subKey = subKey;

    /// <inheritdoc/>
    /// <remarks>The value's first byte is even while the entry is on and odd once it is turned off.</remarks>
    public bool IsDisabled(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_subKey);
            return key?.GetValue(name) switch
            {
                null => false,
                byte[] { Length: > 0 } state => (state[0] & 1) == 1,
                _ => true,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return true;
        }
    }

    /// <inheritdoc/>
    public bool Clear(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_subKey, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }
}
