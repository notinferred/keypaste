#if WINDOWS
using System.Runtime.InteropServices;
using Polly;
using Polly.Retry;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;
#endif

namespace Keypaste.Desktop.Session;

#if WINDOWS
/// <summary>
/// Windows Hello through WinRT's <c>KeyCredentialManager</c>, as KeePassXC 2.8's quick unlock reaches it: one key of
/// keypaste's own, made on first use, signs a challenge once the person has shown Windows Hello it is them.
/// The signature is the challenge's key, so making a key and answering for one are the same signing.
/// </summary>
/// <remarks>
/// <para>
/// The key never leaves Windows, which keeps it in the TPM where there is one, and it signs with RSA PKCS #1 v1.5,
/// so one challenge always gives one signature.
/// </para>
/// <para>
/// <b>The prompt is brought forward.</b> Windows can open it behind the app's window, so after asking keypaste looks
/// for its window every half second, four times, and puts it in front, as KeePassXC's <c>queueSecurityPromptFocus</c> does.
/// </para>
/// </remarks>
internal sealed class WindowsHello(Action<Exception, string>? unexpected) : IQuickUnlockKeys
{
    /// <summary>The name of keypaste's one key, which <see cref="WindowsHelloKey"/> deletes when keypaste is removed.</summary>
    internal const string KeyName = "keypaste";

    private const string _promptWindowClass = "Credential Dialog Xaml Host";
    private const int _promptChecks = 4;

    private static readonly TimeSpan _promptCheck = TimeSpan.FromMilliseconds(500);

    private static readonly ResiliencePipeline _findingPrompt = new ResiliencePipelineBuilder()
        .AddRetry(new RetryStrategyOptions
        {
            ShouldHandle = args => ValueTask.FromResult(args.Outcome is { Exception: null, Result: nint and 0 }),
            MaxRetryAttempts = _promptChecks,
            Delay = _promptCheck,
        })
        .Build();

    public string Name => "Windows Hello";

    // Any failure to reach WinRT, such as a Windows edition without it, is Windows Hello that is not there.
    public bool IsAvailable()
    {
        try
        {
            return KeyCredentialManager.IsSupportedAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return false;
        }
    }

    public KeyOutcome Make(byte[] challenge, out byte[]? key) => Sign(challenge, out key);

    public KeyOutcome Answer(byte[] challenge, out byte[]? key) => Sign(challenge, out key);

    // Windows Hello keeps nothing per challenge; its one key stays for the next copy.
    public void Forget(byte[] challenge)
    {
    }

    private KeyOutcome Sign(byte[] challenge, out byte[]? signature)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        signature = null;

        BringPromptForward();

        try
        {
            if (OpenOrCreate(out var refused) is not { } credential)
            {
                return refused;
            }

            var signed = credential.RequestSignAsync(CryptographicBuffer.CreateFromByteArray(challenge)).AsTask().GetAwaiter().GetResult();

            if (signed.Status != KeyCredentialStatus.Success)
            {
                return Outcome(signed.Status);
            }

            CryptographicBuffer.CopyToByteArray(signed.Result, out signature);
            return KeyOutcome.Released;
        }
        catch (Exception ex)
        {
            unexpected?.Invoke(ex, CrashReporting.WindowsHelloSite);
            return KeyOutcome.Failed;
        }
    }

    /// <summary>Opens keypaste's key, or makes it when there is none, which asks the person too.</summary>
    private static KeyCredential? OpenOrCreate(out KeyOutcome refused)
    {
        refused = KeyOutcome.Failed;
        var opened = KeyCredentialManager.OpenAsync(KeyName).AsTask().GetAwaiter().GetResult();

        if (opened.Status == KeyCredentialStatus.NotFound)
        {
            opened = KeyCredentialManager.RequestCreateAsync(KeyName, KeyCredentialCreationOption.FailIfExists).AsTask().GetAwaiter().GetResult();

            if (opened.Status == KeyCredentialStatus.CredentialAlreadyExists)
            {
                opened = KeyCredentialManager.OpenAsync(KeyName).AsTask().GetAwaiter().GetResult();
            }
        }

        if (opened.Status != KeyCredentialStatus.Success)
        {
            refused = Outcome(opened.Status);
            return null;
        }

        return opened.Credential;
    }

    private static KeyOutcome Outcome(KeyCredentialStatus status) => status switch
    {
        KeyCredentialStatus.Success => KeyOutcome.Released,
        KeyCredentialStatus.UserCanceled or KeyCredentialStatus.UserPrefersPassword => KeyOutcome.Cancelled,
        KeyCredentialStatus.NotFound => KeyOutcome.Unavailable,
        _ => KeyOutcome.Failed,
    };

    private static void BringPromptForward() => _ = Task.Run(async () =>
    {
        var prompt = await _findingPrompt.ExecuteAsync(static _ => ValueTask.FromResult(FindWindow(_promptWindowClass, null))).ConfigureAwait(false);

        if (prompt != 0)
        {
            _ = SetForegroundWindow(prompt);
        }
    });

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint FindWindow(string className, string? windowName);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
#endif
