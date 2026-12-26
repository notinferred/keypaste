using System.Text.Json.Serialization;
using Keypaste.Core.Audit;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ipc;

/// <summary>Writes the approver frames below without reflection, so the trim and AOT analyzers accept it.</summary>
/// <remarks>
/// Each frame is a view of its message that names the wire members in wire order: the generator
/// writes properties in declaration order, and a member that is null is left out unless it says
/// otherwise.
/// </remarks>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Serialization,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(NamesRequestFrame))]
[JsonSerializable(typeof(NamesReplyFrame))]
[JsonSerializable(typeof(FindRequestFrame))]
[JsonSerializable(typeof(FindReplyFrame))]
[JsonSerializable(typeof(AttachRequestFrame))]
[JsonSerializable(typeof(AttachReplyFrame))]
[JsonSerializable(typeof(CredentialRequestFrame))]
[JsonSerializable(typeof(CredentialReplyFrame))]
[JsonSerializable(typeof(SetRequestFrame))]
[JsonSerializable(typeof(SetReplyFrame))]
[JsonSerializable(typeof(EnvRequestFrame))]
[JsonSerializable(typeof(EnvReplyFrame))]
[JsonSerializable(typeof(AttachedFrame))]
[JsonSerializable(typeof(LockReplyFrame))]
[JsonSerializable(typeof(RulesChangeRequestFrame))]
[JsonSerializable(typeof(RulesChangeReplyFrame))]
[JsonSerializable(typeof(SaveRequestFrame))]
[JsonSerializable(typeof(SaveReplyFrame))]
[JsonSerializable(typeof(ValueRequestFrame))]
[JsonSerializable(typeof(ValueReplyFrame))]
[JsonSerializable(typeof(ItemChangeRequestFrame))]
[JsonSerializable(typeof(ItemChangeReplyFrame))]
[JsonSerializable(typeof(RunRequestFrame))]
[JsonSerializable(typeof(RunReplyFrame))]
[JsonSerializable(typeof(WithdrawFrame))]
[JsonSerializable(typeof(WaitingFrame))]
[JsonSerializable(typeof(EditRequestFrame))]
[JsonSerializable(typeof(EditReplyFrame))]
[JsonSerializable(typeof(ItemExistsRequestFrame))]
[JsonSerializable(typeof(ItemExistsReplyFrame))]
[JsonSerializable(typeof(BrowserPairRequestFrame))]
[JsonSerializable(typeof(BrowserCheckRequestFrame))]
[JsonSerializable(typeof(BrowserListRequestFrame))]
[JsonSerializable(typeof(BrowserReleaseRequestFrame))]
[JsonSerializable(typeof(BrowserShowRequestFrame))]
[JsonSerializable(typeof(BrowserReplyFrame))]
[JsonSerializable(typeof(BrowserListReplyFrame))]
[JsonSerializable(typeof(BrowserFillReplyFrame))]
[JsonSerializable(typeof(BrowserGenerateRequestFrame))]
[JsonSerializable(typeof(BrowserGenerateReplyFrame))]
[JsonSerializable(typeof(BrowserSaveRequestFrame))]
[JsonSerializable(typeof(BrowserSaveReplyFrame))]
[JsonSerializable(typeof(BrowserCodeRequestFrame))]
[JsonSerializable(typeof(BrowserCodeReplyFrame))]
[JsonSerializable(typeof(BrowserHasCodeRequestFrame))]
[JsonSerializable(typeof(BrowserHasCodeReplyFrame))]
[JsonSerializable(typeof(BrowserNeverSitesRequestFrame))]
[JsonSerializable(typeof(BrowserNeverSitesReplyFrame))]
[JsonSerializable(typeof(ShellRequestFrame))]
[JsonSerializable(typeof(ShellAliveReplyFrame))]
[JsonSerializable(typeof(AttachmentPartRequestFrame))]
[JsonSerializable(typeof(AttachmentPartReplyFrame))]
[JsonSerializable(typeof(ShareReceivedRequestFrame))]
[JsonSerializable(typeof(ShareReceivedReplyFrame))]
internal sealed partial class ApproverJsonContext : JsonSerializerContext
{
}

internal sealed class NamesRequestFrame(NamesRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.NamesKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public IReadOnlyList<string> Exposure => request.Exposure;
    public string? ClientLabel => request.ClientLabel;
    public bool? Waits => request.Waits ? null : false;
}

