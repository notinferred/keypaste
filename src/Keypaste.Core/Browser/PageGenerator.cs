using System.Globalization;
using Keypaste.Core.Home;
using Keypaste.Core.Web;

namespace Keypaste.Core.Browser;

/// <summary>How a page's request for a new password ended.</summary>
public enum PageGeneratorEnd
{
    /// <summary>The page was sent the password the person applied.</summary>
    Given,

    /// <summary>The person closed keypaste's window without applying one.</summary>
    Closed,

    /// <summary>The page stopped waiting: it went, its field changed, the person called it off there, or its vault or pairing went.</summary>
    Left,

    /// <summary>The audit log couldn't be written, so nothing was sent.</summary>
    Unrecorded,

    /// <summary>The extension is too old to wait for keypaste's window, so nothing can be sent.</summary>
    Outdated,
}

/// <summary>
/// One page's wait for a password the person makes in keypaste's generator window. It lasts while the page keeps asking, and holds a
/// password only from the person's Apply until the page is sent it.
/// </summary>
public sealed class PageGenerator : IDisposable
{
    /// <summary>How long a page may go without asking before it has left, as a closed tab says nothing.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly TaskCompletionSource<PageGeneratorEnd> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SecretBuffer _applied = new();
    private readonly ITimer _lease;
    private string? _kept;
    private bool _taken;

    internal PageGenerator(string pairing, string browser, WebOrigin page, VaultIdentity vault, PagePasswordLimits limits, TimeProvider clock)
    {
        (Pairing, Browser, Origin, Vault, Limits) = (pairing, browser, page.ToString(), vault, limits);
        Domain = page.SiteOrHost;
        Site = page.Scheme == Uri.UriSchemeHttps ? page.Port == 443 ? page.Host : string.Create(CultureInfo.InvariantCulture, $"{page.Host}:{page.Port}") : page.Website;
        _lease = clock.CreateTimer(_ => End(PageGeneratorEnd.Left), null, Lease, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The site as the browser reported it, with its scheme where that isn't https; nothing of it is the page's own words.</summary>
    public string Site { get; }

    /// <summary>Whose site it is, short enough to stand in a sentence.</summary>
    public string Domain { get; }

    /// <summary>The browser's name.</summary>
    public string Browser { get; }

    /// <summary>The pairing it came through, which the generator history names.</summary>
    public string Pairing { get; }

    /// <summary>The path of the vault whose generator history keeps what is applied.</summary>
    public string VaultPath => Vault.Path;

    /// <summary>What the page's field takes.</summary>
    public PagePasswordLimits Limits { get; }

    /// <summary>How it ended, once it has.</summary>
    public Task<PageGeneratorEnd> Ended => _ended.Task;

    internal string Id { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    internal string Origin { get; }

    internal VaultIdentity Vault { get; }

    /// <summary>Hands over the password the person applied, which the page is sent as it next asks.</summary>
    /// <param name="value">The password.</param>
    /// <param name="kept">The generator history's id for it.</param>
    /// <returns>Whether the page still waits.</returns>
    public bool TryApply(string value, string kept)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        ArgumentException.ThrowIfNullOrEmpty(kept);

        lock (_gate)
        {
            if (_ended.Task.IsCompleted || _taken)
            {
                return false;
            }

            _applied.Clear();
            _applied.Append(value);
            _kept = kept;
            return true;
        }
    }

    /// <summary>The person closed the window, so the page gets nothing.</summary>
    public void Close() => End(PageGeneratorEnd.Closed);

    /// <inheritdoc/>
    public void Dispose() => End(PageGeneratorEnd.Left);

    /// <summary>Notes that the page asked again, and gives once what the person applied since, or null while they have not.</summary>
    internal (string Value, string Kept)? Ask()
    {
        lock (_gate)
        {
            if (_ended.Task.IsCompleted)
            {
                return null;
            }

            _lease.Change(Lease, Timeout.InfiniteTimeSpan);

            if (_kept is not { } kept)
            {
                return null;
            }

            var given = (new string(_applied.Value), kept);
            (_kept, _taken) = (null, true);
            _applied.Clear();
            return given;
        }
    }

    /// <summary>Ends it, once, and clears what it held.</summary>
    internal void End(PageGeneratorEnd end)
    {
        lock (_gate)
        {
            if (_ended.TrySetResult(end))
            {
                _applied.Dispose();
                _lease.Dispose();
            }
        }
    }
}
