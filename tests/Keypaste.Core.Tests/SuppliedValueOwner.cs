using KeePassLib;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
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

    /// <param name="arrange">Changes the vault's file before it is opened, for what keypaste doesn't make itself, or null.</param>
    internal SuppliedValueOwner(Action<PwDatabase>? arrange = null)
    {
        Vault = ClaimedVault.Create(VaultPath, Master);
        Vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = "old-password" });
        Vault.Save();

        if (arrange is not null)
        {
            Vault.Dispose();
            ForeignEdit.InFile(VaultPath, Master, arrange);
            Vault = ClaimedVault.Open(VaultPath, Master);
        }

        Log = new OwnerLog(_directory);
        Gate = new ApprovalGate(Channel, Clock, ApprovalLimits.Default);
        Rules.Rules = TestRules.Open
            .Letting(FieldType.Secret);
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

    /// <summary>Run once, as a save is about to be written, for what happens after it was decided.</summary>
    internal Action? BeforeWrite { get; set; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Sends a request as claude-code unless another label is given, null for none, attached under this owner's live unlock.</summary>
    internal async Task<SaveReply> SaveAsync(SaveRequest request, string? label = "claude-code", string? connection = null)
    {
        connection ??= $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", label) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.SaveAsync(request with { ClientName = "Claude Code", ClientLabel = label, Vault = VaultPath, Session = attached.Session! }, connection, Token);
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

        var before = BeforeWrite;
        BeforeWrite = null;
        before?.Invoke();
        return OwnersWrite.To(Vault, apply);
    }
}
