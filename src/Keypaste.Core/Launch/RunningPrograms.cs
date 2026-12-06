using System.Globalization;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Launch;

/// <summary>A program keypaste started with a stage's values that is still running: who started it, for which project and stage, and when; never a value.</summary>
/// <param name="Pid">Its process ID.</param>
/// <param name="Started">Its start time as the operating system reports it, which tells it from a later process given the same ID.</param>
/// <param name="Program">Its program's file name, without its arguments.</param>
/// <param name="Project">The project whose values it was started with.</param>
/// <param name="Stage">The stage.</param>
/// <param name="StartedAt">When the app listed it.</param>
public sealed record RunningProgram(int Pid, long Started, string Program, string Project, string Stage, DateTimeOffset StartedAt)
{
    /// <summary>The agent that started it, or null for a terminal's <c>keypaste run</c>.</summary>
    public string? Agent { get; init; }

    /// <summary>The vault that released its values.</summary>
    public string Vault { get; init; } = string.Empty;
}

/// <summary>How a Stop went.</summary>
/// <param name="Program">What was stopped.</param>
/// <param name="Whole">Whether everything it started was in reach; false where a program it started may have moved out of keypaste's reach.</param>
public sealed record StoppedProgram(RunningProgram Program, bool Whole);

/// <summary>
/// The programs keypaste started with values that are still running, as the app lists them on Activity with Stop: a terminal's
/// <c>keypaste run</c> through the app and an agent's run, each told to the app by the process that started it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing is listed that keypaste did not start.</b> A release the app made issues a one-time listing; the process that started
/// the program presents it with the program's ID and start time, and the program is listed only when the system says that process is
/// its parent and the start time matches, under the project and stage the release named, not ones the caller names.
/// </para>
/// <para>
/// <b>A listing is kept in <c>running.json</c> under keypaste's home,</b> so an app that restarts finds its runs again: an entry is
/// listed again only while a process with its ID and the same start time runs, so a reused ID is never taken for it, and an entry no
/// process matches is dropped. The file holds IDs, start times, program names, projects, stages and vaults, and no value.
/// </para>
/// <para>
/// The app starts no program: it only ends what it was told about, matched again by ID and start time just before (THREATS.md T-35).
/// </para>
/// </remarks>
public sealed class RunningPrograms
{
    /// <summary>The most programs listed; one more is refused rather than pushing another out.</summary>
    public const int MaximumListed = 64;

    /// <summary>The longest program name kept.</summary>
    public const int MaximumProgramLength = 128;

    /// <summary>How long a release's listing waits for its program to start.</summary>
    internal static readonly TimeSpan ListingLasts = TimeSpan.FromMinutes(2);

    private const int _maximumListings = 64;
    private const int _maximumFileBytes = 64 * 1024;

    private readonly Lock _gate = new();
    private readonly List<RunningProgram> _listed = [];
    private readonly Dictionary<string, Listing> _listings = new(StringComparer.Ordinal);
    private readonly string? _path;
    private readonly IProcessTree _tree;
    private readonly IProgramStopper _stopper;
    private readonly TimeProvider _clock;

    internal RunningPrograms(string? path, IProcessTree tree, IProgramStopper stopper, TimeProvider clock)
    {
        _path = path;
        _tree = tree ?? throw new ArgumentNullException(nameof(tree));
        _stopper = stopper ?? throw new ArgumentNullException(nameof(stopper));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        var read = Read();
        _listed.AddRange(read.Where(Runs));

        if (_listed.Count != read.Count)
        {
            Write();
        }
    }

    /// <summary>Raised on the thread that changed the list when a program is listed or leaves it.</summary>
    public event EventHandler? Changed;

    /// <summary>The app's list under keypaste's home, with what it held and still runs found again.</summary>
    /// <param name="home">keypaste's home, from <see cref="KeypasteHome.EnvironmentVariable"/>, or null for the default.</param>
    /// <param name="clock">What time a program is listed at.</param>
    /// <returns>The list.</returns>
    public static RunningPrograms In(string? home, TimeProvider clock) =>
        new(KeypasteHome.RunningPath(home), SystemProcessTree.Instance, SystemProgramStopper.Instance, clock);

