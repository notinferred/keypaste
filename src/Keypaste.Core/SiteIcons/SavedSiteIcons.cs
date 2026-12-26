using System.Globalization;
using Keypaste.Core.Home;
using Keypaste.Core.Removal;

namespace Keypaste.Core.SiteIcons;

/// <summary>One website's saved answer.</summary>
/// <param name="Icons">Its icons, none when the library has none.</param>
/// <param name="Asked">When the library gave them.</param>
public sealed record SavedSiteIcon(SiteIconSet Icons, DateTimeOffset Asked);

/// <summary>
/// The icon library's answers for the websites of one open vault's items, kept in a file of this home between unlocks and readable
/// only with that vault open.
/// </summary>
/// <remarks>
/// <para>
/// The file is encrypted with AES-256-GCM, a fresh nonce for each write, under a key HKDF-SHA256 derives from the one the vault keeps
/// (<see cref="SiteIconKey"/>). The vault's identity and the file's version are the associated data, so a file of another vault or
/// version, or a damaged one, is no file: its websites are asked for again. It is named by the vault's identity and padded to whole
/// steps of <see cref="Step"/>, so its size shows about how much it holds and nothing it holds.
/// </para>
/// <para>
/// Only websites of the vault's own items are kept, so a file never holds what another open vault asked for. A vault gets its key in the
/// first save made once there is something to save under it, at the latest its lock's; until then the answers stay in memory.
/// </para>
/// </remarks>
public sealed class SavedSiteIcons
{
    /// <summary>The most text a file holds; the answers asked for longest ago go first.</summary>
    internal const int MaximumText = 2 * 1024 * 1024;

    /// <summary>What a file's size is a whole number of.</summary>
    internal const int Step = 64 * 1024;

    private const int _nonceLength = 12;
    private const int _tagLength = 16;
    private const int _lengthLength = sizeof(int);

    // Held only to look at or change the answers, so the window never waits for the vault or the disk.
    private readonly Lock _gate = new();

    // Held through a whole write, and taken before the gate.
    private readonly Lock _writing = new();
    private readonly string _path;
    private readonly byte[] _bound;
    private readonly Dictionary<string, SavedSiteIcon> _icons = new(StringComparer.Ordinal);

    // The websites of the vault's items, and which count of its changes they were read at.
    private (IReadOnlySet<string> Sites, int At)? _sites;
    private int _itemChanges;
    private bool _unwritten;
    private volatile bool _keyIsSaved;
    private bool _forgotten;
    private bool _letGo;

    private SavedSiteIcons(string home, VaultIdentity vault)
    {
        _path = KeypasteHome.SiteIconsPath(home, vault);
        _bound = [.. Magic, .. Encoding.ASCII.GetBytes(vault.Key)];
    }

    // The file's first bytes, whose number goes up with its shape.
    private static ReadOnlySpan<byte> Magic => "keypaste site-icons 1\n"u8;

    /// <summary>What puts the key in a save; a test gives one that fails.</summary>
    internal Action<VaultUpkeep> WriteKey { get; set; } = SiteIconKey.WriteFirst;

    /// <summary>Whether an answer waits to be written.</summary>
    public bool HasUnwritten
    {
        get
        {
            lock (_gate)
            {
                return _unwritten;
            }
        }
    }

    /// <summary>Reads what was saved for a vault just opened; nothing when there is no file that this vault's key opens.</summary>
    /// <param name="home">keypaste's home.</param>
    /// <param name="identity">The vault's identity.</param>
    /// <param name="vault">The open vault.</param>
    public static SavedSiteIcons Open(string home, VaultIdentity identity, Vault vault)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(vault);

        var saved = new SavedSiteIcons(home, identity);

        if (SiteIconKey.Of(vault) is { } key)
        {
            saved._keyIsSaved = true;
            saved.Read(key);
        }