internal sealed class NamesReplyFrame(NamesReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.NamesKind;
    public bool Unlocked => reply.VaultUnlocked;
    public string Reason => reply.Reason;
    public bool Complete => reply.Complete;
    public string? Session => reply.Session;
    public int? Method => (int?)reply.Refusal;
    public bool Recorded => reply.Recorded;
    public IEnumerable<NameRow> Names => NameRow.Of(reply.Names);
}

internal sealed class NameRow(ListedEntry entry)
{
    public string Group => entry.Name.GroupPath;
    public string Title => entry.Name.Title;
    public IEnumerable<ListedFieldRow> Fields => ListedFieldRow.Of(entry);
    public IReadOnlyList<string> Tags => entry.Tags;

    public static IEnumerable<NameRow> Of(IEnumerable<ListedEntry> entries) => entries.Select(entry => new NameRow(entry));
}

/// <summary>One field a listing names, as <c>{name, type, release}</c>: its type's token and what that type lets leave.</summary>
internal sealed class ListedFieldRow(string name, FieldType type)
{
    public string Name => name;
    public string Type => FieldTypes.Token(type);
    public string Release => FieldTypes.ReleaseToken(FieldTypes.Of(type).Release);

    public static IEnumerable<ListedFieldRow> Of(ListedEntry entry) => entry.Fields.Select(field => new ListedFieldRow(field, entry.TypeOf(field)));
}

internal sealed class FindRequestFrame(FindRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.FindKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public IReadOnlyList<string> Exposure => request.Exposure;
    public string? ClientLabel => request.ClientLabel;
    public string? Text => request.Text;
    public string? Host => request.Host;
    public int? ItemKind => (int?)request.Kind;
    public string? RelatedTo => request.RelatedTo;
    public string? Project => request.Project;
    public bool? Waits => request.Waits ? null : false;
}

internal sealed class FindReplyFrame(FindReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.FindKind;
    public bool Unlocked => reply.VaultUnlocked;
    public string Reason => reply.Reason;
    public bool Complete => reply.Complete;
    public string? Session => reply.Session;
    public int? Method => (int?)reply.Refusal;
    public bool Recorded => reply.Recorded;
    public IEnumerable<FoundRow> Found => FoundRow.Of(reply.Found);
    public IEnumerable<FoundProjectRow> Projects => reply.Projects.Select(project => new FoundProjectRow(project));
}

internal sealed class FoundProjectRow(AccessProject project)
{
    public string Name => project.Name;
    public IReadOnlyList<string> Environments => project.Environments;
    public int Items => project.Items;
}

internal sealed class FoundRow(FoundAccess found)
{
    public string Group => found.Entry.Listing.Name.GroupPath;
    public string Title => found.Entry.Listing.Name.Title;
    public int Kind => (int)found.Entry.Kind;
    public string? Origin => found.Entry.Origin?.ToString();
    public string? Username => found.Entry.Username;
    public IEnumerable<ListedFieldRow> Fields => ListedFieldRow.Of(found.Entry.Listing);
    public IReadOnlyList<string> Tags => found.Entry.Listing.Tags;
    public IEnumerable<LinkRow> Links => found.Links.Select(link => new LinkRow(link));

    public static IEnumerable<FoundRow> Of(IEnumerable<FoundAccess> found) => found.Select(item => new FoundRow(item));
}

internal sealed class LinkRow(AccessLink link)
{
    public string Group => link.Name.GroupPath;
    public string Title => link.Name.Title;
    public string? Site => link.Site;
    public IReadOnlyList<string> Projects => link.Projects;
    public bool SameAccount => link.SameAccount;
    public bool References => link.References;
    public bool ReferencedBy => link.ReferencedBy;
}

internal sealed class AttachRequestFrame(AttachRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.AttachKind;
    public string Vault => request.Vault;
    public string? ClientName => request.Client?.Name;
    public string? ClientVersion => request.Client?.Version;
    public string? ClientLabel => request.Client?.Label;
    public string? ClientFolder => request.Client?.Folder;
    public IReadOnlyList<string>? Exposure => request.Exposure;
    public string? Browser => request.Browser;

    // Every peer of this version reads the owner's word on a request's place before its reply; an older peer says nothing and is told nothing.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "The serializer writes instance members only.")]
    public bool HearsPlaces => true;
}

internal sealed class AttachReplyFrame(AttachReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.AttachKind;
    public string? Session => reply.Session;
    public int? Method => (int?)reply.Refusal;
    public string Reason => reply.Reason;
    public string? OwnerVersion => reply.OwnerVersion;
    public string? DatabaseHash => reply.DatabaseHash;
    public IReadOnlyList<string>? BrowserFeatures => reply.BrowserFeatures;
    public IReadOnlyList<string>? Edits => reply.Edits;
}