    /// <summary>The start time the system reports for a process, which a run sends with its ID; null when it cannot be read.</summary>
    /// <param name="pid">The process.</param>
    /// <returns>Its start time in the system's own units.</returns>
    public static long? StartOf(int pid) => SystemProcessTree.Instance.Of(pid)?.Started;

    /// <summary>The name of the Windows job a run's child is put in, by which the app ends it and what it started.</summary>
    /// <param name="pid">The child.</param>
    /// <param name="started">Its start time as <see cref="StartOf"/> reads it.</param>
    /// <returns>A session-local job name.</returns>
    public static string JobName(int pid, long started) =>
        string.Create(CultureInfo.InvariantCulture, $"Local\\keypaste-run-{pid}-{started}");

    /// <summary>The programs listed now, oldest first; any that no longer runs leaves the list first.</summary>
    /// <returns>The list.</returns>
    public IReadOnlyList<RunningProgram> List()
    {
        List<RunningProgram> listed;

        lock (_gate)
        {
            listed = [.. _listed];
        }

        var gone = listed.Where(program => !Runs(program)).ToList();

        if (gone.Count > 0)
        {
            Forget(gone);
        }

        return [.. listed.Except(gone)];
    }

    /// <summary>Issues the one-time listing a release hands to whoever starts its program.</summary>
    /// <param name="project">The project released.</param>
    /// <param name="stage">The stage released.</param>
    /// <param name="vault">The vault that released it.</param>
    /// <param name="agent">The agent it was released to, or null for a terminal.</param>
    /// <returns>The listing, an unguessable word the program's starter presents once.</returns>
    public string Issue(string project, string stage, string vault, string? agent)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(vault);

        var word = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            foreach (var spent in _listings.Where(pair => pair.Value.Until <= now).Select(pair => pair.Key).ToList())
            {
                _listings.Remove(spent);
            }

            if (_listings.Count >= _maximumListings)
            {
                _listings.Remove(_listings.MinBy(pair => pair.Value.Until).Key);
            }

