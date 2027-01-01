using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>How a request ended while the settings that decide it were open.</summary>
internal enum RequestEnd
{
    /// <summary>It was given.</summary>
    WentThrough = 0,

    /// <summary>It was allowed after the agent's call had stopped waiting, so it is given when the agent asks again.</summary>
    GoesThroughWhenAskedAgain = 1,

    /// <summary>It was refused.</summary>
    Refused = 2,

    /// <summary>Nobody decided it in time.</summary>
    RanOut = 3,
}

/// <summary>
/// The request the person came to the settings from, over the page: who waits, for what and how much longer, then how it ended. It decides nothing:
/// whoever holds the request says when it ends, also when its time is up.
/// </summary>
internal sealed partial class RequestNoticeViewModel : ObservableObject, IDisposable
{
    private readonly DateTimeOffset _ends;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly string _agent;
    private readonly IReadOnlyList<Word> _for;
    private ITimer? _nextMinute;
    private RequestEnd? _end;

    /// <param name="question">The request, as the person is asked about it.</param>
    /// <param name="ends">When it stops waiting.</param>
    /// <param name="clock">Tells how long it still waits.</param>
    /// <param name="backToRequest">Shows its card again.</param>
    /// <param name="post">Runs a change on the UI thread.</param>
    internal RequestNoticeViewModel(AgentQuestion question, DateTimeOffset ends, TimeProvider clock, Action backToRequest, Action<Action> post)
    {
        (Question, _ends, _clock, _post) = (question, ends, clock, post);
        var ask = question.Ask;
        var words = AskWords.Of(ask);
        _agent = AskWords.AgentInSentence(ask);
        _for = ask.For == AskedFor.SwitchOn ? [new Word(Word.Join(words.Lines[0]).TrimEnd('.'))] : words.Lines is [var first, ..] ? Capitalized(first) : [];
        Title = UseText.Capitalized(WantsOf(ask, words.Question));
        Said = Sentences(Title, Waits);
        BackToRequestCommand = new RelayCommand(backToRequest);
    }

    /// <summary>Raised when the request is gone with nothing to tell: answered on its card, asked anew or withdrawn.</summary>
    internal event EventHandler? Withdrawn;

    /// <summary>The request, as the person is asked about it.</summary>
    internal AgentQuestion Question { get; }

    /// <summary>Who waits for what, or how it ended.</summary>
    [ObservableProperty]
    internal partial string Title { get; private set; }

    /// <summary>What for and how much longer, or what that means from now on.</summary>
    internal IReadOnlyList<Word> About => _end switch
    {
        RequestEnd.WentThrough => [new Word(UseText.LaterOnesGoThroughToo(Ends))],
        RequestEnd.GoesThroughWhenAskedAgain => [new Word(UseText.ItStoppedWaitingLaterOnesGoThroughToo(Ends))],
        RequestEnd.Refused => [new Word(Strings.NothingWasGivenLaterOnesRefused)],
        RequestEnd.RanOut => [new Word(Strings.NothingWasGivenForLaterOnes)],
        // Any one of its switches can be what it needs, so no row decides it together with another.
        _ when MarkedRows > 1 && Question.Ask.For != AskedFor.SwitchOn => [new Word($"{(MarkedRows == 2 ? Strings.BothMarkedRowsDecide : Strings.AllMarkedRowsDecide)} · {Waits}")],
        _ => _for.Count == 0 ? [new Word(Waits)] : [.. _for, new Word($" · {Waits}")],
    };

    /// <summary>What a screen reader is told once as it shows and once as it ends, and never as the minutes pass.</summary>
    [ObservableProperty]
    internal partial string Said { get; private set; }

    /// <summary>How many rows under it are marked as what decides it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(About))]
    internal partial int MarkedRows { get; set; }

    /// <summary>What Without asking comes to on the page under it.</summary>
    internal AllowTerms Allow { private get; set; } = AllowTerms.OfAllAgents;

    /// <summary>Whether it still waits, so there is a card to go back to.</summary>
    internal bool IsWaiting => _end is null;

    /// <summary>Whether it ended, so the notice can go.</summary>
    internal bool HasEnded => _end is not null;

    /// <summary>The icon of how it ended.</summary>
    internal string Icon => _end switch
    {
        RequestEnd.WentThrough => "check",
        RequestEnd.Refused => "x",
        _ => "clock",
    };

    /// <summary>Whether it was given.</summary>
    internal bool WentThrough => _end == RequestEnd.WentThrough;

    /// <summary>Whether it was refused.</summary>
    internal bool IsRefused => _end == RequestEnd.Refused;

    /// <summary>Whether it ended with neither.</summary>
    internal bool IsLeftOpen => _end is RequestEnd.GoesThroughWhenAskedAgain or RequestEnd.RanOut;