internal sealed class CredentialRequestFrame(CredentialRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.CredentialKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Entry => request.Entry;
    public string Field => request.Field;
    public string? Attachment => request.Attachment;
    public string Reason => request.Reason;
    public IReadOnlyList<string> Exposure => request.Exposure;
    public string? Client => request.ClientName;
    public string? ClientVersion => request.ClientVersion;
    public string? ClientLabel => request.ClientLabel;
}

internal sealed class CredentialReplyFrame(CredentialReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.CredentialKind;
    public string Decision => reply.Decision == AuditDecision.Granted ? "granted" : "denied";
    public int Method => (int)reply.Method;
    public string Reason => reply.Reason;
    public int CodeSeconds => reply.CodeSeconds;
    public string? Entry => reply.Entry;
    public string? Session => reply.Session;
    public bool Recorded => reply.Recorded;
    public string? Value => reply.Value;
}

internal sealed class SetRequestFrame(SetRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.SetKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public IEnumerable<SetItemRow> Items => request.Items.Select(item => new SetItemRow(item));
    public string Reason => request.Reason;
    public IReadOnlyList<string> Exposure => request.Exposure;
    public string? Client => request.ClientName;
    public string? ClientVersion => request.ClientVersion;
    public string? ClientLabel => request.ClientLabel;
}

internal sealed class SetItemRow(SetItem item)
{
    public string Entry => item.Entry;
    public string Field => item.Field;
}

internal sealed class SetReplyFrame(SetReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.SetKind;
    public string Decision => reply.Decision == AuditDecision.Granted ? "granted" : "denied";
    public int Method => (int)reply.Method;
    public string Reason => reply.Reason;
    public string? Session => reply.Session;
    public bool Recorded => reply.Recorded;
    public IEnumerable<SetFieldRow> Fields => reply.Fields.Select(released => new SetFieldRow(released));
}

internal sealed class SetFieldRow(SetField released)
{
    public string Entry => released.Entry;
    public string Field => released.Field;
    public string Value => released.Value;
    public int CodeSeconds => released.CodeSeconds;
}

internal sealed class EnvRequestFrame(EnvRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.EnvProfileKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Project => request.Project;
    public IReadOnlyList<string> Command => request.Command;
    public string Directory => request.Directory;
    public string Profile => request.Profile;
    public IReadOnlyList<string>? Keys => request.Keys;

    // An empty string stands for a key without an ID, since a strings array carries no null.
    public IEnumerable<string>? Ids => request.Ids?.Select(id => id ?? string.Empty);
    public IReadOnlyList<string>? FileLines => request.FileLines;
    public string? Launch => request.Launch;
    public string? Folder => request.Folder;
    public string? SealedFile => request.SealedFile is { } bytes ? Convert.ToBase64String(bytes) : null;
}

internal sealed class EnvReplyFrame(EnvReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.EnvKind;
    public string Project => reply.Set.Project;
    public string Profile => reply.Set.Profile;
    public int Outcome => (int)reply.Set.Outcome;
    public string Reason => reply.Reason;
    public int? Method => (int?)reply.Refusal;
    public IEnumerable<ProblemRow> Problems => ProblemRow.Of(reply.Set);
    public IEnumerable<VariableRow>? Variables => VariableRow.Of(reply.Set);
    public IEnumerable<WarningRow>? Warnings => reply.Set.Warnings.Count > 0 ? reply.Set.Warnings.Select(warning => new WarningRow(warning)) : null;
}

internal sealed class WarningRow(EnvReferenceWarning warning)
{
    public string Name => warning.Name;
    public string Reference => warning.Reference;
    public string Reason => warning.Reason;
    public string? Rewrite => warning.Rewrite;
}

internal sealed class ProblemRow(EnvProblem problem)
{
    public string Key => problem.Key;
    public string Reason => problem.Reason;

    public static IEnumerable<ProblemRow> Of(EnvResolved set) => set.Problems.Select(problem => new ProblemRow(problem));
}

internal sealed class VariableRow(EnvVariable variable)
{
    public string Key => variable.Key;
    public string Value => variable.Value;

    /// <summary>True for a File variable, whose value is its content as base64; absent otherwise, so a set without one is written as before.</summary>
    public bool? File => variable.IsFile ? true : null;

    /// <summary>The set's values, or null for a set that was not released, so a refusal has no member to carry one in.</summary>
    public static IEnumerable<VariableRow>? Of(EnvResolved set) =>
        set.Outcome == EnvOutcome.Resolved ? set.Variables.Select(variable => new VariableRow(variable)) : null;

