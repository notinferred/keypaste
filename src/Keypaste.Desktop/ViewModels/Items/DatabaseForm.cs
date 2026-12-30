using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// A database's connection being filled in, the same in New and Edit: its engine first, the rows that engine uses, and the address written
/// from them as they are typed. An address the fields can't write is kept instead, and then the rows only show what it says.
/// </summary>
/// <remarks>The password and the other options stay in their secret buffers; the address is composed only while it shows, is copied or is saved.</remarks>
internal sealed partial class DatabaseForm : ObservableObject, IRevealSource, IDisposable
{
    private readonly SecretField _undoPassword;
    private readonly SecretField _undoOptions;
    private readonly SecretField _undoKept;
    private readonly SecretField _clipboardText;
    private Snapshot? _undo;
    // What the form opened with: the rows a change is told by, and a fingerprint of the rest, whose options can hold a secret.
    private (string Host, string Port, string Username, string Print)? _opened;
    private readonly byte[] _printKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
    private (bool Kept, string EngineName) _openedAs;
    private bool _openedWithOtherSsl;
    private bool _filling;
    private bool _keptChanged;
    private string _rawSsl = string.Empty;

    /// <param name="clipboard">What Paste address and the masked rows paste from.</param>
    /// <param name="password">The item's password, which its form owns.</param>
    /// <param name="openGenerator">Opens the generator for the password.</param>
    /// <param name="usernames">The usernames the vault uses, which the User row suggests.</param>
    internal DatabaseForm(ClipboardCountdown clipboard, SecretField password, System.Windows.Input.ICommand openGenerator, UsernameSuggestions usernames)
    {
        ArgumentNullException.ThrowIfNull(password);

        Password = password;
        OpenGeneratorCommand = openGenerator;
        Usernames = usernames;
        Options = new SecretField(clipboard);
        KeptAddress = new SecretField(clipboard);
        _undoPassword = new SecretField(clipboard);
        _undoOptions = new SecretField(clipboard);
        _undoKept = new SecretField(clipboard);
        _clipboardText = new SecretField(clipboard);
        PasteCommand = new AsyncRelayCommand(PasteAsync);
        UndoPasteCommand = new RelayCommand(UndoPaste, () => _undo is not null);
        ChooseEngineCommand = new RelayCommand<string>(name => EngineChoice = name ?? EngineChoices[0]);
        WriteFromFieldsCommand = new RelayCommand(() => KeepAddress(false));
        WriteByHandCommand = new RelayCommand(() => KeepAddress(true));
        ToggleAdvancedCommand = new RelayCommand(() => ShowsAdvanced = !ShowsAdvanced);
        Password.PropertyChanged += OnSecretChanged;
        Options.PropertyChanged += OnSecretChanged;
        KeptAddress.PropertyChanged += OnKeptChanged;
        SslRows = RowsOf(null);
        Ssl = SslRows[0];
        ReadAddress();
    }

    /// <summary>The databases New lists, and Another database.</summary>
    public static IReadOnlyList<string> EngineChoices { get; } = [.. DatabaseEngines.All.Where(engine => !engine.IsCluster).Select(engine => engine.Name), Strings.AnotherDatabase];

    public static IReadOnlyList<string> ConnectChoices { get; } = [Strings.HostAndPort, Strings.ClusterName];

    /// <summary>The database chosen, or null while New still asks for it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEngine), nameof(IsOtherEngine), nameof(IsMongo), nameof(IsRedis), nameof(UserPlaceholder), nameof(DatabaseLabel), nameof(DatabasePlaceholder))]
    internal partial string? EngineChoice { get; set; }

    /// <summary>A database's name keypaste doesn't know, as the person or another app wrote it.</summary>
    [ObservableProperty]
    internal partial string OtherEngine { get; set; } = string.Empty;

    /// <summary>MongoDB's Connect by: a host and port, or a cluster's name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCluster), nameof(HostLabel), nameof(HostPlaceholder))]
    internal partial string ConnectBy { get; set; } = Strings.HostAndPort;