    /// <summary>Shows its card again.</summary>
    internal IRelayCommand BackToRequestCommand { get; }

    private string Ends => UseText.InsideSentence(Allow.LastsAtFirst);

    private string Waits => UseText.WaitsMore(MinutesLeft);

    // The last minute counts as one until whoever holds the request says it ran out.
    private long MinutesLeft => Math.Max(1, (long)Math.Ceiling((_ends - _clock.GetUtcNow()).TotalMinutes));

    /// <summary>Keeps its time up to date from now on.</summary>
    internal void Follow()
    {
        if (!IsWaiting)
        {
            return;
        }

        var untilNextMinute = _ends - _clock.GetUtcNow() - TimeSpan.FromMinutes(MinutesLeft - 1);
        _nextMinute?.Dispose();
        _nextMinute = MinutesLeft == 1 ? null : _clock.CreateTimer(_ => _post(OnMinute), null, untilNextMinute, Timeout.InfiniteTimeSpan);
        OnPropertyChanged(nameof(About));
    }

    /// <summary>What an answer in the settings comes to for this request and those after it, or null once it waits no more.</summary>
    /// <param name="answer">What is picked.</param>
    /// <param name="after">What the request then gets by the settings.</param>
    internal string? ComesTo(AccessRule answer, AccessRule after) => !IsWaiting ? null : answer switch
    {
        AccessRule.Block => after == AccessRule.Block ? Strings.ThisRequestIsRefusedLaterOnesToo : null,
        AccessRule.Allow => after == AccessRule.Allow && Question.CanGoThrough ? Strings.ThisRequestGoesThroughLaterOnesToo : Strings.ThisRequestKeepsWaitingOnesLikeItStillAsk,
        _ => Strings.ThisRequestKeepsWaitingLaterOnesAsk,
    };

    /// <summary>Goes, for a request with nothing to tell of how it ended.</summary>
    internal void Withdraw()
    {
        if (IsWaiting)
        {
            Withdrawn?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Says how it ended. The first end stays.</summary>
    /// <param name="end">How.</param>
    internal void End(RequestEnd end)
    {
        if (_end is not null)
        {
            return;
        }

        _end = end;
        Dispose();
        Title = end switch
        {
            RequestEnd.WentThrough => Strings.ThisRequestWentThrough,
            RequestEnd.GoesThroughWhenAskedAgain => UseText.GoesThroughWhenItAsksAgain(_agent),
            RequestEnd.Refused => Strings.ThisRequestWasRefused,
            _ => Strings.ThisRequestRanOut,
        };
        Said = Sentences(Title, About[0].Text);
        OnPropertyChanged(string.Empty);
    }

    public void Dispose()
    {
        _nextMinute?.Dispose();
        _nextMinute = null;
    }

    // A minute already on its way when the notice went or ended changes nothing.
    private void OnMinute()
    {
        if (_nextMinute is not null)
        {
            Follow();
        }
    }

    private string WantsOf(AgentAsk ask, string question) => ask switch
    {
        // Its card's title tells the person of the key, and not what the tool wants.
        { HiddenKeyExists: true } when (ask with { HiddenKeyExists = false, KeyHasValue = false }) is var wanted => WantsOf(wanted, AskWords.Of(wanted).Question),
        { For: AskedFor.Read, Keys.Count: 1 } => UseText.WantsToReadAValue(_agent),
        { For: AskedFor.Read } => UseText.WantsToReadValues(_agent, ask.Keys.Count),
        { For: AskedFor.SwitchOn } => UseText.WantsTo(_agent, AskWords.WhatSwitchesLet(ask)),
        { For: AskedFor.PickToRead } => UseText.WantsToReadAValue(_agent),
        { For: AskedFor.Pick } => UseText.WantsToUseAKey(_agent),
        { For: AskedFor.Command } when ask.Keys.Select(key => key.In ?? ask.In).DistinctBy(at => at?.ProjectId, StringComparer.Ordinal).ToList() is [{ } one, { } other] =>
            UseText.WantsKeysFromBoth(_agent, ShownName.Of(one.Project, AgentPageViewModel.LongestName), ShownName.Of(other.Project, AgentPageViewModel.LongestName)),
        _ => UseText.WantsTo(_agent, UseText.InsideSentence(question.TrimEnd('?'))),
    };

    private static IReadOnlyList<Word> Capitalized(IReadOnlyList<Word> line) =>
        line is [{ IsName: false } first, ..] ? [first with { Text = UseText.Capitalized(first.Text) }, .. line.Skip(1)] : line;

    private static string Sentences(string title, string about) => $"{title}. {about}";
}