            _listings[word] = new Listing(project, stage, vault, agent, now + ListingLasts);
        }

        return word;
    }

    /// <summary>Lists the program a release's listing was presented for, once the system confirms it.</summary>
    /// <param name="listing">The listing the release issued.</param>
    /// <param name="pid">The program's process.</param>
    /// <param name="started">Its start time as its starter read it.</param>
    /// <param name="program">Its program's file name.</param>
    /// <param name="starter">The process that presented the listing, or null when the system did not say.</param>
    /// <returns>Whether it is listed, and why not.</returns>
    internal (bool Listed, string Reason) Add(string listing, int pid, long started, string program, int? starter)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(program);

        Listing? issued;
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            // Spent on its first presentation, whatever comes of it, so no listing is tried twice.
            if (_listings.Remove(listing, out issued) && issued.Until <= now)
            {
                issued = null;
            }
        }

        if (issued is null)
        {
            return (false, "the release this run names was not made here or was already used");
        }

        if (starter is null)
        {
            return (false, "keypaste could not tell which process asked");
        }

        // The system, not the caller, says this process runs and that the caller started it.
        if (_tree.Of(pid) is not { Started: { } running, Parent: { } parent } || running != started || parent != starter)
        {
            return (false, "that process is not one the asking process started");
        }

        var named = Path.GetFileName(program.Replace('\\', '/'));
        var shown = EntryNameSanitizer.SanitizeProse(named.Length == 0 ? "program" : named, MaximumProgramLength).Text;
        var entry = new RunningProgram(pid, started, shown, issued.Project, issued.Stage, now) { Agent = issued.Agent, Vault = issued.Vault };

        lock (_gate)
        {
            if (_listed.Any(other => other.Pid == pid && other.Started == started))
            {
                return (true, string.Empty);
            }

            if (_listed.Count >= MaximumListed)
            {
                return (false, string.Create(CultureInfo.InvariantCulture, $"the app already lists {MaximumListed} programs"));
            }

            _listed.Add(entry);
            Write();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return (true, string.Empty);
    }

    /// <summary>Takes a program off the list when the process that started it says it ended.</summary>
    /// <param name="pid">The program's process.</param>
    /// <param name="started">Its start time.</param>
    /// <returns>Whether it was listed.</returns>
    internal bool End(int pid, long started)
    {
        RunningProgram? ended;

        lock (_gate)
        {
            ended = _listed.FirstOrDefault(program => program.Pid == pid && program.Started == started);
        }

        if (ended is null)
        {
            return false;
        }

        Forget([ended]);
        return true;
    }

    /// <summary>Ends a listed program and what it started, after matching its ID and start time again.</summary>
    /// <param name="program">The program, as <see cref="List"/> gave it.</param>
    /// <returns>How it went, or null when it had already ended or is no longer listed.</returns>
    public StoppedProgram? Stop(RunningProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);

        bool listed;

        lock (_gate)
        {
            listed = _listed.Contains(program);
        }

        if (!listed)
        {
            return null;
        }

        StoppedProgram? stopped = null;

        // Matched again just before, so an ID the system gave a newer process is never ended.
        if (Runs(program))
        {
            stopped = new StoppedProgram(program, _stopper.Stop(program.Pid, program.Started));
        }

        Forget([program]);
        return stopped;
    }

    /// <summary>Ends every listed program <paramref name="which"/> selects, as <see cref="Stop"/> does each.</summary>
    /// <param name="which">Which to stop.</param>
    /// <returns>What was stopped.</returns>
    public IReadOnlyList<StoppedProgram> StopWhere(Func<RunningProgram, bool> which)
    {
        ArgumentNullException.ThrowIfNull(which);

        List<RunningProgram> chosen;

        lock (_gate)
        {
            chosen = [.. _listed.Where(which)];
        }

        return [.. chosen.Select(Stop).OfType<StoppedProgram>()];
    }

    private bool Runs(RunningProgram program) => _tree.Of(program.Pid)?.Started == program.Started;

    private void Forget(IReadOnlyCollection<RunningProgram> programs)
    {
        lock (_gate)
        {
            if (_listed.RemoveAll(programs.Contains) == 0)
            {
                return;
            }

            Write();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Writes the list as it is; called under the gate. A file that cannot be written costs only finding runs again after a restart.</summary>
    private void Write()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            if (_listed.Count == 0)
            {
                if (File.Exists(_path))
                {
                    HomeFiles.Delete(_path);
                }

                return;
            }

            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteStartArray("running");

                foreach (var program in _listed)
                {
                    json.WriteStartObject();
                    json.WriteNumber("pid", program.Pid);
                    json.WriteNumber("started", program.Started);
                    json.WriteString("program", program.Program);
                    json.WriteString("project", program.Project);
                    json.WriteString("stage", program.Stage);
                    json.WriteString("vault", program.Vault);

                    if (program.Agent is { } agent)
                    {
                        json.WriteString("agent", agent);
                    }

                    json.WriteString("listed_at", program.StartedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            HomeFiles.CreateOwnerOnlyFolder(Path.GetDirectoryName(_path)!);
            HomeFiles.Replace(_path, buffer.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The list in memory stands; only a restart's finding them again is lost.
        }
    }

    /// <summary>What the file holds, each entry whole; a file that does not read whole reads as empty.</summary>
    private List<RunningProgram> Read()
    {
        if (_path is null)
        {
            return [];
        }

        try
        {
            var info = new FileInfo(_path);

            if (!info.Exists || info.Length > _maximumFileBytes)
            {
                return [];
            }

            using var document = JsonDocument.Parse(File.ReadAllBytes(_path));

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("running", out var running)
                || running.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            List<RunningProgram> read = [];

            foreach (var element in running.EnumerateArray().Take(MaximumListed))
            {
                if (element.ValueKind == JsonValueKind.Object
                    && element.TryGetProperty("pid", out var pid) && pid.ValueKind == JsonValueKind.Number && pid.TryGetInt32(out var id) && id > 1
                    && element.TryGetProperty("started", out var started) && started.ValueKind == JsonValueKind.Number && started.TryGetInt64(out var start)
                    && Text(element, "program") is { } program
                    && Text(element, "project") is { } project
                    && Text(element, "stage") is { } stage
                    && Text(element, "vault") is { } vault
                    && Text(element, "listed_at") is { } listedAt
                    && DateTimeOffset.TryParse(listedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                {
                    read.Add(new RunningProgram(id, start, program, project, stage, at) { Agent = Text(element, "agent"), Vault = vault });
                }
            }

            return read;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record Listing(string Project, string Stage, string Vault, string? Agent, DateTimeOffset Until);
}
