using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An owner of a real vault and log whose agent supplies values to save: the owner's own authority and saver, only the person faked,
/// and agent rules that allow every category, so a test can show a rule never saves a supplied value.
/// </summary>
internal sealed class SuppliedValueOwner : IDisposable
{
    internal const string Master = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-supplied-").FullName;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;

    internal SuppliedValueOwner()
    {
        Vault = ClaimedVault.Create(VaultPath, Master);
        Vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = "old-password" });
        Vault.Save();
        Log = new OwnerLog(_directory);
        Gate = new ApprovalGate(Channel, Clock, ApprovalLimits.Default);
        Rules.Rules = AgentRules.Defaults
            .Allowing(FieldCategory.Password, confirmed: true)
            .Allowing(FieldCategory.CustomField, confirmed: true)
            .Allowing(FieldCategory.ProjectVariable, confirmed: true);
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? Vault : null, Clock), new VaultEntryNameLister(() => Vault), Gate, Rules),
            () => Log.Log,
            clock: Clock,
            saver: new SessionSaver(Gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? Vault : null, Write, Clock, narrate: null));
    }

    internal ManualClock Clock { get; } = new();

    internal FakeChannel Channel { get; } = new();

    internal FakeAgentRules Rules { get; } = new();

    internal ApprovalGate Gate { get; }

    internal Vault Vault { get; }

    internal OwnerLog Log { get; }

    internal string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Sends a request as claude-code, attached under this owner's live unlock.</summary>
    internal async Task<SaveReply> SaveAsync(SaveRequest request)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", "claude-code") }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.SaveAsync(request with { ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = attached.Session! }, connection, Token);
    }

    /// <summary>Reads the vault as its file holds it.</summary>
    internal T Reopened<T>(Func<Vault, T> read)
    {
        using var reopened = ClaimedVault.Open(VaultPath, Master);
        return read(reopened);
    }

    public void Dispose()
    {
        Gate.Dispose();
        _lifetime.Dispose();
        Vault.Dispose();
        Log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private AgentSave Write(SessionLifetime asked, Func<Vault, bool> apply)
    {
        if (!ReferenceEquals(asked, _lifetime) || !_lifetime.IsLive)
        {
            return new AgentSave(AgentSaveOutcome.Locked, "the vault is locked");
        }

        if (!apply(Vault))
        {
            return AgentSave.Unchanged;
        }

        Vault.Save();
        return AgentSave.Saved;
    }
}
