using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

using static Keypaste.Core.Ipc.ApproverWire;

namespace Keypaste.Core.Ipc;

// A terminal's project commands while the app has the vault open: names, never a value.
public static partial class ApproverProtocol
{
    /// <summary>Encodes a question about the vault's projects.</summary>
    /// <param name="request">What is asked.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ProjectNamesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new ProjectNamesRequestFrame(request), Wire.ProjectNamesRequestFrame);
    }

    /// <summary>Encodes the names of the vault's projects, or a refusal when they do not fit one frame.</summary>
    /// <param name="reply">The names, or why there are none.</param>
    /// <returns>The frame's bytes, without a delimiter. Never over <see cref="MessageFramer.MaximumPayloadBytes"/>.</returns>
    public static byte[] Encode(ProjectNamesReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        var frame = JsonSerializer.SerializeToUtf8Bytes(new ProjectNamesReplyFrame(reply), Wire.ProjectNamesReplyFrame);

        return frame.Length <= MessageFramer.MaximumPayloadBytes
            ? frame
            : JsonSerializer.SerializeToUtf8Bytes(
                new ProjectNamesReplyFrame(new ProjectNamesReply(null, AuditMethod.Failed, "these projects hold more names than the app can hand over in one reply")),
                Wire.ProjectNamesReplyFrame);
    }

    /// <summary>Decodes a question about the vault's projects.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was well formed, naming its stages as pairs.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ProjectNamesRequest? request)
    {
        request = null;

        if (!TryAttached(frame, ProjectNamesKind, out var vault, out var session, out var root)
            || !TryBoolean(root, "compares", out var compares)
            || !TryOptionalString(root, "project", out var project)
            || !TryOptionalString(root, "stage", out var stage)
            || !TryOptionalString(root, "other", out var other)
            || (stage is null) != (other is null)
            || (stage is not null && !(EnvProfileNames.IsValid(stage, out _) && EnvProfileNames.IsValid(other!, out _))))
        {
            return false;
        }

        request = new ProjectNamesRequest(new ProjectQuestion(project, compares) { Stages = stage is null ? null : (stage, other!) })
        {
            Vault = vault,
            Session = session,
            UnderAgent = TrueOnly(root, "under_agent"),
        };
        return true;
    }

    /// <summary>Decodes the names of the vault's projects.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ProjectNamesReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, ProjectNamesKind) || !TryInteger(root, "method", out var method) || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            var known = Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed;

            if (known != AuditMethod.LookedUp)
            {
                reply = new ProjectNamesReply(null, known, reason);
                return true;
            }

            List<ProjectKey> keys = [];

            if (!TryRows(root, "projects", (JsonElement row, out ProjectListing? project) => TryProject(row, keys, out project), out var projects)
                || !TryRows<StageComparison>(root, "comparisons", TryComparison, out var comparisons)
                || !TryStrings(root, "warnings", out var warnings))
            {
                return false;
            }

            reply = new ProjectNamesReply(new ProjectReading(projects) { Keys = keys, Comparisons = comparisons, Warnings = warnings }, known, reason);
            return true;
        }
    }

    private delegate bool TryRow<T>(JsonElement row, out T? value) where T : class;

    private static bool TryRows<T>(JsonElement root, string name, TryRow<T> read, out IReadOnlyList<T> rows) where T : class
    {
        List<T> found = [];
        rows = found;

        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var row in array.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !read(row, out var value) || value is null)
            {
                return false;
            }

            found.Add(value);
        }

        return true;
    }

    private static bool TryProject(JsonElement row, List<ProjectKey> keys, [NotNullWhen(true)] out ProjectListing? project)
    {
        project = TryString(row, "name", out var name) && TryRows(row, "stages", (JsonElement stage, out ProjectEnvironment? read) => TryStage(stage, keys, out read), out var stages)
            ? new ProjectListing(name, stages)
            : null;

        return project is not null;
    }

    private static bool TryStage(JsonElement row, List<ProjectKey> keys, [NotNullWhen(true)] out ProjectEnvironment? stage)
    {
        stage = null;

        if (!TryString(row, "name", out var name) || !TryBoolean(row, "protected", out var isProtected) || !row.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        List<EntryName> members = [];

        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !TryName(item, out var member) || !TryStrings(item, "keys", out var held))
            {
                return false;
            }

            members.Add(member);
            keys.AddRange(held.Select(key => new ProjectKey(name, member, key)));
        }

        stage = new ProjectEnvironment(name, isProtected, members);
        return true;
    }

    private static bool TryComparison(JsonElement row, [NotNullWhen(true)] out StageComparison? comparison)
    {
        comparison = TryString(row, "stage", out var a) && TryString(row, "other", out var b) && TryRows<EnvDiffLine>(row, "lines", TryDifference, out var lines)
            ? new StageComparison(a, b, lines)
            : null;

        return comparison is not null;
    }

    private static bool TryDifference(JsonElement row, [NotNullWhen(true)] out EnvDiffLine? line)
    {
        line = TryString(row, "key", out var key)
            && TryInteger(row, "kind", out var kind) && Enum.IsDefined((EnvDiffKind)kind)
            && TryString(row, "in", out var stage)
            && TryOptionalString(row, "detail", out var detail)
                ? new EnvDiffLine(key, (EnvDiffKind)kind, stage, detail)
                : null;

        return line is not null;
    }
}

