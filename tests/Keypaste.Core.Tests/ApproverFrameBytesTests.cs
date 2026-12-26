using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;
using Keypaste.Core.Web;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Every frame the approver bridge writes is byte for byte the string <c>tests/vectors/approver-frames.json</c> holds for it, and
/// every frame type <see cref="ApproverJsonContext"/> writes has a case there.
/// </summary>
/// <remarks>
/// Each case fills every member its frame can write, and a frame whose members depend on more than null, such as an env reply
/// that releases its set or refuses it, has a case for each shape. A change to a member's name, order, spelling or escaping fails
/// here until the vector changes with it, so a refactor that moves the protocol's constants or types proves it left the wire alone.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ApproverFrameBytesTests
{
    private const string _vault = "/vaults/personal.kdbx";
    private const string _session = "c2Vzc2lvbi0wMDAx";
    private const string _pairing = "cGFpcmluZy0wMDAx";
    private const string _identificationKey = "MQu2Pw2EUqX0XIK3ujeb1Gf9xf0LHcNSVW+uaR7kk1c=";

    private static readonly EntryName _github = new("Work/Cloud", "GitHub");
    private static readonly EntryName _api = new("Work/Projects", "api");
    private static readonly EntryName _shared = new("Work/Projects", "shared");
    private static readonly DateTimeOffset _created = new(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _expires = new(2026, 12, 2, 9, 30, 0, TimeSpan.Zero);

    // Bytes whose base64 holds '+' and '/', so the escaping of both is pinned.
    private static readonly byte[] _sealed = [0xFB, 0xEF, 0xFF, 0x3E, 0x00, 0x7F];

    /// <summary>Each case's name in the vectors, the frame type it writes, and how production writes it.</summary>
    private static readonly IReadOnlyList<FrameCase> _cases =
    [
        new("NamesRequestFrame", typeof(NamesRequestFrame), () => ApproverProtocol.Encode(
            new NamesRequest(["Work/**"]) { ClientLabel = "terminal-1", Vault = _vault, Session = _session })),
        new("NamesReplyFrame", typeof(NamesReplyFrame), () => ApproverProtocol.Encode(
            new NamesReply(true, [Listed()], string.Empty, true) { Session = _session, Recorded = true })),
        new("NamesReplyFrame.refused", typeof(NamesReplyFrame), () => ApproverProtocol.Encode(
            new NamesReply(false, [], "the vault is locked", false) { Session = _session, Refusal = AuditMethod.VaultLocked, Recorded = true })),

        new("FindRequestFrame", typeof(FindRequestFrame), () => ApproverProtocol.Encode(
            new FindRequest(["Work/**"], "github", "github.com", ItemKind.Login, "Work/Cloud/GitHub")
            {
                ClientLabel = "terminal-1",
                Vault = _vault,
                Session = _session,
                Project = "api",
            })),
        new("FindReplyFrame", typeof(FindReplyFrame), () => ApproverProtocol.Encode(
            new FindReply(true, [Found()], string.Empty, true) { Projects = [new AccessProject("api", ["dev", "prod"], 2)], Session = _session, Recorded = true })),
        new("FindReplyFrame.refused", typeof(FindReplyFrame), () => ApproverProtocol.Encode(
            new FindReply(false, [], "the vault is locked", false) { Session = _session, Refusal = AuditMethod.VaultLocked, Recorded = true })),

        new("AttachRequestFrame", typeof(AttachRequestFrame), () => ApproverProtocol.Encode(
            new AttachRequest(_vault) { Client = new AttachClient("claude-code", "1.0.40", "terminal-1") { Folder = "/home/dev/api" }, Exposure = ["Work/**"] })),
        new("AttachRequestFrame.browser", typeof(AttachRequestFrame), () => ApproverProtocol.Encode(
            new AttachRequest(_vault) { Browser = "browser@keypaste.com" })),
        new("AttachReplyFrame", typeof(AttachReplyFrame), () => ApproverProtocol.Encode(
            AttachReply.To(_session) with
            {
                OwnerVersion = "1.2.0",
                DatabaseHash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",
                BrowserFeatures = ["fill", "continued", "frames", "version"],
                Edits = ["add", "set"],
            })),
        new("AttachReplyFrame.refused", typeof(AttachReplyFrame), () => ApproverProtocol.Encode(
            AttachReply.Refused(AuditMethod.VaultLocked, "the vault is locked"))),

        new("CredentialRequestFrame", typeof(CredentialRequestFrame), () => ApproverProtocol.Encode(new CredentialRequest
        {
            Entry = "Work/Cloud/GitHub",
            Field = "Password",
            Attachment = "id_ed25519.pub",
            Reason = "push the release branch",
            Exposure = ["Work/**"],
            ClientName = "claude-code",
            ClientVersion = "1.0.40",
            ClientLabel = "terminal-1",
            Vault = _vault,
            Session = _session,
        })),
        new("CredentialReplyFrame", typeof(CredentialReplyFrame), () => ApproverProtocol.Encode(new CredentialReply
        {
            Decision = AuditDecision.Granted,
            Method = AuditMethod.Prompt,
            Reason = "approved",
            Entry = "Work/Cloud/GitHub",
            CodeSeconds = 30,
            Value = "fake-password-1",
            Session = _session,
            Recorded = true,
        })),
        new("CredentialReplyFrame.denied", typeof(CredentialReplyFrame), () => ApproverProtocol.Encode(new CredentialReply
        {
            Decision = AuditDecision.Denied,
            Method = AuditMethod.Cancelled,
            Reason = "the person declined",
            Session = _session,
        })),

        new("SetRequestFrame", typeof(SetRequestFrame), () => ApproverProtocol.Encode(new SetRequest
        {
            Items = [new SetItem("Work/Cloud/GitHub", "UserName"), new SetItem("Work/Cloud/GitHub", "Password")],
            Reason = "sign in",
            Exposure = ["Work/**"],
            ClientName = "claude-code",
            ClientVersion = "1.0.40",
            ClientLabel = "terminal-1",
            Vault = _vault,
            Session = _session,
        })),
        new("SetReplyFrame", typeof(SetReplyFrame), () => ApproverProtocol.Encode(new SetReply
        {
            Decision = AuditDecision.Granted,
            Method = AuditMethod.Prompt,
            Reason = "approved",
            Fields =
            [
                new SetField { Entry = "Work/Cloud/GitHub", Field = "UserName", Value = "octocat" },
                new SetField { Entry = "Work/Cloud/GitHub", Field = "TOTP", Value = "123456", CodeSeconds = 30 },
            ],
            Session = _session,
            Recorded = true,
        })),

        new("EnvRequestFrame", typeof(EnvRequestFrame), () => ApproverProtocol.Encode(
            new EnvRequest("api", ["npm", "test"], "/home/dev/api")
            {
                Vault = _vault,
                Session = _session,
                Profile = "dev",
                Keys = ["API_KEY", "DATABASE_URL"],
                Ids = ["k1", null],
                FileLines = ["API_KEY=", "DATABASE_URL="],
                Launch = "npm test",
                Folder = "/home/dev/api",
                SealedFile = _sealed,
            })),
        new("EnvReplyFrame.released", typeof(EnvReplyFrame), () => ApproverProtocol.Encode(
            new EnvReply(
                EnvResolved.Released("api", [new EnvVariable("DATABASE_URL", "postgres://dev:fake@localhost/api")], "dev")
                    .WithWarnings([new EnvReferenceWarning("API_KEY", "{REF:P@T:api}", "names a title two items share", "{REF:P@I:0123456789ABCDEF0123456789ABCDEF}")]),
                string.Empty))),
        new("EnvReplyFrame.refused", typeof(EnvReplyFrame), () => ApproverProtocol.Encode(
            new EnvReply(EnvResolved.Refused("api", EnvOutcome.Unusable, [new EnvProblem("API_KEY", "is empty")], "dev"), "'api/dev' cannot be used: API_KEY is empty")
            {
                Refusal = AuditMethod.Failed,
            })),

        new("AttachedFrame.lock", typeof(AttachedFrame), () => ApproverProtocol.Encode(new LockRequest { Vault = _vault, Session = _session })),
        new("AttachedFrame.browserLock", typeof(AttachedFrame), () => ApproverProtocol.Encode(new BrowserLockRequest { Vault = _vault, Session = _session })),
        new("LockReplyFrame", typeof(LockReplyFrame), () => ApproverProtocol.Encode(new LockReply(true, "locked"))),

        new("RulesChangeRequestFrame", typeof(RulesChangeRequestFrame), () => ApproverProtocol.Encode(
            new RulesChangeRequest("claude-code", RulesChangeKind.Set) { Target = "ask/github", Vault = _vault, Session = _session })),
        new("RulesChangeReplyFrame", typeof(RulesChangeReplyFrame), () => ApproverProtocol.Encode(
            new RulesChangeReply(true, "changed") { Recorded = true })),
        new("RulesChangeReplyFrame.refused", typeof(RulesChangeReplyFrame), () => ApproverProtocol.Encode(
            new RulesChangeReply(false, "the request belongs to no unlock of the vault") { Recorded = true, Refusal = AuditMethod.NoSession })),

        new("SaveRequestFrame", typeof(SaveRequestFrame), () => ApproverProtocol.Encode(new SaveRequest
        {
            Item = "Work/Cloud/GitHub",
            Field = "Token",
            Project = "api",
            Environment = "dev",
            Key = "GITHUB_TOKEN",
            Reason = "keep the new token",
            Exposure = ["Work/**"],
            ClientName = "claude-code",
            ClientVersion = "1.0.40",
            ClientLabel = "terminal-1",
            Vault = _vault,
            Session = _session,
            Value = "ghp_fake0000",
        })),
        new("SaveReplyFrame", typeof(SaveReplyFrame), () => ApproverProtocol.Encode(
            new SaveReply(AuditDecision.Granted, AuditMethod.Prompt, "saved")
            {
                Recorded = true,
                Where = "api/dev",
                Reference = "{REF:P@I:0123456789ABCDEF0123456789ABCDEF}",
                Session = _session,
            })),

        new("ValueRequestFrame", typeof(ValueRequestFrame), () => ApproverProtocol.Encode(new ValueRequest
        {
            Project = "api",
            Stage = "dev",
            Variable = "API_KEY",
            VariableId = "k1",
            Item = "Work/Projects/api",
            Field = "API_KEY",
            Reason = "run the tests",
            Exposure = ["Work/**"],
            ClientName = "claude-code",
            ClientVersion = "1.0.40",
            ClientLabel = "terminal-1",
            AllowRun = true,
            Vault = _vault,
            Session = _session,
        })),
        new("ValueReplyFrame.released", typeof(ValueReplyFrame), () => ApproverProtocol.Encode(
            new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "approved")
            {
                Outcome = ValueOutcome.Released,
                Recorded = true,
                Session = _session,
                Reference = "{REF:P@I:0123456789ABCDEF0123456789ABCDEF}",
                Where = "api/dev",
                Value = "sk_test_fake",
            })),
        new("ValueReplyFrame.denied", typeof(ValueReplyFrame), () => ApproverProtocol.Encode(
            new ValueReply(AuditDecision.Denied, AuditMethod.Cancelled, "the person declined") { Recorded = true, Session = _session, Value = "never-written" })),

        new("ItemChangeRequestFrame", typeof(ItemChangeRequestFrame), () => ApproverProtocol.Encode(new ItemChangeRequest
        {
            Entry = "Work/Cloud/GitHub",
            Change = "expires",
            Expires = "2027-01-31",
            Reason = "the token expires then",
            Exposure = ["Work/**"],
            ClientName = "claude-code",
            ClientVersion = "1.0.40",
            ClientLabel = "terminal-1",
            Vault = _vault,
            Session = _session,
        })),
        new("ItemChangeReplyFrame", typeof(ItemChangeReplyFrame), () => ApproverProtocol.Encode(
            new ItemChangeReply(AuditDecision.Granted, AuditMethod.Prompt, "changed") { Recorded = true, Item = "Work/Cloud/GitHub", Session = _session })),

        new("RunRequestFrame", typeof(RunRequestFrame), () => ApproverProtocol.Encode(new RunRequest
        {
            Program = "npm",
            Command = ["npm", "test"],
            Directory = "/home/dev/api",
            Project = "api",
            Profile = "dev",
            Keys = ["API_KEY"],
            References = [new RunReference("DB_PASSWORD", "{REF:P@T:db}")],
            Reason = "run the tests",
            Exposure = ["Work/**"],
            ClientName = "claude-code",
            ClientVersion = "1.0.40",
            ClientLabel = "terminal-1",
            Vault = _vault,
            Session = _session,
        })),
        new("RunReplyFrame.released", typeof(RunReplyFrame), () => ApproverProtocol.Encode(
            new RunReply(
                EnvResolved.Released("api", [new EnvVariable("API_KEY", "sk_test_fake")], "dev", fills: [new EnvVariable("CONFIG", "key=sk_test_fake")]),
                AuditMethod.Prompt,
                "approved")
            {
                Entries = ["Work/Projects/api"],
                Session = _session,
                Recorded = true,
            })),
        new("RunReplyFrame.refused", typeof(RunReplyFrame), () => ApproverProtocol.Encode(
            new RunReply(EnvResolved.Refused("api", EnvOutcome.Unusable, [new EnvProblem("API_KEY", "is empty")], "dev"), AuditMethod.Failed, "'api/dev' cannot be used")
            {
                Session = _session,
                Recorded = true,
            })),

        new("WithdrawFrame", typeof(WithdrawFrame), ApproverProtocol.EncodeWithdrawal),
        new("WaitingFrame", typeof(WaitingFrame), () => ApproverProtocol.EncodeWaiting(2)),

        new("EditRequestFrame.add", typeof(EditRequestFrame), () => Edit(new AddItem(
            _github,
            "octocat",
            "https://github.com",
            "2FA on",
            NewSecret.Generated(SecretRecipe.For(new PassphraseRecipe { WordCount = 6, Separator = '-', Capitalize = true, AddNumber = true }))))),
        new("EditRequestFrame.set", typeof(EditRequestFrame), () => Edit(new SetPassword(_github, NewSecret.Of("fake-password-2")))),
        new("EditRequestFrame.set-fields", typeof(EditRequestFrame), () => Edit(new SetFields(
            _github,
            [
                new FieldWrite("Recovery code", "1234-5678", Type: FieldType.Note),
                new FieldWrite("Region", "us-east-1", Type: FieldType.Text, TypeGuessed: true),
                new FieldWrite("Owner", null),
            ]))),
        new("EditRequestFrame.set-details", typeof(EditRequestFrame), () => Edit(new SetDetails(
            _github,
            "octocat",
            "https://github.com/login",
            "rotated yearly",
            NewSecret.Generated(SecretRecipe.For(new PasswordRecipe
            {
                Length = 24,
                Alphabet = PasswordAlphabet.Default,
                ExcludeLookalikes = true,
                SymbolSet = "!@#",
                Excluded = "0O",
                MinimumDigits = 2,
                MinimumSymbols = 1,
                MaximumRepeating = 2,
                MaximumSequential = 3,
            }))))),
        new("EditRequestFrame.rm", typeof(EditRequestFrame), () => Edit(new RemoveItem("Work/Cloud/GitHub"))),
        new("EditRequestFrame.rotate", typeof(EditRequestFrame), () => Edit(new RotatePassword(
            _github,
            SecretRecipe.For(new PasswordRecipe { Length = 20, Alphabet = PasswordAlphabet.Lowercase | PasswordAlphabet.Digits })))),
        new("EditRequestFrame.field-rm", typeof(EditRequestFrame), () => Edit(new RemoveField("Work/Cloud/GitHub", "Recovery code"))),
        new("EditRequestFrame.env-set", typeof(EditRequestFrame), () => ApproverProtocol.Encode(
            new EditRequest(new EnvSetKey("api", "dev", "API_KEY", "Work/Projects/api", NewSecret.Of("sk_test_fake")))
            {
                Vault = _vault,
                Session = _session,
                Folder = "/home/dev/api",
                SealedFile = _sealed,
            })),
        new("EditRequestFrame.env-rm", typeof(EditRequestFrame), () => Edit(new EnvRemoveKey("api", "dev", "API_KEY", "Work/Projects/api"))),
        new("EditRequestFrame.env-pull", typeof(EditRequestFrame), () => Edit(new EnvPullFile("api", "dev", "Work/Projects/api", "API_KEY=sk_test_fake\n"))),
        new("EditRequestFrame.env-tag", typeof(EditRequestFrame), () => Edit(new TagItem("api", "dev", "Work/Cloud/GitHub", Tagging: true))),
        new("EditRequestFrame.env-untag", typeof(EditRequestFrame), () => Edit(new TagItem("api", "dev", "Work/Cloud/GitHub", Tagging: false))),
        new("EditRequestFrame.attach", typeof(EditRequestFrame), () => Edit(new AttachFile(
            _github,
            "id_ed25519.pub",
            96,
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"))),
        new("EditRequestFrame.attachment-rm", typeof(EditRequestFrame), () => Edit(new RemoveAttachment("Work/Cloud/GitHub", "id_ed25519.pub"))),
        new("EditRequestFrame.share-add", typeof(EditRequestFrame), () => Edit(new AddSharedItem(
            "GitHub (shared)",
            new SharePayload("GitHub", [new ShareField("Password", "fake-password-3", FieldType.Secret), new ShareField("UserName", "octocat", FieldType.Text)], _created),
            "alice@example.com"))),
        new("EditRequestFrame.share-revoke", typeof(EditRequestFrame), () => Edit(new RevokeShare("q7Yd2kLm"))),
        new("EditRequestFrame.share-expired", typeof(EditRequestFrame), () => Edit(new ForgetExpiredShares())),
        new("EditRequestFrame.share-create", typeof(EditRequestFrame), () => Edit(
            new CreateShare("Work/Cloud/GitHub", "Password", 3600, 1, ShareSeal.Typed, "fake typed passphrase", "bob@example.com") { Receipt = true })),

        new("EditReplyFrame.withKeys", typeof(EditReplyFrame), () => ApproverProtocol.Encode(EnvSetReply())),
        new("EditReplyFrame.withoutKeys", typeof(EditReplyFrame), () => JsonSerializer.SerializeToUtf8Bytes(
            new EditReplyFrame(EnvSetReply(), withKeys: false),
            ApproverJsonContext.Default.EditReplyFrame)),
        new("EditReplyFrame.attach", typeof(EditReplyFrame), () => ApproverProtocol.Encode(
            new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "attached")
            {
                Recorded = true,
                Done = new EditDone(EditAction.Attach, EditOutcome.AttachmentReplaced, "Work/Cloud/GitHub")
                {
                    Names = ["id_ed25519.pub"],
                    Entry = _github,
                    Size = 96,
                    HistoryDropped = true,
                },
            })),
        new("EditReplyFrame.share", typeof(EditReplyFrame), () => ApproverProtocol.Encode(
            new EditReply(AuditDecision.Granted, AuditMethod.ShareCreated, "shared")
            {
                Recorded = true,
                Done = new EditDone(EditAction.CreateShare, EditOutcome.ShareCreated, "Work/Cloud/GitHub")
                {
                    Handover = new ShareHandover("https://share.keypaste.com/s/q7Yd2kLm#fake-key", "fake generated passphrase", _expires, "0123456789ABCDEF0123456789ABCDEF")
                    {
                        RevokeToken = "fake-revoke-token",
                    },
                },
            })),
        new("EditReplyFrame.refused", typeof(EditReplyFrame), () => ApproverProtocol.Encode(
            new EditReply(AuditDecision.Denied, AuditMethod.InvalidRequest, "the item already exists") { Recorded = true, Refusal = EditRefusalKind.Conflict })),

        new("ItemExistsRequestFrame", typeof(ItemExistsRequestFrame), () => ApproverProtocol.Encode(
            new ItemExistsRequest(_github) { Vault = _vault, Session = _session })),
        new("ItemExistsReplyFrame", typeof(ItemExistsReplyFrame), () => ApproverProtocol.Encode(
            new ItemExistsReply(true, AuditMethod.Automatic, string.Empty) { Recorded = true })),
        new("ItemExistsReplyFrame.refused", typeof(ItemExistsReplyFrame), () => ApproverProtocol.Encode(
            new ItemExistsReply(null, AuditMethod.InvalidRequest, "the item's group is not spelled as the vault stores it") { Recorded = true, Refusal = EditRefusalKind.Invalid })),

        new("BrowserPairRequestFrame", typeof(BrowserPairRequestFrame), () => ApproverProtocol.Encode(
            new BrowserPairRequest(_identificationKey) { Vault = _vault, Session = _session })),
        new("BrowserCheckRequestFrame", typeof(BrowserCheckRequestFrame), () => ApproverProtocol.Encode(
            new BrowserCheckRequest(_pairing, _identificationKey) { ExtensionVersion = "1.2.0", Vault = _vault, Session = _session })),
        new("BrowserListRequestFrame", typeof(BrowserListRequestFrame), () => ApproverProtocol.Encode(
            new BrowserListRequest(_pairing, _identificationKey, "https://github.com/login")
            {
                SubmitUrl = "https://github.com/session",
                TopUrl = "https://github.com/",
                AsksTrust = false,
                Vault = _vault,
                Session = _session,
            })),
        new("BrowserListRequestFrame.asksTrust", typeof(BrowserListRequestFrame), () => ApproverProtocol.Encode(
            new BrowserListRequest(_pairing, _identificationKey, "https://github.com/login") { Vault = _vault, Session = _session })),
        new("BrowserReleaseRequestFrame", typeof(BrowserReleaseRequestFrame), () => ApproverProtocol.Encode(
            new BrowserReleaseRequest(_pairing, _identificationKey, "https://github.com/login", "0123456789ABCDEF0123456789ABCDEF")
            {
                SubmitUrl = "https://github.com/session",
                TopUrl = "https://github.com/",
                Fill = BrowserFill.Password,
                Continued = true,
                Vault = _vault,
                Session = _session,
            })),
        new("BrowserShowRequestFrame", typeof(BrowserShowRequestFrame), () => ApproverProtocol.Encode(
            new BrowserShowRequest(BrowserShow.NewLogin) { VaultName = "personal", Url = "https://github.com/login", Vault = _vault, Session = _session })),
        new("BrowserShowRequestFrame.login", typeof(BrowserShowRequestFrame), () => ApproverProtocol.Encode(
            new BrowserShowRequest(BrowserShow.Login) { Url = "https://github.com/login", Uuid = "0123456789ABCDEF0123456789ABCDEF", Vault = _vault, Session = _session })),
        new("BrowserReplyFrame", typeof(BrowserReplyFrame), () => ApproverProtocol.Encode(
            new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = _pairing, CheckForUpdate = true })),
        new("BrowserListReplyFrame", typeof(BrowserListReplyFrame), () => ApproverProtocol.Encode(
            new BrowserListReply(BrowserOutcome.Done, string.Empty)
            {
                Site = "github.com",
                Names = [new BrowserLoginName("0123456789ABCDEF0123456789ABCDEF", "GitHub", "octocat") { Vault = "personal" }],
                LockedVaults = ["work"],
                Warning = "this page is not the item's site",
            })),
        new("BrowserListReplyFrame.code", typeof(BrowserListReplyFrame), () => ApproverProtocol.Encode(
            new BrowserListReply(BrowserOutcome.Done, string.Empty)
            {
                Site = "github.com",
                Names = [new BrowserLoginName("0123456789ABCDEF0123456789ABCDEF", "GitHub", "octocat") { Vault = "personal", HasCode = true }],
            })),
        new("BrowserFillReplyFrame", typeof(BrowserFillReplyFrame), () => ApproverProtocol.Encode(
            new BrowserFillReply(BrowserOutcome.Done, string.Empty)
            {
                Logins = [new BrowserLogin("octocat", "fake-password-4", "GitHub", "0123456789ABCDEF0123456789ABCDEF")],
                ContinueSite = "github.com",
                ContinueSeconds = 120,
            })),
        new("BrowserGenerateRequestFrame", typeof(BrowserGenerateRequestFrame), () => ApproverProtocol.Encode(
            new BrowserGenerateRequest(_pairing, _identificationKey, "https://github.com/signup")
            {
                PasswordRules = "minlength: 15; required: digit;",
                MinLength = 15,
                MaxLength = 64,
                Pattern = "[A-Za-z0-9]+",
                Vault = _vault,
                Session = _session,
            })),
        new("BrowserGenerateReplyFrame", typeof(BrowserGenerateReplyFrame), () => ApproverProtocol.Encode(
            new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = "fake-generated-5", Generated = "g-0001" })),
        new("BrowserSaveRequestFrame", typeof(BrowserSaveRequestFrame), () => ApproverProtocol.Encode(
            new BrowserSaveRequest(_pairing, _identificationKey, "https://github.com/signup", BrowserWrite.Update)
            {
                SubmitUrl = "https://github.com/session",
                Username = "octocat",
                Password = "fake-password-6",
                Uuid = "0123456789ABCDEF0123456789ABCDEF",
                Folder = "Work/Cloud",
                Generated = "g-0001",
                Vault = _vault,
                Session = _session,
            })),
        new("BrowserSaveRequestFrame.automatic", typeof(BrowserSaveRequestFrame), () => ApproverProtocol.Encode(
            new BrowserSaveRequest(_pairing, _identificationKey, "https://github.com/signup", BrowserWrite.Automatic)
            {
                Username = "octocat",
                Password = "fake-password-6",
                Vault = _vault,
                Session = _session,
            })),
        new("BrowserSaveRequestFrame.email", typeof(BrowserSaveRequestFrame), () => ApproverProtocol.Encode(
            new BrowserSaveRequest(_pairing, _identificationKey, "https://github.com/signup", BrowserWrite.Save)
            {
                Username = "octocat",
                Email = "octocat@mail.example",
                Password = "fake-password-6",
                Vault = _vault,
                Session = _session,
            })),
        new("BrowserSaveReplyFrame", typeof(BrowserSaveReplyFrame), () => ApproverProtocol.Encode(
            new BrowserSaveReply(BrowserOutcome.Done, string.Empty) { Written = BrowserWritten.Updated, Uuid = "0123456789ABCDEF0123456789ABCDEF" })),
        new("BrowserCodeRequestFrame", typeof(BrowserCodeRequestFrame), () => ApproverProtocol.Encode(
            new BrowserCodeRequest(_pairing, _identificationKey, "https://github.com/sessions/two-factor", "0123456789ABCDEF0123456789ABCDEF")
            {
                SubmitUrl = "https://github.com/sessions/two-factor",
                TopUrl = "https://github.com/",
                Continued = true,
                Vault = _vault,
                Session = _session,
            })),
        new("BrowserCodeReplyFrame", typeof(BrowserCodeReplyFrame), () => ApproverProtocol.Encode(
            new BrowserCodeReply(BrowserOutcome.Done, string.Empty) { Code = "123456", ContinueSite = "github.com", ContinueSeconds = 120 })),
        new("BrowserHasCodeRequestFrame", typeof(BrowserHasCodeRequestFrame), () => ApproverProtocol.Encode(
            new BrowserHasCodeRequest(_pairing, _identificationKey, "https://github.com/sessions/two-factor") { Vault = _vault, Session = _session })),
        new("BrowserHasCodeReplyFrame", typeof(BrowserHasCodeReplyFrame), () => ApproverProtocol.Encode(
            new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty) { HasCode = false })),
        new("BrowserHasCodeReplyFrame.cannot-say", typeof(BrowserHasCodeReplyFrame), () => ApproverProtocol.Encode(
            new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty))),

        new("BrowserReplyFrame.never_sites", typeof(BrowserReplyFrame), () => ApproverProtocol.Encode(
            new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = _pairing, NeverSites = "0123456789abcdef" })),
        new("BrowserNeverSitesRequestFrame", typeof(BrowserNeverSitesRequestFrame), () => ApproverProtocol.Encode(
            new BrowserNeverSitesRequest(_pairing, _identificationKey) { Vault = _vault, Session = _session })),
        new("BrowserNeverSitesRequestFrame.add", typeof(BrowserNeverSitesRequestFrame), () => ApproverProtocol.Encode(
            new BrowserNeverSitesRequest(_pairing, _identificationKey)
            {
                Add = new NeverSiteChoice("https://app.netlify.com", DateTimeOffset.FromUnixTimeMilliseconds(1796302800123)),
                Vault = _vault,
                Session = _session,
            })),
        new("BrowserNeverSitesReplyFrame", typeof(BrowserNeverSitesReplyFrame), () => ApproverProtocol.Encode(
            new BrowserNeverSitesReply(BrowserOutcome.Done, string.Empty) { Fingerprint = "0123456789abcdef", Sites = ["netlify.com", "ycombinator.com"] })),

        new("ShellRequestFrame.load", typeof(ShellRequestFrame), () => ApproverProtocol.Encode(ShellLoad())),
        new("ShellRequestFrame.alive", typeof(ShellRequestFrame), () => ApproverProtocol.EncodeAlive(ShellLoad())),
        new("ShellAliveReplyFrame", typeof(ShellAliveReplyFrame), () => ApproverProtocol.Encode(new ShellAliveReply(true, string.Empty))),

        new("AttachmentPartRequestFrame", typeof(AttachmentPartRequestFrame), () => ApproverProtocol.Encode(
            new AttachmentPartRequest(96, 48, _sealed) { Vault = _vault, Session = _session })),
        new("AttachmentPartReplyFrame", typeof(AttachmentPartReplyFrame), () => ApproverProtocol.Encode(
            new AttachmentPartReply(false, 48, "the part does not follow the last one") { Refusal = EditRefusalKind.Invalid })),

        new("ShareReceivedRequestFrame", typeof(ShareReceivedRequestFrame), () => ApproverProtocol.Encode(
            new ShareReceivedRequest("q7Yd2kLm") { Vault = _vault, Session = _session })),
        new("ShareReceivedReplyFrame", typeof(ShareReceivedReplyFrame), () => ApproverProtocol.Encode(new ShareReceivedReply(true))),
    ];

    public static TheoryData<string> CaseNames => new(_cases.Select(frame => frame.Name));

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Each_frame_is_written_byte_for_byte_as_its_vector(string name)
    {
        var vectors = Vectors();
        Assert.True(vectors.TryGetValue(name, out var expected), $"tests/vectors/approver-frames.json has no case '{name}'");

        var written = Encoding.UTF8.GetString(_cases.Single(frame => string.Equals(frame.Name, name, StringComparison.Ordinal)).Encode());

        Assert.Equal(expected, written);
    }

    [Fact]
    public void Every_frame_type_the_context_writes_has_a_case_and_every_case_names_one()
    {
        var written = ContextFrameTypes();
        var pinned = _cases.Select(frame => frame.Frame).ToHashSet();

        Assert.Empty(written.Where(type => !pinned.Contains(type)).Select(type => type.Name));
        Assert.Empty(_cases.Where(frame => !written.Contains(frame.Frame)).Select(frame => $"{frame.Name}: {frame.Frame.Name}"));
    }

    [Fact]
    public void The_vectors_hold_exactly_the_cases_this_class_writes()
    {
        var names = _cases.Select(frame => frame.Name).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(names.Order(StringComparer.Ordinal), Vectors().Keys.Order(StringComparer.Ordinal));
    }

    private static byte[] Edit(TerminalEdit edit) => ApproverProtocol.Encode(new EditRequest(edit) { Vault = _vault, Session = _session });

    // A typed one-time code lists as its type with its current code as what it gives, so every listing field shape is pinned.
    private static ListedEntry Listed() =>
        new(_github, ["password", "username", "GITHUB_2FA"], ["deploy"]) { Types = new Dictionary<string, FieldType>(StringComparer.Ordinal) { ["GITHUB_2FA"] = FieldType.OneTimeCode } };

    private static FoundAccess Found()
    {
        Assert.True(WebOrigin.TryReadItem("https://github.com", out var origin));

        var entry = new IndexedEntry(Listed(), ItemKind.Login, origin, "octocat");
        var link = new AccessLink(new EntryName("Work/Cloud", "GitHub token"), "github.com", ["api"]) { SameAccount = true, References = true, ReferencedBy = true };

        return new FoundAccess(entry, [link]);
    }

    private static EditReply EnvSetReply() =>
        new(AuditDecision.Granted, AuditMethod.Prompt, "written")
        {
            Recorded = true,
            Done = new EditDone(EditAction.EnvSet, EditOutcome.KeySet, "Work/Projects/api")
            {
                Names = ["API_KEY", "DATABASE_URL", "REGION"],
                Keys =
                [
                    new EnvKeyWrite("API_KEY", EnvWriteChange.New, _api, "API_KEY"),
                    new EnvKeyWrite("DATABASE_URL", EnvWriteChange.Replaces, _api, "DATABASE_URL"),
                    new EnvKeyWrite("REGION", EnvWriteChange.Unchanged, _shared, "REGION"),
                ],
                Entry = _api,
                SharesPath = true,
                CreatesItem = true,
                Project = "api",
            },
        };

    private static ShellLoadRequest ShellLoad() =>
        new("api", "dev", "/home/dev/api", ShellKind.Zsh, 4242)
        {
            Vault = _vault,
            Session = _session,
            ShellStart = 1764581400,
            FileLines = ["API_KEY="],
            Folder = "/home/dev/api",
            SealedFile = _sealed,
        };

    private static HashSet<Type> ContextFrameTypes() =>
    [
        .. typeof(ApproverJsonContext).GetCustomAttributesData()
            .Where(attribute => attribute.AttributeType == typeof(JsonSerializableAttribute))
            .Select(attribute => (Type)attribute.ConstructorArguments[0].Value!),
    ];

    private static Dictionary<string, string> Vectors()
    {
        var path = Path.Combine(VendoredWordList.RepoRoot(), "tests", "vectors", "approver-frames.json");
        using var vector = JsonDocument.Parse(File.ReadAllText(path));

        return vector.RootElement.GetProperty("cases").EnumerateArray()
            .ToDictionary(sample => sample.GetProperty("name").GetString()!, sample => sample.GetProperty("frame").GetString()!, StringComparer.Ordinal);
    }

    private sealed record FrameCase(string Name, Type Frame, Func<byte[]> Encode);
}