    /// <summary>The texts filled into a released set's values, or null when none were or the set was not released, so a frame without one is written as before.</summary>
    public static IEnumerable<VariableRow>? FillsOf(EnvResolved set) =>
        set.Outcome == EnvOutcome.Resolved && set.Fills.Count > 0 ? set.Fills.Select(fill => new VariableRow(fill)) : null;
}

internal sealed class AttachedFrame(string kind, string vault, string session)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind => kind;
    public string Vault => vault;
    public string Session => session;
}

internal sealed class ShellRequestFrame(string kind, ShellLoadRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind => kind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Project => request.Project;
    public string Stage => request.Stage;
    public string Directory => request.Directory;
    public string Shell => request.Shell.Wire();
    public int ShellPid => request.ShellPid;
    public long? ShellStart => request.ShellStart;
    public IReadOnlyList<string>? FileLines => request.FileLines;
    public string? Folder => request.Folder;
    public string? SealedFile => request.SealedFile is { } bytes ? Convert.ToBase64String(bytes) : null;
}

internal sealed class ShellAliveReplyFrame(ShellAliveReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ShellAliveKind;
    public bool Alive => reply.Alive;
    public string Reason => reply.Reason;
    public bool? Held => reply.Held ? true : null;
}

internal sealed class WithdrawFrame
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.WithdrawKind;
}

internal sealed class WaitingFrame(int place)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.WaitingKind;
    public int Place => place;
}

internal sealed class RulesChangeRequestFrame(RulesChangeRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.RulesKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Agent => request.Agent;
    public string Change => ApproverWire.ChangeWord(request.Change);
    public string Target => request.Target;
}

internal sealed class RulesChangeReplyFrame(RulesChangeReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.RulesKind;
    public bool Changed => reply.Changed;
    public string Reason => reply.Reason;
    public bool Recorded => reply.Recorded;
    public int? Method => (int?)reply.Refusal;
}

internal sealed class LockReplyFrame(LockReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.LockKind;
    public bool Locked => reply.Locked;
    public string Reason => reply.Reason;
}

internal sealed class RunRequestFrame(RunRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.RunKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Program => request.Program;
    public IReadOnlyList<string> Command => request.Command;
    public string Directory => request.Directory;
    public string? Project => request.Project;
    public string Profile => request.Profile;
    public IReadOnlyList<string>? Keys => request.Keys;
    public IEnumerable<ReferenceRow>? References => request.References?.Select(reference => new ReferenceRow(reference));
    public string Reason => request.Reason;
    public IReadOnlyList<string> Exposure => request.Exposure;
    public string? ClientName => request.ClientName;
    public string? ClientVersion => request.ClientVersion;
    public string? ClientLabel => request.ClientLabel;
}

internal sealed class ReferenceRow(RunReference reference)
{
    public string Name => reference.Name;
    public string Ref => reference.Reference;
}

internal sealed class RunReplyFrame(RunReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.RunKind;
    public string Project => reply.Set.Project;
    public string Profile => reply.Set.Profile;
    public int Outcome => (int)reply.Set.Outcome;
    public string Reason => reply.Reason;
    public int Method => (int)reply.Method;
    public IReadOnlyList<string> Entries => reply.Entries;
    public string? Session => reply.Session;
    public bool Recorded => reply.Recorded;
    public IEnumerable<ProblemRow> Problems => ProblemRow.Of(reply.Set);
    public IEnumerable<VariableRow>? Variables => VariableRow.Of(reply.Set);
    public IEnumerable<VariableRow>? Fills => VariableRow.FillsOf(reply.Set);
}

internal sealed class EditRequestFrame(EditRequest request)
{
    private readonly TerminalEdit _edit = request.Edit;

    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.EditKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string? Folder => request.Folder;
    public string? SealedFile => request.SealedFile is { } bytes ? Convert.ToBase64String(bytes) : null;
    public string Action => ApproverWire.ActionWord(_edit.Action);
    public string? Group => NameOf(_edit)?.GroupPath;
    public string? Title => NameOf(_edit)?.Title;

    public string? Item => _edit switch
    {
        CreateShare create => create.Item,
        RemoveItem remove => remove.Item,
        RemoveField removal => removal.Item,
        TagItem tag => tag.Item,
        RemoveAttachment attachment => attachment.Item,
        _ => null,
    };

    public string? Field => _edit switch { RemoveField removal => removal.Field, CreateShare create => create.Field, _ => null };
    public string? Username => _edit switch { AddItem add => add.Username, SetDetails details => details.Username, _ => null };
    public string? Url => _edit switch { AddItem add => add.Url, SetDetails details => details.Url, _ => null };
    public string? Notes => _edit switch { AddItem add => add.Notes, SetDetails details => details.Notes, _ => null };