    [ObservableProperty]
    internal partial string Host { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string Port { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string Username { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string DatabaseName { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial IReadOnlyList<DatabaseSslRow> SslRows { get; private set; }

    [ObservableProperty]
    internal partial DatabaseSslRow? Ssl { get; set; }

    [ObservableProperty]
    internal partial string ServerCertificate { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string OwnCertificate { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string OwnKey { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string SignInDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string ReplicaSet { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial bool ShowsAdvanced { get; set; }

    /// <summary>Whether the address is the connection, kept as pasted or written by hand, so the rows only show what it says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TakesFields))]
    internal partial bool IsKept { get; private set; }

    /// <summary>Whether the kept address is typed in its row; one just pasted is only shown.</summary>
    [ObservableProperty]
    internal partial bool IsByHand { get; private set; }

    /// <summary>What the last paste, or the version chosen, did; what Paste address does until then.</summary>
    [ObservableProperty]
    internal partial string PasteNote { get; private set; } = Strings.FillsEveryFieldFromTheClipboard;

    [ObservableProperty]
    internal partial bool PasteFailed { get; private set; }

    /// <summary>What a changed engine asks to check, or that keypaste doesn't know it.</summary>
    [ObservableProperty]
    internal partial string EngineNote { get; private set; } = string.Empty;

    /// <summary>What an SSL choice lost when the engine changed.</summary>
    [ObservableProperty]
    internal partial string SslNote { get; private set; } = string.Empty;

    /// <summary>Why the host can't be used, once its box was left or Save was pressed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHostProblem), nameof(HostNote), nameof(OffersOtherUsers))]
    internal partial string? HostProblem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPortProblem))]
    internal partial string? PortProblem { get; private set; }

    /// <summary>Why the other options can't be used, once their box was left or Save was pressed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOptionsProblem))]
    internal partial string? OptionsProblem { get; private set; }

    internal bool HasOptionsProblem => OptionsProblem is not null;

    /// <summary>The password, which the item's form owns.</summary>
    internal SecretField Password { get; }

    /// <summary>The settings without a row of their own, as a query holds them.</summary>
    internal SecretField Options { get; }

    /// <summary>The address while it is kept.</summary>
    internal SecretField KeptAddress { get; }

    internal UsernameSuggestions Usernames { get; }

    /// <summary>The usernames that hold what is typed, never the one the form opened with.</summary>
    internal IReadOnlyList<string> SuggestedUsernames => Username == (_opened?.Username ?? string.Empty) ? [] : Usernames.Matching(Username);

    internal Func<string, IReadOnlyList<string>> SuggestUsernames => typed => typed == _opened?.Username ? [] : Usernames.Matching(typed);

    /// <summary>Whether the password shows while it is typed, as Edit shows an item's secrets.</summary>
    internal bool ShowsPassword { get; init; }

    /// <summary>What hides an open edit's secrets, or null in New.</summary>
    internal ShownSecrets? Secrets { get; init; }

    internal System.Windows.Input.ICommand OpenGeneratorCommand { get; }

    internal AsyncRelayCommand PasteCommand { get; }

    internal RelayCommand UndoPasteCommand { get; }

    internal RelayCommand<string> ChooseEngineCommand { get; }

    internal RelayCommand WriteFromFieldsCommand { get; }

    internal RelayCommand WriteByHandCommand { get; }

    internal RelayCommand ToggleAdvancedCommand { get; }

    /// <summary>Raised when a row changed, so the item's form follows.</summary>
    internal event Action? Edited;

    /// <summary>Raised as a paste, a version or an address written by hand takes the place of the password's row, so a generator open for it closes.</summary>
    internal event Action? PasswordReplaced;

    /// <summary>Whether Undo paste shows: from a paste until the next change.</summary>
    internal bool CanUndoPaste => _undo is not null;

    internal bool HasEngine => EngineChoice is not null;

    internal bool IsOtherEngine => EngineChoice == Strings.AnotherDatabase;

    internal bool IsMongo => EngineChoice == "MongoDB";

    internal bool IsRedis => EngineChoice == "Redis";

    internal bool IsCluster => IsMongo && ConnectBy == Strings.ClusterName;

    /// <summary>The engine the rows are for, or null for one keypaste doesn't know.</summary>
    internal DatabaseEngine? Engine => IsOtherEngine ? DatabaseEngines.Named(OtherEngine) : DatabaseEngines.Named(IsCluster ? "MongoDB SRV" : EngineChoice);

    /// <summary>What the Engine field holds.</summary>
    internal string EngineName => Engine?.Name ?? OtherEngine.Trim();

    internal bool TakesFields => !IsKept;

    private bool HasSeveralHosts => Host.Contains(',', StringComparison.Ordinal);

    /// <summary>Whether the port has a box to type in: not for a cluster's name, nor for several servers, which each carry their own.</summary>
    internal bool TakesPort => TakesFields && !IsCluster && !HasSeveralHosts;

    internal string HostLabel => IsCluster ? Strings.Cluster : Strings.Host;

    internal string HostPlaceholder => IsCluster ? "cluster0.example.net" : "db.example.com";

    internal string PortPlaceholder => IsCluster ? Strings.NoneValue : Engine?.DefaultPort ?? string.Empty;

    /// <summary>What an empty port means, beside it.</summary>
    internal string PortBeside => IsCluster ? Strings.AClusterHasNoPort
        : HasSeveralHosts ? Strings.PortsWrittenWithEachServer
        : Port.Length > 0 || IsKept || Engine is not { } engine ? string.Empty
        : engine.DatabaseInQuery && Host.Contains('\\', StringComparison.Ordinal) ? Strings.TheProgramFindsThePort
        : Format(Strings.EmptyMeansValue, engine.DefaultPort);

    internal string UserPlaceholder => IsRedis ? Strings.UserOftenNotNeeded : Strings.User;

    internal string DatabaseLabel => IsRedis ? Strings.DatabaseNumber : Strings.Database;

    internal string DatabasePlaceholder => IsRedis ? "0" : Strings.DatabaseName;

    internal bool HasHostProblem => HostProblem is not null;

    internal bool HasPortProblem => PortProblem is not null;

    /// <summary>Under the host: how many servers it lists.</summary>
    internal string HostNote => HostProblem is null && !OffersOtherUsers && HasSeveralHosts && Host.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 1 } hosts
        ? Format(Strings.ServersCount, hosts.Length, hosts[0].Split(':')[0]) : string.Empty;

    /// <summary>Whether the engine's programs take the server's certificate as a file, and the person's own and its key.</summary>
    internal bool TakesServerCertificate => TakesFields && Engine?.Certificates.Server is not null;

    internal bool TakesOwnCertificate => TakesFields && Engine?.Certificates.Own is not null;

    internal bool TakesOwnKey => TakesFields && Engine?.Certificates.Key is not null;

    internal bool TakesMongoRows => TakesFields && IsMongo;

    /// <summary>What Advanced holds, beside its name, so nothing set is out of sight.</summary>
    internal string AdvancedHolds
    {
        get
        {
            List<string> holds =
            [
                .. new (string Value, string Label)[]
                {
                    (ServerCertificate, Strings.ServersCertificate), (OwnCertificate, Strings.YourCertificate), (OwnKey, Strings.YourCertificatesKey),
                    (SignInDatabase, Strings.SignInDatabase), (ReplicaSet, Strings.ReplicaSet),
                }.Where(row => row.Value.Trim().Length > 0).Select(row => row.Label),
            ];
            var others = DatabaseConnection.OptionsOf(DatabaseConnection.QueryOf(Options.Compose())).Count;

            if (others > 0)
            {
                holds.Add(others == 1 ? Strings.OtherOptionsOne : Format(Strings.OtherOptionsCount, others));
            }

            return string.Join(", ", holds);
        }
    }

    /// <summary>The connection the rows hold.</summary>
    internal DatabaseConnection Compose() => Rows() with { Password = Password.Compose() };

    // The same with a stand-in for the password, for all that needs only whether there is one.
    private DatabaseConnection Rows()
    {
        var engine = Engine;
        var others = DatabaseConnection.QueryOf(Options.Compose());
        var (server, own, key) = engine?.Certificates ?? default;
        List<(string Name, string Value)> rowed = [];

        foreach (var (name, value) in new[] { (server, ServerCertificate), (own, OwnCertificate), (key, OwnKey), (IsMongo ? DatabaseEngines.AuthSource : null, SignInDatabase), (IsMongo ? DatabaseEngines.ReplicaSet : null, ReplicaSet) })
        {
            if (name is not null && value.Length > 0)
            {
                rowed.Add((name, value));
            }
        }

        var options = Join(DatabaseConnection.QueryOf(rowed), others);
        var (mode, all) = Ssl?.Choice is { } choice && engine is not null ? (choice.Word, Join(TrustOf(engine, choice), options)) : (_rawSsl, options);

        return new DatabaseConnection(Host.Trim(), TakesPort || IsKept ? Port.Trim() : string.Empty, Username, Password.HasValue ? Mask : string.Empty, DatabaseName, all) { Engine = engine, SslMode = mode };
    }

    private static string Join(string first, string second) => first.Length == 0 ? second : second.Length == 0 ? first : $"{first}&{second}";

    private static string TrustOf(DatabaseEngine engine, DatabaseSslChoice choice) => engine.WithSsl(choice, string.Empty).Options;

    /// <summary>The address in full, as it leaves, or null while there is none.</summary>
    internal string? ComposeAddress() => IsKept ? KeptAddress.Compose() is { Length: > 0 } kept ? Compose().FillInto(kept) : null : Compose().Write();

    /// <summary>The address with its secrets masked, or why there is none yet.</summary>
    internal string AddressShown { get; private set; } = string.Empty;

    internal static string Mask { get; } = new('•', EntryFieldRow.MaskWidth);

    internal bool HasAddress { get; private set; }

    // Once for each change of a row, from the rows without the password.
    private void ReadAddress()
    {
        var rows = Rows();
        HasAddress = IsKept ? KeptAddress.HasValue : rows.Problem == DatabaseProblem.None;
        AddressShown = IsKept ? KeptAddress.HasValue ? DatabaseItem.ShownAddress(rows.FillInto(KeptAddress.Compose()), Mask) : string.Empty
            : rows.Problem switch
            {
                DatabaseProblem.None => rows.WriteShown(Mask)!,
                DatabaseProblem.Engine => Strings.NoAddressForThisEngine,
                DatabaseProblem.NoHost => Strings.AppearsOnceThereIsAHost,
                DatabaseProblem.Host => Strings.AppearsOnceTheHostIsRight,
                _ => Strings.AppearsOnceThePortIsRight,
            };
    }

    /// <summary>The address as a screen reader says it, never its secrets.</summary>
    internal string AddressSpoken => HasAddress ? Format(Strings.AddressSpoken, AddressShown.Replace(Mask, string.Empty, StringComparison.Ordinal)) : AddressShown;

    internal string AddressNote => IsKept ? HasAddress && AddressShown == Mask ? Strings.KeptUnread : IsByHand ? Strings.WrittenByHandRowsShow : Strings.KeptAsPastedRowsShow : HasAddress ? Strings.WrittenFromTheFields : Strings.ProjectsReadItAsDatabaseUrl;

    /// <summary>Whether Write it by hand stands beside the address: only where the fields can't write one, since Advanced holds it otherwise.</summary>
    internal bool OffersByHand => !IsKept && Engine is null;

    /// <summary>Whether what the rows hold differs from what the form opened with.</summary>
    internal bool IsChanged => _opened is null
        ? HasEngine && (IsKept || Host.Trim().Length > 0 || Port.Trim().Length > 0 || Username.Trim().Length > 0 || DatabaseName.Trim().Length > 0 || (Ssl?.Choice?.Does ?? DatabaseSsl.Unset) is not (DatabaseSsl.Unset or DatabaseSsl.Off) || AdvancedHolds.Length > 0)
        : _openedAs != (IsKept, EngineName) || (IsKept && _keptChanged) || Rows().Fingerprint(_printKey) != _opened.Value.Print;

    /// <summary>How many other users of the server a new host or port could be written to as well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersOtherUsers), nameof(OtherUsersLabel))]
    internal partial int OtherUsers { get; set; }

    /// <summary>Whether Save changes the other users' host and port too.</summary>
    [ObservableProperty]
    internal partial bool UpdatesOtherUsers { get; set; }

    /// <summary>Whether the host or port typed differs from the one the edit opened with, and others have the old one.</summary>
    internal bool OffersOtherUsers => OtherUsers > 0 && _opened is not null && !IsKept && HostProblem is null && (Host.Trim() != _opened.Value.Host || Port.Trim() != _opened.Value.Port);

    internal string OtherUsersLabel => UseText.UpdateOtherUsers(OtherUsers);

    /// <inheritdoc/>
    public int MaskedLength => EntryFieldRow.MaskWidth;

    /// <inheritdoc/>
    public string? Reveal() => ComposeAddress();

    /// <inheritdoc/>
    public void Conceal()
    {
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <summary>Fills every row from a connection, as the form opens or a version is chosen; what it lacks becomes empty.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="engineName">Its engine as the item spells it.</param>
    /// <param name="kept">The address, when it is the connection; null when the fields are.</param>
    /// <param name="withPassword">Whether its password goes in the password's row, or the row keeps what the item's form loaded.</param>
    internal void Load(DatabaseConnection connection, string engineName, string? kept, bool withPassword)
    {
        ArgumentNullException.ThrowIfNull(connection);

        _filling = true;
        Fill(connection, engineName, withPassword);
        KeptAddress.Clear();
        IsKept = kept is not null;
        IsByHand = IsKept;

        if (kept is not null)
        {
            KeptAddress.Load(kept);
        }

        _keptChanged = false;
        _filling = false;
        Refresh();
    }

    /// <summary>Fills the rows from fields another kind kept, whose engine nobody has said yet, or from the address kept with them.</summary>
    /// <param name="fields">The connection.</param>
    /// <param name="kept">The address, or null.</param>
    internal void Take(DatabaseConnection fields, string? kept)
    {
        if (kept is not null && DatabaseConnection.TryParse(kept) is { Engine: { } engine } read)
        {
            Load(read, engine.Name, kept, withPassword: false);
            return;
        }

        _filling = true;
        (Host, Port, Username, DatabaseName, _rawSsl) = (fields.Host, fields.Port, fields.Username, fields.Database, fields.SslMode);
        Replace(Options, fields.Options);
        _filling = false;
        Refresh();
    }

    /// <summary>Counts what the rows hold now as what the item holds, so only a later change is one.</summary>
    internal void Opened()
    {
        _opened = (Host.Trim(), Port.Trim(), Username, Rows().Fingerprint(_printKey));
        OptionsLeft();
        _openedWithOtherSsl = OptionsProblem is not null;
        _openedAs = (IsKept, EngineName);
        _keptChanged = false;
    }

    /// <summary>Says what filled the rows, such as the version chosen.</summary>
    internal void Say(string note) => PasteNote = note;

    private void Fill(DatabaseConnection connection, string engineName, bool withPassword)
    {
        var engine = connection.Engine;
        EngineChoice = engine is null ? Strings.AnotherDatabase : engine.IsCluster ? "MongoDB" : engine.Name;
        OtherEngine = engine is null ? engineName : string.Empty;
        ConnectBy = engine is { IsCluster: true } ? Strings.ClusterName : Strings.HostAndPort;
        Host = connection.Host;
        Port = connection.Port;
        Username = connection.Username;
        DatabaseName = connection.Database;

        if (withPassword)
        {
            PasswordReplaced?.Invoke();
            Replace(Password, connection.Password);
        }

        ReadOptions(engine, connection.SslMode, connection.Options);
        EngineNote = engine is null ? Strings.EngineNotKnown : string.Empty;
        HostProblem = null;
        PortProblem = null;
    }

    private static void Replace(SecretField field, string value)
    {
        if (value.Length > 0)
        {
            field.Replace(value);
        }
        else
        {
            field.Clear();
        }
    }

    // Puts each option in its own row, and the rest under Other options in their order; one given twice stays there whole.
    private void ReadOptions(DatabaseEngine? engine, string mode, string options)
    {
        _rawSsl = mode;
        SslRows = RowsOf(engine, mode, options);
        Ssl = engine?.SslOf(mode, options) is { } choice ? SslRows.First(row => row.Choice == choice) : engine is null && mode.Length == 0 ? SslRows[0] : SslRows[^1];
        var pairs = (Ssl.Choice is not null && engine is not null ? engine.WithoutSsl(options) : options).Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();

        string Take(string? name)
        {
            if (name is null || pairs.Where(pair => Uri.UnescapeDataString(pair.Split('=', 2)[0]) == name).ToList() is not [var only])
            {
                return string.Empty;
            }

            // A + or a parenthesis can be a driver's own spelling, so it stays as written among the others.
            if (only.AsSpan().ContainsAny('+', '('))
            {
                return string.Empty;
            }

            pairs.Remove(only);
            return DatabaseConnection.OptionsOf(only)[0].Value;
        }

        var (server, own, key) = engine?.Certificates ?? default;
        ServerCertificate = Take(server);
        OwnCertificate = Take(own);
        OwnKey = Take(key);
        SignInDatabase = IsMongo ? Take(DatabaseEngines.AuthSource) : string.Empty;
        ReplicaSet = IsMongo ? Take(DatabaseEngines.ReplicaSet) : string.Empty;
        Replace(Options, string.Join('&', pairs));
    }

    private static List<DatabaseSslRow> RowsOf(DatabaseEngine? engine, string mode = "", string options = "")
    {
        List<DatabaseSslRow> rows = [.. (engine?.SslChoices ?? [new DatabaseSslChoice(DatabaseSsl.Unset, string.Empty)]).Select(choice => new DatabaseSslRow(Label(choice, engine), WordOf(choice, engine), choice))];

        if (engine is null ? mode.Length > 0 : engine.SslOf(mode, options) is null)
        {
            rows.Add(new DatabaseSslRow(mode.Length > 0 ? Format(Strings.SslKept, DisplayTextSanitizer.Sanitize(mode).Text) : Strings.SslAmongOptions, string.Empty, null));
        }

        return rows;
    }

    /// <summary>An SSL choice in plain words, promising only what the setting does.</summary>
    internal static string Label(DatabaseSslChoice choice, DatabaseEngine? engine) => choice.Does switch
    {
        DatabaseSsl.Unset when engine is { IsCluster: true } => Strings.SslUnsetOn,
        DatabaseSsl.Unset when engine?.Name == "MongoDB" => Strings.SslUnsetOff,
        DatabaseSsl.Unset => Strings.SslUnset,
        DatabaseSsl.Off => Strings.SslOff,
        DatabaseSsl.WhenAsked when engine is { DatabaseInQuery: true } => Strings.SslOnlyWhatIsAsked,
        DatabaseSsl.WhenAsked => Strings.SslWhenAsked,
        DatabaseSsl.WhenOffered => Strings.SslWhenOffered,
        DatabaseSsl.Always => Strings.SslAlways,
        DatabaseSsl.AlwaysUnchecked => Strings.SslAlwaysUnchecked,
        DatabaseSsl.CheckedCertificate => Strings.SslCheckedCertificate,
        DatabaseSsl.CheckedName => Strings.SslCheckedName,
        _ => Strings.SslFromFirstMessage,
    };

    /// <summary>A connection's SSL in plain words, or its own word where the list doesn't have it.</summary>
    internal static string SslWords(DatabaseConnection connection) =>
        connection.Engine?.SslOf(connection.SslMode, connection.Options) is { } choice ? Label(choice, connection.Engine)
        : connection.SslMode.Length > 0 ? DisplayTextSanitizer.Sanitize(connection.SslMode).Text : connection.Engine is null ? Strings.SslUnset : Strings.SslAmongOptions;

    private static string WordOf(DatabaseSslChoice choice, DatabaseEngine? engine) =>
        engine?.TlsScheme is { } secure ? (choice.Does == DatabaseSsl.Off ? engine.Scheme : secure) + "://" : choice.Trust == true ? $"{choice.Word} + {engine!.TrustOption}" : choice.Word;

    partial void OnEngineChoiceChanged(string? oldValue, string? newValue) => EngineMoved(oldValue is null ? null : EngineOf(oldValue, ConnectBy));

    partial void OnConnectByChanged(string oldValue, string newValue)
    {
        if (IsMongo)
        {
            EngineMoved(EngineOf("MongoDB", oldValue));
        }
    }

    partial void OnOtherEngineChanged(string value) => RowChanged();

    private DatabaseEngine? EngineOf(string choice, string? connectBy) =>
        choice == Strings.AnotherDatabase ? DatabaseEngines.Named(OtherEngine) : DatabaseEngines.Named(choice == "MongoDB" && connectBy == Strings.ClusterName ? "MongoDB SRV" : choice);

    // Host, user, password and database stay; an old usual port goes, SSL moves to the same words, and a weaker choice is never made for the person.
    private void EngineMoved(DatabaseEngine? before)
    {
        if (_filling)
        {
            return;
        }

        var after = Engine;

        // The first engine chosen reads what the rows were given before it, such as by a change of kind.
        if (before is null && after is not null && _opened is null && (_rawSsl.Length > 0 || Options.HasValue))
        {
            _filling = true;
            ReadOptions(after, after.WordFor(_rawSsl) ?? _rawSsl, DatabaseConnection.QueryOf(Options.Compose()));
            EngineNote = string.Empty;
            _filling = false;
            RowChanged();
            return;
        }

        _filling = true;
        SslNote = string.Empty;
        EngineNote = after is null ? Strings.EngineNotKnown : before is null || before.Name.Split(' ')[0] == after.Name.Split(' ')[0] ? string.Empty : Format(Strings.WasEngineCheckBoth, before.Name);

        if (Port.Trim() == before?.DefaultPort)
        {
            Port = string.Empty;
        }

        // MongoDB reads the same settings by a host and by a cluster's name.
        var isMongo = before is not null && after is not null && before.Name.StartsWith("MongoDB", StringComparison.Ordinal) && after.Name.StartsWith("MongoDB", StringComparison.Ordinal);
        var others = Options.Compose();
        var foreign = isMongo || after is null ? [] : after.OtherSsl(others);

        if (isMongo && Ssl?.Choice is null)
        {
            SslRows = RowsOf(after, _rawSsl, others);
            Ssl = SslRows[^1];
            _filling = false;
            RowChanged();
            return;
        }

        // A word keypaste doesn't know, and a cluster with none set, are encrypted.
        var had = Ssl?.Choice is { } chosen ? before is { IsCluster: true } && chosen.Does == DatabaseSsl.Unset ? after is { IsCluster: false } ? DatabaseSsl.CheckedName : DatabaseSsl.Unset : chosen.Does
            : (_rawSsl.Length > 0 && !DatabaseEngines.TurnsTlsOff(_rawSsl)) || foreign.Count > 0 ? DatabaseSsl.Always : DatabaseSsl.Unset;
        var words = Ssl?.Label ?? string.Empty;
        var kept = after?.Closest(had);
        SslRows = RowsOf(after);
        Ssl = SslRows.FirstOrDefault(row => row.Choice == kept) ?? SslRows[0];
        _rawSsl = string.Empty;

        if (kept is not null && kept.Does != had && had is not (DatabaseSsl.Unset or DatabaseSsl.Off))
        {
            SslNote = Format(Strings.SslNotCarried, after!.Name, words, Ssl.Label);
        }

        if (foreign.Count > 0)
        {
            others = after!.WithoutSsl(others);
            SslNote = Format(Strings.SslOptionNotTaken, after.Name, string.Join(", ", foreign), Ssl.Label);
        }

        Replace(Options, others);
        _filling = false;
        RowChanged();
    }

    partial void OnHostChanged(string value)
    {
        HostProblem = null;
        RowChanged();
    }

    partial void OnPortChanged(string value)
    {
        PortProblem = null;
        RowChanged();
    }

    partial void OnUsernameChanged(string value) => RowChanged();

    partial void OnDatabaseNameChanged(string value) => RowChanged();

    partial void OnSslChanged(DatabaseSslRow? value)
    {
        SslNote = string.Empty;

        // A choice from the list takes the place of any SSL setting that was among the other options.
        if (!_filling && value?.Choice is not null && Engine is { } engine && Options.HasValue && engine.WithoutSsl(Options.Compose()) is var rest && rest != Options.Compose())
        {
            Replace(Options, rest);
        }

        RowChanged();
    }

    partial void OnServerCertificateChanged(string value) => RowChanged();

    partial void OnOwnCertificateChanged(string value) => RowChanged();

    partial void OnOwnKeyChanged(string value) => RowChanged();

    partial void OnSignInDatabaseChanged(string value) => RowChanged();

    partial void OnReplicaSetChanged(string value) => RowChanged();

    private void OnSecretChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
    {
        if (change.PropertyName == nameof(SecretField.MaskedLength))
        {
            RowChanged();
        }
    }

    private void OnKeptChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
    {
        if (_filling || !IsKept || change.PropertyName != nameof(SecretField.MaskedLength))
        {
            return;
        }

        // Written by hand: the rows show what it says now.
        _keptChanged = true;
        _filling = true;

        var typed = KeptAddress.Compose();

        if (DatabaseConnection.TryParse(Rows().FillInto(typed)) is { Engine: not null } read)
        {
            // One that takes the password from its row leaves the row as it is.
            Fill(read, read.Engine.Name, withPassword: !typed.Contains("{PASSWORD}", StringComparison.OrdinalIgnoreCase));
        }

        _filling = false;
        RowChanged();
    }

    private void RowChanged()
    {
        if (_filling)
        {
            return;
        }

        ForgetUndo();
        OptionsProblem = null;
        Refresh();
        Edited?.Invoke();
    }

    private static readonly string[] _derived =
    [
        nameof(TakesPort), nameof(PortBeside), nameof(PortPlaceholder), nameof(HostNote), nameof(TakesServerCertificate), nameof(TakesOwnCertificate), nameof(TakesOwnKey), nameof(TakesMongoRows),
        nameof(AdvancedHolds), nameof(AddressShown), nameof(AddressSpoken), nameof(HasAddress), nameof(AddressNote), nameof(OffersByHand), nameof(HostLabel), nameof(HostPlaceholder), nameof(IsCluster), nameof(SuggestedUsernames), nameof(OffersOtherUsers),
    ];

    private void Refresh()
    {
        ReadAddress();

        foreach (var name in _derived)
        {
            OnPropertyChanged(name);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void KeepAddress(bool byHand)
    {
        if (byHand)
        {
            PasswordReplaced?.Invoke();
        }

        _filling = true;
        var address = ComposeAddress();
        IsKept = byHand;
        IsByHand = byHand;
        KeptAddress.Clear();

        if (byHand && address is not null)
        {
            KeptAddress.Replace(address);
        }

        _keptChanged = byHand;
        _filling = false;
        RowChanged();
    }

    /// <summary>Says what is wrong with the host once its box is left.</summary>
    internal void HostLeft() => HostProblem = ProblemOfHost();

    /// <summary>Says what is wrong with the port once its box is left.</summary>
    internal void PortLeft() => PortProblem = Rows().Problem == DatabaseProblem.Port ? Strings.APortIsANumber : null;

    /// <summary>Says what is wrong with the other options once their box is left: SSL set there too, beside its own row.</summary>
    internal void OptionsLeft() =>
        OptionsProblem = !IsKept && Rows() is { SslMode.Length: > 0, Engine: { } engine } rows && engine.HasOtherSsl(rows.Options) ? Format(Strings.SslHasItsOwnRow, string.Join(", ", engine.OtherSsl(Options.Compose()))) : null;

    private string? ProblemOfHost()
    {
        if (IsKept || Rows().Problem != DatabaseProblem.Host)
        {
            return null;
        }

        if (Host.Contains("://", StringComparison.Ordinal))
        {
            return Strings.AWholeAddressPressPaste;
        }

        // db.internal:5433/newsletter, whose parts each have a row.
        var host = Host.Trim();
        var slash = host.IndexOf('/', StringComparison.Ordinal);
        var database = slash < 0 ? string.Empty : host[(slash + 1)..];
        var server = slash < 0 ? host : host[..slash];
        var colon = server.IndexOf(':', StringComparison.Ordinal);
        var port = colon < 0 ? string.Empty : server[(colon + 1)..];
        string Safe(string part) => DisplayTextSanitizer.Sanitize(part).Text;
        var put = host.Contains('@', StringComparison.Ordinal) ? string.Empty
            : port.Length > 0 && port.All(char.IsAsciiDigit) ? database.Length > 0 ? Format(Strings.PutValueInPortAndDatabase, port, Safe(database)) : Format(Strings.PutValueInPort, port)
            : database.Length > 0 && port.Length == 0 ? Format(Strings.PutValueInDatabase, Safe(database)) : string.Empty;
        return put.Length > 0 ? $"{Strings.OnlyTheServersNameGoesHere} {put}" : Strings.OnlyTheServersNameGoesHere;
    }

    /// <summary>Checks the rows before a save: a host or port that can't be right refuses it, unless the item was saved with it and it wasn't touched.</summary>
    /// <returns>The first wrong row, or null.</returns>
    internal DatabaseProblem? Refuses()
    {
        if (IsKept)
        {
            return null;
        }

        HostLeft();
        PortLeft();
        OptionsLeft();

        if (OptionsProblem is not null && !_openedWithOtherSsl)
        {
            ShowsAdvanced = true;
            return DatabaseProblem.OtherSsl;
        }

        return HostProblem is not null && _opened?.Host != Host.Trim() ? DatabaseProblem.Host
            : PortProblem is not null && _opened?.Port != Port.Trim() ? DatabaseProblem.Port : null;
    }

    /// <summary>What a save writes in the item's fields, each with its value or null for one that goes, and whether the address follows them; the user and password are the item's own to write.</summary>
    internal (IReadOnlyList<(string Field, string? Value, bool Protect)> Fields, bool? Follows) ComposeFields()
    {
        var connection = IsKept && DatabaseConnection.TryParse(ComposeAddress()) is { Engine: not null } read ? read : Rows();
        string? Held(string value) => value.Length > 0 ? value : null;
        var address = IsKept ? Held(KeptAddress.Compose()) : connection.Template();
        // A row saved wrong earlier keeps the address the item has.
        var keeps = !IsKept && address is null && connection.Problem is DatabaseProblem.Host or DatabaseProblem.Port;
        List<(string, string?, bool)> fields =
        [
            (DatabaseEngines.EngineField, Held(connection.Engine?.Name ?? EngineName), false),
            (IndexedEntry.HostField, Held(connection.Host), false),
            (DatabaseEngines.PortField, Held(connection.Port), false),
            (DatabaseEngines.DatabaseField, Held(connection.Database), false),
            (DatabaseEngines.SslModeField, Held(connection.SslMode), false),
            (KindFieldNames.Options, Held(connection.Options), true),
        ];

        if (!keeps)
        {
            fields.Add((DatabaseEngines.UrlField, address, true));
        }

        return (fields, keeps || address is null ? null : !IsKept);
    }

    private async Task PasteAsync()
    {
        using var pasted = await _clipboardText.ReadPlainPasteAsync().ConfigureAwait(true);

        if (pasted is null)
        {
            PasteFailed = true;
            PasteNote = Strings.PasteFromClipboardFailed;
            return;
        }

        var text = new string(pasted.Value).Trim();

        if (DatabaseConnection.TryParse(text) is not { } read || (read.Engine is null && !HasEngine))
        {
            PasteFailed = true;
            PasteNote = Strings.NotADatabaseAddress;
            return;
        }

        // A name=value; string that doesn't say its database is for the one chosen.
        var connection = read.Engine is null && Engine is { } chosen ? read with { Engine = chosen, SslMode = chosen.WordFor(read.SslMode) ?? read.SslMode } : read;
        var before = Remember();
        _filling = true;
        Fill(connection, EngineName, withPassword: true);
        EngineNote = string.Empty;
        SslNote = string.Empty;
        IsKept = read.Gap != DatabaseAddressGap.None;
        IsByHand = false;
        KeptAddress.Clear();

        if (IsKept)
        {
            KeptAddress.Replace(text);
        }

        _keptChanged = IsKept;
        _filling = false;
        Refresh();
        Edited?.Invoke();
        _undo = before;
        OnPropertyChanged(nameof(CanUndoPaste));
        UndoPasteCommand.NotifyCanExecuteChanged();
        PasteFailed = false;
        PasteNote = Filled(connection);
    }

    private string Filled(DatabaseConnection read)
    {
        if (read.Gap != DatabaseAddressGap.None)
        {
            return read.Gap == DatabaseAddressGap.Unread ? Strings.AddressUnread : read.Gap == DatabaseAddressGap.Tunnel ? Format(Strings.AddressThroughSsh, DisplayTextSanitizer.Sanitize(read.Tunnel).Text) : Strings.AddressKeptAsPasted;
        }

        List<string> named =
        [
            .. new (bool Has, string Label)[]
            {
                (true, HostLabel), (read.Port.Length > 0, Strings.Port), (read.Username.Length > 0, Strings.User), (read.Password.Length > 0, Strings.Password), (read.Database.Length > 0, DatabaseLabel),
            }.Where(part => part.Has).Select(part => part.Label.ToLower(CultureInfo.CurrentCulture)),
        ];

        if (Ssl?.Choice is { Does: not DatabaseSsl.Unset } && !(IsRedis && Ssl.Choice.Does == DatabaseSsl.Off))
        {
            named.Add(Strings.Ssl);
        }

        var what = named.Count > 1 ? Format(Strings.ValueAndValue, string.Join(", ", named[..^1]), named[^1]) : named[0];
        var extra = DatabaseConnection.OptionsOf(DatabaseConnection.QueryOf(Options.Compose())).Count;

        return extra > 0 ? extra == 1 ? Format(Strings.FilledValueOption, what) : Format(Strings.FilledValueOptions, what, Format(Strings.SettingsCount, extra))
            : read is { Username.Length: 0, Password.Length: 0 } ? Format(Strings.FilledValueNoSignInBoth, what)
            : read.Password.Length == 0 ? Format(Strings.FilledValueNoSignIn, what, Strings.Password.ToLower(CultureInfo.CurrentCulture))
            : Format(Strings.FilledValue, what);
    }

    private Snapshot Remember()
    {
        ForgetUndo();
        _undoPassword.TakeFrom(Password);
        _undoOptions.Replace(Options.Compose());
        _undoKept.Replace(KeptAddress.Compose());
        return new Snapshot(EngineChoice, OtherEngine, ConnectBy, Host, Port, Username, DatabaseName, SslRows, Ssl, _rawSsl, ServerCertificate, OwnCertificate, OwnKey, SignInDatabase, ReplicaSet, IsKept, IsByHand, EngineNote, SslNote, _keptChanged);
    }

    private void UndoPaste()
    {
        if (_undo is not { } before)
        {
            return;
        }

        _filling = true;
        EngineChoice = before.EngineChoice;
        OtherEngine = before.OtherEngine;
        ConnectBy = before.ConnectBy;
        (Host, Port, Username, DatabaseName) = (before.Host, before.Port, before.Username, before.Database);
        SslRows = before.SslRows;
        Ssl = before.Ssl;
        _rawSsl = before.RawSsl;
        (ServerCertificate, OwnCertificate, OwnKey, SignInDatabase, ReplicaSet) = (before.Server, before.Own, before.Key, before.SignIn, before.Replica);
        IsKept = before.IsKept;
        IsByHand = before.IsByHand;
        (EngineNote, SslNote, _keptChanged) = (before.EngineNote, before.SslNote, before.KeptChanged);
        PasswordReplaced?.Invoke();
        Password.TakeFrom(_undoPassword);
        Replace(Options, _undoOptions.Compose());
        Replace(KeptAddress, _undoKept.Compose());
        _filling = false;
        PasteNote = Strings.FillsEveryFieldFromTheClipboard;
        ForgetUndo();
        Refresh();
        Edited?.Invoke();
    }

    private void ForgetUndo()
    {
        _undo = null;
        _undoPassword.Clear();
        _undoOptions.Clear();
        _undoKept.Clear();
        OnPropertyChanged(nameof(CanUndoPaste));
        UndoPasteCommand.NotifyCanExecuteChanged();
    }

    internal static string Format(string words, params object[] values) => string.Format(CultureInfo.CurrentCulture, words, values);

    /// <inheritdoc/>
    public void Dispose()
    {
        Password.PropertyChanged -= OnSecretChanged;
        _undo = null;

        foreach (var field in new[] { Options, KeptAddress, _undoPassword, _undoOptions, _undoKept, _clipboardText })
        {
            field.Dispose();
        }
    }

    // What Undo paste puts back; its secrets wait in their own buffers.
    private sealed record Snapshot(
        string? EngineChoice, string OtherEngine, string ConnectBy, string Host, string Port, string Username, string Database, IReadOnlyList<DatabaseSslRow> SslRows, DatabaseSslRow? Ssl, string RawSsl,
        string Server, string Own, string Key, string SignIn, string Replica, bool IsKept, bool IsByHand, string EngineNote, string SslNote, bool KeptChanged);
}