internal sealed class ProjectNamesRequestFrame(ProjectNamesRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ProjectNamesKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string? Project => request.Question.Project;
    public bool Compares => request.Question.Compares;
    public string? Stage => request.Question.Stages?.A;
    public string? Other => request.Question.Stages?.B;
    public bool? UnderAgent => request.UnderAgent ? true : null;
}

internal sealed class ProjectNamesReplyFrame(ProjectNamesReply reply)
{
    private readonly ILookup<(string, EntryName), string> _keys = (reply.Reading?.Keys ?? []).ToLookup(key => (key.Stage, key.Item), key => key.Key);

    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ProjectNamesKind;
    public int Method => (int)reply.Method;
    public string Reason => reply.Reason;
    public IEnumerable<ProjectNamesRow>? Projects => reply.Reading?.Projects.Select(project => new ProjectNamesRow(project, _keys));
    public IEnumerable<ComparisonRow>? Comparisons => reply.Reading?.Comparisons.Select(comparison => new ComparisonRow(comparison));
    public IReadOnlyList<string>? Warnings => reply.Reading?.Warnings;
}

internal sealed class ProjectNamesRow(ProjectListing project, ILookup<(string, EntryName), string> keys)
{
    public string Name => project.Name;
    public IEnumerable<ProjectStageRow> Stages => project.Environments.Select(stage => new ProjectStageRow(stage, keys));
}

internal sealed class ProjectStageRow(ProjectEnvironment stage, ILookup<(string, EntryName), string> keys)
{
    public string Name => stage.Name;
    public bool Protected => stage.IsProtected;
    public IEnumerable<ProjectItemRow> Items => stage.Members.Select(member => new ProjectItemRow(member, keys[(stage.Name, member)]));
}

internal sealed class ProjectItemRow(EntryName item, IEnumerable<string> keys)
{
    public string Group => item.GroupPath;
    public string Title => item.Title;
    public IEnumerable<string> Keys => keys;
}

internal sealed class ComparisonRow(StageComparison comparison)
{
    public string Stage => comparison.A;
    public string Other => comparison.B;
    public IEnumerable<DifferenceRow> Lines => comparison.Lines.Select(line => new DifferenceRow(line));
}

internal sealed class DifferenceRow(EnvDiffLine line)
{
    public string Key => line.Key;
    public int Kind => (int)line.Kind;
    public string In => line.Profile;
    public string? Detail => line.Detail;
}

