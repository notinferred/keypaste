using System.Globalization;
using System.Windows.Input;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One question in a prompt window, answered once.</summary>
/// <remarks>
/// <para>
/// The answer is a latch. The first of Deny, an allow, closing the window and a withdrawal decides
/// it and nothing afterwards changes it, so a click that lands after a lock, a timeout or a hang-up
/// approves nothing.
/// </para>
/// <para>
/// An allow answers only while the prompt's window has focus, and the window takes a click on one only once it has had
/// focus a moment, so the click that brings it forward, or one on a window still appearing, only brings it forward. A
/// click on an allow in front answers at once. A key reaches an allow only once the prompt is armed as well, which is
/// <see cref="ArmingDelay"/> after it is shown, brought forward from Agents or given focus back: a keystroke typed for
/// another window lands on the prompt as it appears, and that keystroke is not an approval. A wait begun before the
/// latest of those arms nothing. Denying needs no focus and no
/// delay, but for a second on a card that takes the place of one that closed by itself, since that press was meant for the other.
/// </para>
/// <para>
/// Where a prompt offers a lasting answer, it is pressed under the same protections as one for this one time.
/// </para>
/// <para>
/// A claim card answers Return with its primary, Allow once, only once the prompt is armed, and Escape with Deny. A
/// destructive primary takes no Return.
/// </para>
/// </remarks>
internal abstract partial class PromptViewModel : ObservableObject
{
    /// <summary>How long the prompt is shown, and in focus, before a key can press an allow.</summary>
    internal static readonly TimeSpan ArmingDelay = TimeSpan.FromSeconds(1);

    private readonly TaskCompletionSource<ApprovalAnswer> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arming;
    private Func<bool>? _canDeny;

    protected PromptViewModel()
        : this(null)
    {
    }

    /// <summary>A prompt whose card names <paramref name="requester"/> on its requester line.</summary>
    /// <param name="requester">Who is asking, as Core read it, or null for a prompt with no requester line.</param>
    protected PromptViewModel(RequesterIdentity? requester)
    {
        Requester = requester;
        AllowOnceCommand = new RelayCommand(() => Allow(ApprovalAnswer.ApprovedOnce), () => CanAllow && !IsAnswered);
        DenyCommand = new RelayCommand(Deny, () => !IsAnswered);
        AlwaysAllowCommand = new RelayCommand(() => Allow(ApprovalAnswer.AlwaysAllowed), () => CanAllow && OffersAlways && !IsAnswered);
        PreviousCommand = new RelayCommand(() => StepLine?.Invoke(-1), () => HasPlace);
        NextCommand = new RelayCommand(() => StepLine?.Invoke(1), () => HasPlace);
        DismissCommand = new RelayCommand(() => Dismiss?.Invoke(), () => IsExpired);
    }

    /// <summary>Who is asking, as Core read it, or null for a prompt with no requester line.</summary>
    internal RequesterIdentity? Requester { get; }

    /// <summary>The agent the requester line names.</summary>
    internal string RequesterAgent => Requester?.Agent ?? string.Empty;

    /// <summary>
    /// The agent as the question and the card's sentences name it, cut to <see cref="AgentLength"/> characters: an agent names
    /// itself, so its name may not wrap a line and move the buttons (THREATS.md T-2). The requester line trims the whole name.
    /// </summary>
    internal string Agent => RequesterAgent.Length > AgentLength ? string.Concat(RequesterAgent.AsSpan(0, AgentLength - 1), "…") : RequesterAgent;

    /// <summary>The longest agent name a question or sentence on the card holds.</summary>
    internal const int AgentLength = 16;

    /// <summary>The app keypaste read the agent's name in, with its separator, or empty when it read none.</summary>
    internal string RequesterApp => Requester?.App is { } app ? $" \u00b7 {app}" : string.Empty;

    /// <summary>Whether a terminal command asks rather than an agent, as Core decided it, never as the requester names itself.</summary>
    internal virtual bool AsksFromTerminal => false;