    // A secret generated from a recipe goes as the recipe, so the holder generates it and no value crosses.
    public string? Value => SecretOf(_edit) is { Recipe: null, Text: { } text } ? text : null;

    public string? Attachment => _edit switch
    {
        AttachFile attach => attach.Attachment,
        RemoveAttachment remove => remove.Attachment,
        _ => null,
    };

    public int? Size => (_edit as AttachFile)?.Size;
    public string? Sha256 => (_edit as AttachFile)?.Sha256;

    public RecipeFrame? Generate => _edit is RotatePassword rotate
        ? new RecipeFrame(rotate.Recipe)
        : SecretOf(_edit)?.Recipe is { } recipe ? new RecipeFrame(recipe) : null;

    public IEnumerable<FieldFrame>? Fields => (_edit as SetFields)?.Fields.Select(write => new FieldFrame(write));

    public string? Project => _edit switch
    {
        EnvSetKey set => set.Project,
        EnvRemoveKey remove => remove.Project,
        EnvPullFile pull => pull.Project,
        TagItem tag => tag.Project,
        _ => null,
    };

    public string? Environment => _edit switch
    {
        EnvSetKey set => set.Environment,
        EnvRemoveKey remove => remove.Environment,
        EnvPullFile pull => pull.Environment,
        TagItem tag => tag.Environment,
        _ => null,
    };

    public string? Key => _edit switch
    {
        EnvSetKey set => set.Key,
        EnvRemoveKey remove => remove.Key,
        _ => null,
    };

    public string? Entry => _edit switch
    {
        EnvSetKey set => set.Entry,
        EnvRemoveKey remove => remove.Entry,
        EnvPullFile pull => pull.Entry,
        _ => null,
    };

    public string? Dotenv => (_edit as EnvPullFile)?.Text;
    public bool? Link => _edit is EnvPullFile { Link: true } ? true : null;
    public string? FromItem => (_edit as EnvPullFile)?.FromItem;
    public string? VariableType => (_edit as EnvSetKey)?.Type is { } type ? FieldTypes.Token(type) : null;

    // What a share link held goes whole, since the terminal opened it and spent its view; the holder adds it as a new item.
    public SharedFrame? Shared => _edit is AddSharedItem add ? new SharedFrame(add) : null;

    public string? Id => (_edit as RevokeShare)?.Id;

    public int? TtlSeconds => (_edit as CreateShare)?.TtlSeconds;
    public int? Views => (_edit as CreateShare)?.Views;
    public int? Seal => _edit is CreateShare create ? (int)create.Seal : null;

    // A passphrase the terminal typed goes to the holder that seals the link with it, and is never recorded.
    public string? Passphrase => (_edit as CreateShare)?.Passphrase;
    public string? Recipient => (_edit as CreateShare)?.Recipient;
    public bool? Receipt => _edit is CreateShare { Receipt: true } ? true : null;

    private static EntryName? NameOf(TerminalEdit edit) => edit switch
    {
        AddItem add => add.Name,
        SetPassword set => set.Name,
        SetFields fields => fields.Name,
        SetDetails details => details.Name,
        RotatePassword rotate => rotate.Name,
        AttachFile attach => attach.Name,
        _ => null,
    };

    private static NewSecret? SecretOf(TerminalEdit edit) => edit switch
    {
        AddItem add => add.Password,
        SetPassword set => set.Password,
        SetDetails details => details.Password,
        EnvSetKey env => env.Value,
        _ => null,
    };
}

/// <summary>A recipe on the wire, spelled as <see cref="SecretRecipeJson"/> spells it, which is also what reads it back.</summary>
internal sealed class RecipeFrame(SecretRecipe recipe)
{
    private bool IsCharacters => recipe.Kind == SecretRecipeKind.Characters;

    private bool IsWords => recipe.Kind == SecretRecipeKind.Words;

