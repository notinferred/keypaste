using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary><c>keypaste lock</c> takes a pipe the person's own account owns, and no other owner's, and asks for the lock alone over it.</summary>
[Trait("Level", "Integration")]
public sealed class PersonsPipeTests
{
    private const string _person = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string _administrators = "S-1-5-32-544";

    private readonly string _name = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(_person, true)]
    [InlineData("S-1-5-21-1111111111-2222222222-3333333333-1002", false)]
    [InlineData(_administrators, false)]
    [InlineData("S-1-5-18", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_persons_own_account_is_accepted(string? owner, bool accepted)
    {
        Assert.Equal(accepted, PersonsPipe.IsOwn(owner, _person));
        Assert.False(PersonsPipe.IsOwn(owner, person: null));
    }

    [Fact]
    public async Task A_pipe_the_person_owns_is_reached_for_a_lock_whatever_owner_this_process_gives_what_it_makes()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("only a Windows pipe has an owner apart from its maker's");
            return;
        }

        using var person = WindowsIdentity.GetCurrent();
        var sameOwner = person.Owner == person.User;

        // As both of the app's listeners do, more than one instance waits, so a refused connection leaves another to connect to.
        await using var first = Owned(person.User!);
        await using var second = Owned(person.User!);
        await using var third = Owned(person.User!);

        var (others, refused) = await ApproverClient.ConnectPipeAsync(_name, _wait, Token);
        await using var _ = others;
        Assert.Equal((sameOwner, !sameOwner), (others is not null, refused));

        var (pipe, outOfReach) = await ApproverClient.ConnectPipeAsync(_name, _wait, Token, orPersonsOwn: true);

        Assert.NotNull(pipe);
        Assert.False(outOfReach);
        await pipe.DisposeAsync();
    }

    [Fact]
    public async Task A_pipe_the_administrators_group_owns_is_never_taken_for_the_persons_own()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess)
        {
            Assert.Skip("only an administrator on Windows can give a pipe to the group");
            return;
        }

        await using var app = Owned(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        await using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(_wait, Token);

        Assert.Throws<UnauthorizedAccessException>(() =>
        {
            if (OperatingSystem.IsWindows())
            {
                PersonsPipe.Check(pipe);
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_attaches_and_asks_for_the_lock_and_nothing_else(bool attaches)
    {
        await using var app = new NamedPipeServerStream(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var asked = AnswerAsync();

        var (reached, attached, reply) = await ApproverClient.LockOnPersonsPipeAsync(_name, "/vaults/work.kdbx", _wait, Token);

        Assert.True(reached);
        Assert.Equal(attaches, attached?.Attached);
        Assert.Equal(attaches ? true : null, reply?.Locked);
        Assert.Equal(attaches ? ["attach", "lock"] : ["attach"], await asked);

        async Task<List<string>> AnswerAsync()
        {
            List<string> frames = [];
            await app.WaitForConnectionAsync(Token);
            using var framer = new MessageFramer(app, ownsStream: false);

            while (await framer.ReadAsync(Token) is { } frame)
            {
                if (ApproverProtocol.TryDecode(frame, out AttachRequest? _))
                {
                    frames.Add("attach");
                    await framer.WriteAsync(ApproverProtocol.Encode(attaches ? AttachReply.To("a-session") : AttachReply.Refused(AuditMethod.VaultLocked, "the vault is locked")), Token);
                }
                else
                {
                    frames.Add(ApproverProtocol.TryDecode(frame, out LockRequest? _) ? "lock" : "something else");
                    await framer.WriteAsync(ApproverProtocol.Encode(new LockReply(true, string.Empty)), Token);
                }
            }

            return frames;
        }
    }

    // As an app's pipe is made, with an owner of the test's choosing.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private NamedPipeServerStream Owned(SecurityIdentifier owner)
    {
        using var person = WindowsIdentity.GetCurrent();
        var rights = new PipeSecurity();
        rights.AddAccessRule(new PipeAccessRule(person.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        rights.SetOwner(owner);
        return NamedPipeServerStreamAcl.Create(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, rights);
    }
}