        saved.GoWithSavesOf(vault);
        return saved;
    }

    /// <summary>Deletes what a home saved for a vault, which nothing reads after it.</summary>
    /// <param name="home">keypaste's home.</param>
    /// <param name="identity">The vault's identity.</param>
    public static void Delete(string home, VaultIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(identity);
        Delete(KeypasteHome.SiteIconsPath(home, identity));
    }

    /// <summary>Deletes what a home saved for every vault. A folder that is a link is another's, and so is all in it.</summary>
    /// <param name="home">keypaste's home.</param>
    public static void DeleteAll(string home)
    {
        ArgumentNullException.ThrowIfNull(home);

        try
        {
            var folder = new DirectoryInfo(KeypasteHome.SiteIconsDirectory(home));

            if (HomeContents.IsLink(folder))
            {
                return;
            }

            foreach (var file in folder.EnumerateFiles().Where(file => !HomeContents.IsLink(file) && VaultIdentity.IsKey(StagedFor(file.Name) ?? file.Name)).ToList())
            {
                DeleteFile(file.FullName);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // None was saved, or the folder can't be read.
        }
    }

    /// <summary>What is saved for a website, or null.</summary>
    /// <param name="site">The website, from <see cref="Web.IconSite.Of"/>.</param>
    public SavedSiteIcon? Find(string site)
    {
        ArgumentNullException.ThrowIfNull(site);

        lock (_gate)
        {
            return _icons.GetValueOrDefault(site);
        }
    }

    /// <summary>Keeps an answer when an item of the vault has its website, for the next write.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="site">The website.</param>
    /// <param name="icon">Its answer.</param>
    public void Keep(Vault vault, string site, SavedSiteIcon icon)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(icon);

        if (!Sites(vault).Contains(site))
        {
            return;
        }

        lock (_gate)
        {
            if (!_forgotten && !_letGo)
            {
                _icons[site] = icon;
                _unwritten = true;
            }
        }
    }

    /// <summary>Says the vault's items may have changed, so the next answer and the next write look at them again.</summary>
    /// <remarks>Takes no lock, since a vault may say so while it holds its own.</remarks>
    public void ItemsChanged() => Interlocked.Increment(ref _itemChanges);

    /// <summary>
    /// Says the vault's password, key file or hardware key changed, which gave it another key: the file under the old one is deleted, and
    /// what it held is written again under the new one.
    /// </summary>
    public void KeyChanged()
    {
        lock (_writing)
        {
            lock (_gate)
            {
                _unwritten = _icons.Count > 0;
            }

            Delete(_path);
        }
    }

    /// <summary>Deletes the file and writes none again, as a vault is forgotten.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            _forgotten = true;
            _unwritten = false;
            _icons.Clear();
        }

        // A write under way deletes what it wrote, so this waits for none.
        Delete(_path);
    }

    /// <summary>Forgets every website and answer and takes no more, as the vault has locked, whatever still holds this; the file stays.</summary>
    public void LetGo()
    {
        lock (_gate)
        {
            _letGo = true;
            _unwritten = false;
            _icons.Clear();
            _sites = null;
        }
    }

    /// <summary>Has each save of a copy of the vault carry the key an answer waits for, so whoever saves next saves it too.</summary>
    /// <param name="vault">The copy now open.</param>
    public void GoWithSavesOf(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);
        vault.AddBeforeEachWrite(GiveKey);
        vault.Saved += OnSaved;
    }

    /// <summary>Saves the key an answer still waits for as the vault locks, only when nothing else unsaved would go with it.</summary>
    /// <param name="vault">The vault being locked.</param>
    /// <returns>Whether it saved.</returns>
    public bool SaveKey(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);
        return HasUnwritten && !_keyIsSaved && vault.SaveOnly(_ => true);
    }

    /// <summary>Writes the answers waiting, whole, when the vault holds a key that is in its file.</summary>
    /// <param name="vault">The vault, open or being locked.</param>
    /// <returns>Whether the file was written.</returns>
    /// <remarks>A file that can't be written is one the next unlock asks again for; nothing is said of it, since nothing the person did is lost.</remarks>
    public bool Write(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        lock (_writing)
        {
            if (!HasUnwritten || !_keyIsSaved || SiteIconKey.Of(vault) is not { } key)
            {
                return false;
            }

            try
            {
                return Write(Sites(vault), key);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or VaultException or ObjectDisposedException)
            {
                return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    // Changes nothing the vault counts as a change, so a save that is refused or fails leaves it as it was for the next one, and never
    // the reason a save fails: whatever goes wrong here, the save goes on without the key.
    private void GiveKey(VaultUpkeep vault)
    {
        try
        {
            if (HasUnwritten)
            {
                WriteKey(vault);
            }
        }
#pragma warning disable CA1031 // The save is someone else's, and the icons can be asked for again.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private void OnSaved(object? sender, EventArgs e)
    {
        if (!_keyIsSaved && sender is Vault vault && SiteIconKey.Of(vault) is { } key)
        {
            CryptographicOperations.ZeroMemory(key);
            _keyIsSaved = true;
        }
    }

    private bool Write(IReadOnlySet<string> sites, byte[] key)
    {
        List<KeyValuePair<string, SavedSiteIcon>> kept;

        lock (_gate)
        {
            foreach (var gone in _icons.Keys.Where(site => !sites.Contains(site)).ToList())
            {
                _icons.Remove(gone);
            }

            kept = [.. _icons.OrderByDescending(icon => icon.Value.Asked)];
            _unwritten = false;
        }

        var written = false;

        try
        {
            HomeFiles.Replace(_path, Seal(Text(kept), key));
            written = true;
        }
        finally
        {
            lock (_gate)
            {
                _unwritten |= !written && !_forgotten && !_letGo;

                if (_forgotten)
                {
                    Delete(_path);
                }
            }
        }

        return written;
    }

    private IReadOnlySet<string> Sites(Vault vault)
    {
        var changes = Volatile.Read(ref _itemChanges);

        lock (_gate)
        {
            if (_sites is { } known && known.At == changes)
            {
                return known.Sites;
            }
        }

        var sites = vault.ReadIconSites();

        lock (_gate)
        {
            if (!_letGo)
            {
                _sites = (sites, changes);
            }
        }

        return sites;
    }

    private void Read(byte[] key)
    {
        try
        {
            using var file = File.OpenRead(_path);

            if (file.Length is 0 or > MaximumText + (2 * Step) || file.Length % Step != 0)
            {
                return;
            }

            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);

            if (Open(bytes, key) is { } text)
            {
                Load(text);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Not there, or not readable: its websites are asked for again.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// As many answers as fit, in the order given, as text: a line with the website, when it was asked for and how many icons follow, then
    /// each icon's line.
    /// </summary>
    private static byte[] Text(IEnumerable<KeyValuePair<string, SavedSiteIcon>> icons)
    {
        using var text = new MemoryStream();

        foreach (var (site, icon) in icons)
        {
            var part = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{site} {icon.Asked.ToUnixTimeSeconds()} {icon.Icons.Count}\n{icon.Icons.ToText()}"));

            if (text.Length + part.Length > MaximumText)
            {
                break;
            }

            text.Write(part);
        }

        return text.ToArray();
    }

    private void Load(string text)
    {
        var lines = text.Split('\n');

        for (var at = 0; at < lines.Length && lines[at].Length > 0;)
        {
            var head = lines[at++].Split(' ');

            if (head.Length != 3
                || !long.TryParse(head[1], NumberStyles.None, CultureInfo.InvariantCulture, out var asked)
                || asked > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                || !int.TryParse(head[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                || count > lines.Length - at
                || !SiteIconSet.TryRead(head[0], Encoding.ASCII.GetBytes(string.Join('\n', lines, at, count)), out var icons))
            {
                _icons.Clear();
                return;
            }

            _icons[head[0]] = new SavedSiteIcon(icons, DateTimeOffset.FromUnixTimeSeconds(asked));
            at += count;
        }
    }

    private byte[] Seal(byte[] text, byte[] key)
    {
        var overhead = Magic.Length + _nonceLength + _tagLength;
        var file = new byte[(overhead + _lengthLength + text.Length + Step - 1) / Step * Step];
        var plain = new byte[file.Length - overhead];
        BinaryPrimitives.WriteInt32LittleEndian(plain, text.Length);
        text.CopyTo(plain, _lengthLength);

        Magic.CopyTo(file);
        var nonce = file.AsSpan(Magic.Length, _nonceLength);
        RandomNumberGenerator.Fill(nonce);
        var own = OwnKey(key);

        try
        {
            using var aes = new AesGcm(own, _tagLength);
            aes.Encrypt(nonce, plain, file.AsSpan(Magic.Length + _nonceLength, plain.Length), file.AsSpan(file.Length - _tagLength), _bound);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(own);
        }

        return file;
    }

    private string? Open(byte[] file, byte[] key)
    {
        if (!file.AsSpan().StartsWith(Magic))
        {
            return null;
        }

        var plain = new byte[file.Length - Magic.Length - _nonceLength - _tagLength];
        var own = OwnKey(key);

        try
        {
            using var aes = new AesGcm(own, _tagLength);
            aes.Decrypt(file.AsSpan(Magic.Length, _nonceLength), file.AsSpan(Magic.Length + _nonceLength, plain.Length), file.AsSpan(file.Length - _tagLength), plain, _bound);
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(own);
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(plain);
        return length >= 0 && length <= plain.Length - _lengthLength ? Encoding.ASCII.GetString(plain, _lengthLength, length) : null;
    }

    /// <summary>The file's own key, derived from the vault's, which the caller zeroes.</summary>
    private static byte[] OwnKey(byte[] key) => HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, info: "keypaste site-icons file"u8.ToArray());

    /// <summary>Deletes a vault's file and what a crash left of one being written.</summary>
    private static void Delete(string path)
    {
        DeleteFile(path);

        try
        {
            foreach (var left in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.*").Where(left => StagedFor(Path.GetFileName(left)) == Path.GetFileName(path)).ToList())
            {
                DeleteFile(left);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // None was saved, or the folder can't be read.
        }
    }

    /// <summary>The name of the file a replacement was being written for, or null when the name is no replacement's.</summary>
    private static string? StagedFor(string name) => HomeContents.Staged().Match(name) is { Success: true } staged ? staged.Groups["name"].Value : null;

    private static void DeleteFile(string path)
    {
        try
        {
            HomeFiles.Delete(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Not there, or held: under a key no vault holds any more, or read by no unlock but its own vault's.
        }
    }
}