    public string Kind => SecretRecipeJson.KindOf(recipe);
    public int? Length => IsCharacters ? recipe.Characters.Length : null;
    public int? Alphabet => IsCharacters ? (int)recipe.Characters.Alphabet : null;
    public bool? NoLookalikes => IsCharacters ? recipe.Characters.ExcludeLookalikes : null;
    public string? Symbols => IsCharacters ? recipe.Characters.SymbolSet : null;
    public string? Exclude => IsCharacters && !string.IsNullOrEmpty(recipe.Characters.Excluded) ? recipe.Characters.Excluded : null;
    public int? MinDigits => IsCharacters && recipe.Characters.MinimumDigits > 0 ? recipe.Characters.MinimumDigits : null;
    public int? MinSymbols => IsCharacters && recipe.Characters.MinimumSymbols > 0 ? recipe.Characters.MinimumSymbols : null;
    public int? MaxRepeating => IsCharacters && recipe.Characters.MaximumRepeating > 0 ? recipe.Characters.MaximumRepeating : null;
    public int? MaxSequential => IsCharacters && recipe.Characters.MaximumSequential > 0 ? recipe.Characters.MaximumSequential : null;
    public int? Words => IsWords ? recipe.Words.WordCount : null;
    public string? Separator => IsWords ? new string(recipe.Words.Separator, 1) : null;
    public bool? Capitalize => IsWords && recipe.Words.Capitalize ? true : null;
    public bool? Number => IsWords && recipe.Words.AddNumber ? true : null;
}

/// <summary>One field a terminal sets: its name, its value, and for a new field the type it takes, marked when keypaste guessed it.</summary>
internal sealed class FieldFrame(FieldWrite write)
{
    public string Name => write.Name;
    public string Value => write.Value ?? string.Empty;
    public string? Type => write.Type is { } type ? FieldTypes.Token(type) : null;
    public bool? Guessed => write.Type is not null && write.TypeGuessed ? true : null;
}

internal sealed class EditReplyFrame(EditReply reply, bool withKeys)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.EditKind;
    public string Decision => reply.Decision == AuditDecision.Granted ? "granted" : "denied";
    public int Method => (int)reply.Method;
    public string Reason => reply.Reason;
    public bool Recorded => reply.Recorded;
    public string? Refusal => reply.Refusal is { } kind ? ApproverWire.RefusalWord(kind) : null;
    public EditDoneFrame? Done => reply.Done is { } done ? new EditDoneFrame(done, withKeys) : null;
}

internal sealed class ItemExistsRequestFrame(ItemExistsRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ItemExistsKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Group => request.Name.GroupPath;
    public string Title => request.Name.Title;
}

internal sealed class ItemExistsReplyFrame(ItemExistsReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ItemExistsKind;
    public bool? Exists => reply.Exists;
    public int Method => (int)reply.Method;
    public string Reason => reply.Reason;
    public bool Recorded => reply.Recorded;
    public string? Refusal => reply.Refusal is { } kind ? ApproverWire.RefusalWord(kind) : null;
}

internal sealed class EditDoneFrame(EditDone done, bool withKeys)
{
    public string Action => ApproverWire.ActionWord(done.Action);
    public int Outcome => (int)done.Outcome;
    public string Item => done.Item;
    public IReadOnlyList<string> Names => done.Names;
    public NameFrame? Entry => done.Entry is { } entry ? new NameFrame(entry) : null;
    public bool SharesPath => done.SharesPath;
    public bool CreatesHome => done.CreatesItem;
    public string? Project => done.Project;
    public long? Size => done.Size;
    public bool? HistoryDropped => done.HistoryDropped ? true : null;

    // The link and a generated passphrase go back to the terminal that asked; nothing else reads a reply.
    public string? Link => done.Handover?.Link;
    public string? Passphrase => done.Handover?.Passphrase;
    public string? Expires => done.Handover?.Expires.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    public string? Uuid => done.Handover?.Item;
    public string? RevokeToken => done.Handover?.RevokeToken;

    // Grouped by item, so a reply names each key once and stays near the size of the request that carried them.
    public IEnumerable<KeysFrame>? Keys => withKeys && done.Keys.Count > 0
        ? done.Keys.GroupBy(key => key.Entry).Select(group => new KeysFrame(group.Key, [.. group]))
        : null;
}

internal sealed class NameFrame(EntryName name)
{
    public string Group => name.GroupPath;
    public string Title => name.Title;
}

internal sealed class KeysFrame(EntryName entry, IReadOnlyList<EnvKeyWrite> keys)
{
    public string Group => entry.GroupPath;
    public string Title => entry.Title;
    public IEnumerable<string> New => keys.Where(key => key.Change == EnvWriteChange.New).Select(key => key.Key);
    public IEnumerable<string> Updated => keys.Where(key => key.Change == EnvWriteChange.Replaces).Select(key => key.Key);
    public IEnumerable<string> Unchanged => keys.Where(key => key.Change == EnvWriteChange.Unchanged).Select(key => key.Key);
}

internal sealed class BrowserPairRequestFrame(BrowserPairRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserPairKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string IdentificationKey => request.IdentificationKey;
}