    /// <summary>A terminal command's process id, with its separator, so the person can tell their own terminal's request; empty otherwise.</summary>
    internal string RequesterPid => AsksFromTerminal && Requester?.Pid is { } pid ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $" · pid {pid}") : string.Empty;

    /// <summary>What pointing at the requester line says: the name is the requester's own.</summary>
    internal virtual string RequesterExplained => "The name the agent gave itself; keypaste can't check it.";

    /// <summary>The program on the connection and its parent, for Details, or that it was not read.</summary>
    internal string Process => Requester?.Process ?? "not read";

    /// <summary>Return in the card's value field: presses Allow once when the prompt is armed and it can be pressed; anything else does nothing. Called on the UI thread.</summary>
    internal void ReturnInField()
    {
        if (IsArmed && AllowOnceCommand.CanExecute(null))
        {
            AllowOnceCommand.Execute(null);
        }
    }

    /// <summary>Escape: Deny, or Dismiss on an expired card. Called on the UI thread.</summary>
    internal virtual void Escape()
    {
        if (IsExpired)
        {
            DismissCommand.Execute(null);
        }
        else
        {
            DenyCommand.Execute(null);
        }
    }

    /// <summary>Whether <paramref name="command"/> allows, so that a key reaches it only once the prompt is armed.</summary>
    internal virtual bool IsAllow(ICommand? command) => command is not null && (command == AllowOnceCommand || command == AlwaysAllowCommand);

    /// <summary>Allows this request and keeps nothing.</summary>
    internal RelayCommand AllowOnceCommand { get; }

    internal RelayCommand DenyCommand { get; }

    /// <summary>Allows this request, and this agent always gets what it asks for from now on.</summary>
    internal RelayCommand AlwaysAllowCommand { get; }

    /// <summary>Whether the prompt offers Always allow.</summary>
    internal virtual bool OffersAlways => false;

    /// <summary>How long until the prompt denies by itself, in words, which the time bar is named by.</summary>
    [ObservableProperty]
    internal partial string DeniesIn { get; private set; } = string.Empty;

    /// <summary>The share of the time to answer still left, from 1 as the prompt opens to 0 as it denies, which the time bar draws.</summary>
    [ObservableProperty]
    internal partial double TimeLeft { get; private set; } = 1;

    private double _answerSeconds;

    /// <summary>Whether an allow waits only for the card to arm, so the card keeps its allows' look while they take nothing.</summary>
    internal bool IsArming => !IsArmed && CanAllow && !IsAnswered;

    /// <summary>The person's answer, or a denial for every way the prompt went away without one.</summary>
    internal Task<ApprovalAnswer> Answer => _answer.Task;

    internal bool IsAnswered => _answer.Task.IsCompleted;

    /// <summary>Whether the prompt's window has focus, without which no allow can be pressed or invoked; set by the window.</summary>
    [ObservableProperty]
    internal partial bool IsInFront { get; set; }

    partial void OnIsInFrontChanged(bool value) => Refresh();

    /// <summary>Whether the prompt has been up and in focus long enough for a key to press an allow.</summary>
    [ObservableProperty]
    internal partial bool IsArmed { get; private set; }

    partial void OnIsArmedChanged(bool value) => OnPropertyChanged(nameof(IsArming));

    /// <summary>Which wait to arm the prompt is current; <see cref="Disarm"/> begins another.</summary>
    internal int Arming => _arming;

    /// <summary>Lets a key press an allow now.</summary>
    internal void Arm() => Arm(_arming);

    /// <summary>Lets a key press an allow, unless the prompt was disarmed after the wait for <paramref name="arming"/> began. Called on the UI thread.</summary>
    /// <param name="arming">The <see cref="Arming"/> read when the wait began.</param>
    internal void Arm(int arming)
    {
        if (arming == _arming)
        {
            IsArmed = true;
        }
    }

    /// <summary>Whether what an allow would release is decided yet, as a picker's is only once an item is picked.</summary>
    protected virtual bool CanAllow => true;

    /// <summary>What the prompt asks, in the words of its heading, for a screen reader.</summary>
    protected abstract string Asks { get; }

    /// <summary>The vault the request is for, which the card names beside its item, or null; set before the prompt shows.</summary>
    internal string? Vault { get; set; }

    /// <summary>Which card of the waiting line this is, as <c>2 of 3</c>, or empty while it is the only one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlace))]
    internal partial string Place { get; private set; } = string.Empty;

    /// <summary>Whether other cards wait in the line, so the head says which this is and offers the arrows.</summary>
    internal bool HasPlace => Place.Length > 0;

    /// <summary>Says which card of the line this is. Called on the UI thread.</summary>
    /// <param name="place">Its place, from 1.</param>
    /// <param name="count">How many cards the line holds, this one included.</param>
    internal void InLine(int place, int count)
    {
        Place = count > 1 ? $"{UseText.Count(place)} of {UseText.Count(count)}" : string.Empty;
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Steps the line to another card: -1 for the one before, 1 for the one after; set by the screen showing it.</summary>
    internal Action<int>? StepLine { get; set; }

    /// <summary>Shows the card before this one in the line.</summary>
    internal RelayCommand PreviousCommand { get; }

    /// <summary>Shows the card after this one in the line.</summary>
    internal RelayCommand NextCommand { get; }

    /// <summary>Whether the card stays up once its request ended, saying so until the person dismisses it, rather than closing.</summary>
    internal virtual bool StaysOnceEnded => true;

    /// <summary>What an expired card says: the request ended and nothing was released.</summary>
    internal const string ExpiredText = "Expired, nothing was given.";

    /// <summary>Whether the request ended unanswered, its time run out or its asker gone, so the card says so and offers Dismiss.</summary>
    [ObservableProperty]
    internal partial bool IsExpired { get; private set; }

    /// <summary>The expired card's quiet line: when it was asked and how long it waited, as <c>Asked 09:40 · no answer in 45 s</c>.</summary>
    [ObservableProperty]
    internal partial string ExpiredDetail { get; private set; } = string.Empty;

    /// <summary>Says the request ended unanswered. Called on the UI thread, once the answer is decided.</summary>
    /// <param name="detail">When it was asked and how long it waited.</param>
    internal void Expire(string detail)
    {
        ExpiredDetail = detail;
        IsExpired = true;
        Refresh();
    }

    /// <summary>Takes an expired card off the line; set by the screen showing it.</summary>
    internal Action? Dismiss { get; set; }

    /// <summary>Takes the expired card away.</summary>
    internal RelayCommand DismissCommand { get; }

    /// <summary>What a screen reader is told once as the prompt opens: what it asks and how long is left, which never ticks.</summary>
    [ObservableProperty]
    internal partial string Opening { get; private set; } = string.Empty;

    private static string TimeLimit(int seconds) => seconds switch
    {
        >= 60 when seconds % 60 == 0 => UseText.Minutes(seconds / 60),
        _ => UseText.Seconds(seconds),
    };

    /// <summary>Lets no key press an allow until a wait begun now arms it. Called on the UI thread.</summary>
    internal void Disarm()
    {
        _arming++;
        IsArmed = false;
    }

    /// <summary>Shows how long is left to answer. Called on the UI thread.</summary>
    internal void Tick(TimeSpan remaining)
    {
        var seconds = remaining <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(remaining.TotalSeconds);

        if (Opening.Length == 0)
        {
            var limit = TimeLimit(seconds);
            var question = (Asks.EndsWith('?', StringComparison.Ordinal), Vault) switch
            {
                (true, { } vault) => $"{Asks} In {vault}. {TimeSaid(limit)}",
                (true, null) => $"{Asks} {TimeSaid(limit)}",
                (false, { } vault) => $"{Asks}, in {vault}. {TimeSaid(limit)}",
                _ => $"{Asks}. {TimeSaid(limit)}",
            };
            Opening = question + NobodyWaitsSpoken + (AnswerKeys is { } keys ? $" Press {keys} to answer from the keyboard." : string.Empty);
        }

        if (_answerSeconds == 0)
        {
            _answerSeconds = Math.Max(remaining.TotalSeconds, 1);
        }

        TimeLeft = Math.Clamp(remaining.TotalSeconds / _answerSeconds, 0, 1);
        DeniesIn = $"{AtTheEnd} in {string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}")}";
    }

    /// <summary>What a screen reader is told of the time there is, as the card opens.</summary>
    protected virtual string TimeSaid(string limit) => $"{limit} to answer.";

    /// <summary>What the card does by itself when its time runs out, which the time bar says before how long is left.</summary>
    protected virtual string AtTheEnd => "Denies";

    /// <summary>What a window closed or withdrawn without an answer comes to, and Deny: a no, unless the prompt tells the two apart.</summary>
    protected virtual ApprovalAnswer WithoutAnAnswer => ApprovalAnswer.Denied;

    /// <summary>The window closed with no answer. Called on the UI thread.</summary>
    internal void Closed() => Decide(WithoutAnAnswer);

    /// <summary>Nobody is waiting for the answer any more. Safe from any thread.</summary>
    internal void Withdraw() => _answer.TrySetResult(WithoutAnAnswer);

    /// <summary>Whether the prompt ends without the person, so its card closes under a press meant for it. Set before the card comes down.</summary>
    internal bool WasWithdrawn { get; set; }

    /// <summary>Lets no press deny for <see cref="ArmingDelay"/>, for a card shown where another closed by itself. Called on the UI thread.</summary>
    internal void TakePlaceOfAnother(TimeProvider clock)
    {
        var shown = clock.GetTimestamp();
        _canDeny = () => clock.GetElapsedTime(shown) >= ArmingDelay;
    }

    private void Deny()
    {
        if (_canDeny?.Invoke() != false)
        {
            Decide(WithoutAnAnswer);
        }
    }

    /// <summary>The prompt could not be put in front of anybody. Safe from any thread.</summary>
    internal void Fail() => _answer.TrySetResult(ApprovalAnswer.Failed);

    /// <summary>Whether the card has been the window in front long enough for an allow to answer, asked by every allow at that moment; set by its window.</summary>
    internal Func<bool>? IsFrontNow { get; set; }

    /// <summary>Whether the card leaves the keyboard elsewhere, set by its window, so one never given it arms for no key and a click answers by <see cref="IsFrontNow"/> alone.</summary>
    internal Func<bool>? LeavesKeyboard { get; set; }

    /// <summary>The keys that bring the card forward from another app, said once with it, or null while it takes the keyboard itself or there are none.</summary>
    internal string? AnswerKeys { get; set; }

    /// <summary>Brings the card in front, set by its window, for an allow pressed while it is not.</summary>
    internal Action? BringToFront { get; set; }

    /// <summary>
    /// Whether an allow pressed now may answer: only once the card has been in front a moment. Pressed sooner, as a screen reader's
    /// invoke is when its own focus move is what activated the card (THREATS.md T-11), it brings the card in front and answers nothing.
    /// </summary>
    protected bool InFrontToAllow()
    {
        if (IsFrontNow?.Invoke() ?? IsInFront)
        {
            return true;
        }

        BringToFront?.Invoke();
        return false;
    }

    private void Allow(ApprovalAnswer answer)
    {
        if (InFrontToAllow())
        {
            Decide(answer);
        }
    }

    /// <summary>Answers the prompt, unless something already has.</summary>
    /// <param name="answer">The answer.</param>
    protected void Decide(ApprovalAnswer answer)
    {
        if (_answer.TrySetResult(answer))
        {
            OnPropertyChanged(nameof(IsAnswered));
            Refresh();
        }
    }

    /// <summary>Asks every command again whether it can be pressed.</summary>
    protected void Refresh()
    {
        AllowOnceCommand.NotifyCanExecuteChanged();
        DenyCommand.NotifyCanExecuteChanged();
        AlwaysAllowCommand.NotifyCanExecuteChanged();
        DismissCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsArming));
        OnAllowsChanged();
    }

    /// <summary>Asks a prompt's own allow commands again, once arming or an answer changes what can be pressed.</summary>
    protected virtual void OnAllowsChanged()
    {
    }
}