internal sealed class BrowserCheckRequestFrame(BrowserCheckRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserCheckKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Pairing => request.Pairing;
    public string IdentificationKey => request.IdentificationKey;
    public string? ExtensionVersion => request.ExtensionVersion;
}

internal sealed class BrowserListRequestFrame(BrowserListRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserListKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Pairing => request.Pairing;
    public string IdentificationKey => request.IdentificationKey;
    public string Url => request.Url;
    public string? SubmitUrl => request.SubmitUrl;
    public string? TopUrl => request.TopUrl;

    // Written only when false, so a list that may ask is the frame it always was.
    public bool? AsksTrust => request.AsksTrust ? null : false;
}

internal sealed class BrowserReleaseRequestFrame(BrowserReleaseRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserReleaseKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Pairing => request.Pairing;
    public string IdentificationKey => request.IdentificationKey;
    public string Url => request.Url;
    public string? SubmitUrl => request.SubmitUrl;
    public string Uuid => request.Uuid;
    public string? TopUrl => request.TopUrl;
    public int Fill => (int)request.Fill;
    public bool Continued => request.Continued;
}

internal sealed class BrowserShowRequestFrame(BrowserShowRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserShowKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public int What => (int)request.What;
    public string VaultName => request.VaultName;
    public string Url => request.Url;

    // Written only when named, so every other request is the frame it always was.
    public string? Uuid => request.Uuid;
}

internal sealed class BrowserReplyFrame(BrowserReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserReplyKind;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public string? Pairing => reply.Pairing;

    // Written only when true, so every other answer is the frame it always was.
    public bool? CheckForUpdate => reply.CheckForUpdate ? true : null;
    public string? NeverSites => reply.NeverSites;
}

internal sealed class BrowserListReplyFrame(BrowserListReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserListKind;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public string Site => reply.Site;
    public string Warning => reply.Warning;
    public IReadOnlyList<string> LockedVaults => reply.LockedVaults;
    public IEnumerable<BrowserLoginNameRow> Names => reply.Names.Select(name => new BrowserLoginNameRow(name));
}

internal sealed class BrowserLoginNameRow(BrowserLoginName name)
{
    public string Uuid => name.Uuid;
    public string Title => name.Title;
    public string Username => name.Username;
    public string Vault => name.Vault;
    public bool? Code => name.HasCode ? true : null;
}

internal sealed class BrowserFillReplyFrame(BrowserFillReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserReleaseKind;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public IEnumerable<BrowserLoginRow> Logins => reply.Logins.Select(login => new BrowserLoginRow(login));
    public string ContinueSite => reply.ContinueSite;
    public int ContinueSeconds => reply.ContinueSeconds;
}

internal sealed class BrowserLoginRow(BrowserLogin login)
{
    public string Login => login.Login;
    public string Password => login.Password;
    public string Name => login.Name;
    public string Uuid => login.Uuid;
}

internal sealed class BrowserGenerateRequestFrame(BrowserGenerateRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserGenerateKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Pairing => request.Pairing;
    public string IdentificationKey => request.IdentificationKey;
    public string Url => request.Url;
    public string PasswordRules => request.PasswordRules;
    public int? MinLength => request.MinLength;
    public int? MaxLength => request.MaxLength;
    public string Pattern => request.Pattern;
    public string? Settings => request.Settings;
    public string? Used => request.Used;
}

internal sealed class BrowserGenerateReplyFrame(BrowserGenerateReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserGenerateKind;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public string Password => reply.Password;
    public string Generated => reply.Generated;
    public uint? Bits => reply.Bits;
    public string? Limits => reply.Limits;
}

internal sealed class BrowserSaveRequestFrame(BrowserSaveRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserSaveKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Pairing => request.Pairing;
    public string IdentificationKey => request.IdentificationKey;
    public string Url => request.Url;
    public string? SubmitUrl => request.SubmitUrl;
    public int Write => (int)request.Write;
    public string Username => request.Username;
    public string Password => request.Password;
    public string Uuid => request.Uuid;
    public string Folder => request.Folder;
    public string Generated => request.Generated;
    public string? Email => request.Email;
}

internal sealed class BrowserSaveReplyFrame(BrowserSaveReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserSaveKind;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public int Written => (int)reply.Written;
    public string Uuid => reply.Uuid;
}

internal sealed class BrowserCodeRequestFrame(BrowserCodeRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserCodeKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Pairing => request.Pairing;
    public string IdentificationKey => request.IdentificationKey;
    public string Url => request.Url;
    public string? SubmitUrl => request.SubmitUrl;
    public string Uuid => request.Uuid;
    public string? TopUrl => request.TopUrl;
    public bool Continued => request.Continued;
}

internal sealed class BrowserCodeReplyFrame(BrowserCodeReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserCodeKind;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public string Code => reply.Code;
    public string ContinueSite => reply.ContinueSite;
    public int ContinueSeconds => reply.ContinueSeconds;
}

internal sealed class BrowserHasCodeRequestFrame(BrowserHasCodeRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserHasCodeKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Pairing => request.Pairing;
    public string IdentificationKey => request.IdentificationKey;
    public string Url => request.Url;
}

internal sealed class BrowserHasCodeReplyFrame(BrowserHasCodeReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserHasCodeKind;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public bool? HasCode => reply.HasCode;
}

internal sealed class BrowserNeverSitesRequestFrame(BrowserNeverSitesRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserNeverSitesKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Pairing => request.Pairing;
    public string IdentificationKey => request.IdentificationKey;
    public string? Url => request.Add?.Address;
    public long? Added => request.Add?.Added.ToUnixTimeMilliseconds();
}

internal sealed class BrowserNeverSitesReplyFrame(BrowserNeverSitesReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.BrowserNeverSitesKind;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public string Fingerprint => reply.Fingerprint;
    public IReadOnlyList<string> Sites => reply.Sites;
}

internal sealed class SaveRequestFrame(SaveRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.SaveKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Item => request.Item;
    public string Field => request.Field;
    public string Project => request.Project;
    public string Environment => request.Environment;
    public string Key => request.Key;
    public string Reason => request.Reason;
    public IReadOnlyList<string> Exposure => request.Exposure;
    public string? Client => request.ClientName;
    public string? ClientVersion => request.ClientVersion;
    public string? ClientLabel => request.ClientLabel;
    public string? Value => request.Value;
}

internal sealed class SaveReplyFrame(SaveReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.SaveKind;
    public string Decision => reply.Decision == AuditDecision.Granted ? "granted" : "denied";
    public int Method => (int)reply.Method;
    public string Reason => reply.Reason;
    public bool Recorded => reply.Recorded;
    public string? Where => reply.Where;
    public string? Reference => reply.Reference;
    public string? Session => reply.Session;
}

internal sealed class ValueRequestFrame(ValueRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ValueKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Project => request.Project;
    public string Stage => request.Stage;
    public string Variable => request.Variable;
    public string VariableId => request.VariableId;
    public string Item => request.Item;
    public string Field => request.Field;
    public string Reason => request.Reason;
    public IReadOnlyList<string> Exposure => request.Exposure;
    public string? Client => request.ClientName;
    public string? ClientVersion => request.ClientVersion;
    public string? ClientLabel => request.ClientLabel;
    public bool AllowRun => request.AllowRun;
}

internal sealed class ValueReplyFrame(ValueReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ValueKind;
    public string Decision => reply.Decision == AuditDecision.Granted ? "granted" : "denied";
    public int Method => (int)reply.Method;
    public int Outcome => (int)reply.Outcome;
    public string Reason => reply.Reason;
    public bool Recorded => reply.Recorded;
    public string? Session => reply.Session;
    public string? Reference => reply.Reference;
    public string? Where => reply.Where;
    public string? Value => reply.Decision == AuditDecision.Granted && reply.Outcome == ValueOutcome.Released ? reply.Value : null;
}

internal sealed class ItemChangeRequestFrame(ItemChangeRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ItemChangeKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Entry => request.Entry;
    public string Change => request.Change;
    public string Expires => request.Expires;
    public string Reason => request.Reason;
    public IReadOnlyList<string> Exposure => request.Exposure;
    public string? Client => request.ClientName;
    public string? ClientVersion => request.ClientVersion;
    public string? ClientLabel => request.ClientLabel;
}

internal sealed class ItemChangeReplyFrame(ItemChangeReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ItemChangeKind;
    public string Decision => reply.Decision == AuditDecision.Granted ? "granted" : "denied";
    public int Method => (int)reply.Method;
    public string Reason => reply.Reason;
    public bool Recorded => reply.Recorded;
    public string? Item => reply.Item;
    public string? Session => reply.Session;
}

internal sealed class SharedFrame(AddSharedItem add)
{
    public string Title => add.Payload.Title;
    public string Created => add.Payload.Created.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    public string? By => add.SharedBy;
    public string? As => add.Title;
    public IEnumerable<SharedFieldFrame> Fields => add.Payload.Fields.Select(each => new SharedFieldFrame(each));
}

internal sealed class SharedFieldFrame(ShareField shared)
{
    public string Name => shared.Name;
    public string Value => shared.Value;
    public string Type => FieldTypes.Token(shared.Type);
}
