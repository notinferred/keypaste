using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One choice a setting offers on an agent's settings; the one that holds is raised.</summary>
/// <param name="setting">What it sets: <c>run</c>.</param>
/// <param name="word">Its word as <c>keypaste agents set</c> spells it.</param>
/// <remarks>Kept for the settings' life and changed in place, so a choice rebuilds no segment and the keyboard stays on the one chosen.</remarks>
internal sealed partial class SettingChoice(string setting, string word) : ObservableObject
{
    internal string Setting => setting;

    internal string Word => word;

    /// <summary>What the segment says.</summary>
    [ObservableProperty]
    internal partial string Words { get; set; } = string.Empty;

    /// <summary>Whether it holds now.</summary>
    [ObservableProperty]
    internal partial bool IsChosen { get; set; }
}

/// <summary>One entry of a When it asks menu, the one that holds checked; kept for the menu's life, since a menu shows the entries it first opened with.</summary>
internal sealed partial class RuleChoice : ObservableObject
{
    /// <param name="kind">The type it sets, or null for every type at once.</param>
    /// <param name="rule">The agent's own rule, or null for the default Every agent sets.</param>
    internal RuleChoice(RuledType? kind, AccessRule? rule)
    {
        Kind = kind;
        Rule = rule;
    }

    internal RuledType? Kind { get; }

    internal AccessRule? Rule { get; }

    /// <summary>What the menu says.</summary>
    [ObservableProperty]
    internal partial string Words { get; set; } = string.Empty;

    /// <summary>Whether it holds now.</summary>
    [ObservableProperty]
    internal partial bool IsChosen { get; set; }
}

/// <summary>One type's menu under Per type…, kept across reads so the keyboard stays on its button.</summary>
internal sealed partial class KindRule : ObservableObject
{
    internal KindRule(RuledType category, string name)
    {
        Category = category;
        Name = name;
        Choices = [new(category, null), new(category, AccessRule.Ask), new(category, AccessRule.Allow), new(category, AccessRule.Block)];
    }

    internal RuledType Category { get; }

    /// <summary>The type as its row names it.</summary>
    internal string Name { get; }

    /// <summary>The default, marked, then Ask every time, Allow without asking and Block.</summary>
    internal IReadOnlyList<RuleChoice> Choices { get; }

    /// <summary>What its button says: the entry that holds.</summary>
    [ObservableProperty]
    internal partial string Held { get; set; } = string.Empty;
}

/// <summary>An answer keypaste remembers for this agent, as its row says it, with what Remove forgets.</summary>
/// <param name="Text">What the row says, every name in it scrubbed.</param>
/// <param name="Forget">The rules without it, or null for an answer held in memory until the vault locks.</param>
/// <param name="UntilLocked">The answer held in memory until the vault locks, which Remove ends without changing a rule; null for a kept one.</param>
internal sealed record RememberedRow(string Text, Func<AgentRules, AgentRules>? Forget, Keypaste.Core.Approval.UntilLockedAnswer? UntilLocked = null);

/// <summary>
/// One agent's rules in its detail on Agents: one menu for what it gets when it asks, with each kind's own menu under
/// Per type…, whether it may ask to run commands, its own or as Every agent says, and the answers a person told keypaste to remember for it, each with Remove.
/// </summary>
/// <remarks>
/// <para>
/// Kept in this computer's <c>agents.toml</c>, sealed with the vault's key by the authority that answers agents. Each menu
/// shows exactly what is kept: a kind following the default, or the agent's own Ask, Allow or Block, even one that matches
/// the default today. Reading changes nothing; only a choice does, and only for what it names.
/// </para>
/// <para>
/// A change that releases a kind without asking which was not released so before takes the person's confirmation first:
/// Allow, and the default where the default is Allow. The one menu offers no Allow, since giving every kind away unasked is
/// rare and each kind's Allow is confirmed alone. Ask, Block, run and Remove are made at once, as they release nothing unasked.
/// </para>
/// </remarks>
internal sealed partial class AgentSettingsViewModel : ObservableObject, IDisposable
{
    private const string _run = "run";

    // The run choice that follows Every agent's switch rather than one of its own.
    private const string _every = "every";

    private readonly Session.AppAuthority _authority;
    private readonly Action? _changed;
    private IReadOnlyList<SettingChoice> _runChoices = [];
    private IReadOnlyList<KindRule> _kinds = [];
    private IReadOnlyList<RememberedRow> _remembered = [];
    private Pending? _confirming;
    private bool _varies;

    /// <param name="authority">The authority that answers agents, which reads and seals the rules.</param>
    /// <param name="agent">The agent's name.</param>
    /// <param name="title">What its sentences call it: its tool's name, else its own.</param>
    /// <param name="changed">Called after each change, so the screen around the panel reads again.</param>
    internal AgentSettingsViewModel(Session.AppAuthority authority, string agent, string? title = null, Action? changed = null)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(agent);

        _authority = authority;
        _changed = changed;
        Agent = agent;
        Shown = EntryNameSanitizer.Sanitize(title ?? agent, AgentNames.MaximumLength).Text;
        AsksLabel = UseText.WhenAsks(Shown);
        ChooseCommand = new RelayCommand<SettingChoice>(choice => Choose(choice!), choice => choice is not null && HasRules);
        ChooseRuleCommand = new RelayCommand<RuleChoice>(choice => Choose(choice!), choice => choice is not null && HasRules);
        ConfirmAllowCommand = new RelayCommand(ConfirmAllow);
        CancelAllowCommand = new RelayCommand(() => Confirming = null);
        RemoveCommand = new RelayCommand<RememberedRow>(row => Remove(row!), row => row is not null && HasRules);

        Read();
    }

    /// <summary>The agent's name.</summary>
    internal string Agent { get; }

    /// <summary>What the sentences call it.</summary>
    internal string Shown { get; }

    /// <summary>The When it asks row's label, naming the agent.</summary>
    internal string AsksLabel { get; }

    /// <summary>Run's two choices.</summary>
    internal IReadOnlyList<SettingChoice> RunChoices
    {
        get => _runChoices;
        private set => SetProperty(ref _runChoices, value);
    }

    /// <summary>The When it asks menu: the default, marked, Ask every time and Block, the one that holds checked.</summary>
    internal IReadOnlyList<RuleChoice> AskChoices { get; } = [new(null, null), new(null, AccessRule.Ask), new(null, AccessRule.Block)];

    /// <summary>What the When it asks button says: the entry that holds, every type's own Allow, or Varies by type.</summary>
    [ObservableProperty]
    internal partial string AsksHeld { get; private set; } = "—";

    /// <summary>Each ruled type's own menu, in the order Settings lists them.</summary>
    internal IReadOnlyList<KindRule> Kinds
    {
        get => _kinds;
        private set => SetProperty(ref _kinds, value);
    }

    /// <summary>Whether the types differ, so the one menu says Varies by type and Per type… holds what is set.</summary>
    internal bool VariesByKind
    {
        get => _varies;
        private set => SetProperty(ref _varies, value);
    }

    /// <summary>Whether Per type… is open: closed at first, and opened whenever the rules are read with types that differ.</summary>
    [ObservableProperty]
    internal partial bool PerKindOpen { get; set; }

    /// <summary>The answers remembered for this agent, in the order they were given.</summary>
    internal IReadOnlyList<RememberedRow> Remembered
    {
        get => _remembered;
        private set
        {
            if (SetProperty(ref _remembered, value))
            {
                OnPropertyChanged(nameof(HasRemembered));
                OnPropertyChanged(nameof(RememberedCount));
            }
        }
    }

    internal bool HasRemembered => Remembered.Count > 0;

    /// <summary>How many answers are remembered, as the Always allows row says it.</summary>
    internal string RememberedCount => Remembered.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Whether it may ask to run commands, in a word.</summary>
    [ObservableProperty]
    internal partial string RunSummary { get; private set; } = "—";

    /// <summary>Which summary row's Change… is open: <c>run</c>, <c>answers</c>, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangesRun), nameof(ChangesAnswers))]
    internal partial string? Changing { get; private set; }

    internal bool ChangesRun => Changing == _run;

    internal bool ChangesAnswers => Changing == "answers";

    /// <summary>Opens one summary row's choices, or closes them when they are open.</summary>
    [RelayCommand]
    private void Expand(string what)
    {
        Confirming = null;
        Changing = Changing == what ? null : what;
    }

    /// <summary>Closes the open choices.</summary>
    [RelayCommand]
    private void Done()
    {
        Confirming = null;
        Changing = null;
    }

    /// <summary>Why the rules cannot be read, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(HasRules))]
    internal partial string Problem { get; private set; } = string.Empty;

    internal bool HasProblem => Problem.Length > 0;

    /// <summary>What became of the last change, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    internal partial string Message { get; private set; } = string.Empty;

    internal bool HasMessage => Message.Length > 0;

    private Pending? Confirming
    {
        get => _confirming;
        set
        {
            if (SetProperty(ref _confirming, value))
            {
                OnPropertyChanged(nameof(IsConfirming));
                OnPropertyChanged(nameof(ConfirmText));
                OnPropertyChanged(nameof(ConfirmAction));
                OnPropertyChanged(nameof(Form));
            }
        }
    }

    /// <summary>The waiting change as DESIGN's Confirmation form draws it, or null.</summary>
    internal LooseningForm? Form => Confirming is { } waiting
        ? new LooseningForm(waiting.Title, waiting.Text, waiting.Facts, waiting.Action, Strings.EachReleaseIsRecordedInTheLogAndYouCanSetAskAgainHere, ConfirmAllowCommand, CancelAllowCommand)
        : null;

    /// <summary>Whether a change that releases a type unasked waits on the person's confirmation.</summary>
    internal bool IsConfirming => Confirming is not null;

    /// <summary>What the person confirms the agent will then receive.</summary>
    internal string ConfirmText => Confirming?.Text ?? string.Empty;

    /// <summary>The confirming button's words, naming its result.</summary>
    internal string ConfirmAction => Confirming?.Action ?? string.Empty;

    internal IRelayCommand<SettingChoice> ChooseCommand { get; }

    /// <summary>Puts one entry of a When it asks menu to the rules; the entry that holds changes nothing.</summary>
    internal IRelayCommand<RuleChoice> ChooseRuleCommand { get; }

    internal IRelayCommand ConfirmAllowCommand { get; }

    internal IRelayCommand CancelAllowCommand { get; }

    internal IRelayCommand<RememberedRow> RemoveCommand { get; }

    /// <summary>Whether the rules were read, so their menus can change them.</summary>
    internal bool HasRules => !HasProblem;

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    /// <summary>Reads the rules again, after a change made elsewhere.</summary>
    internal void Refresh() => Read();

    private void Read()
    {
        if (!_authority.TryRules(out var rules, out _))
        {
            Problem = "These settings can't be read while the vault is locked or its agent rules can't be read. Correct that, then open them again.";
            RunChoices = [];
            Kinds = [];
            AsksHeld = "—";
            Remembered = [];
            RunSummary = "—";
            Changing = null;
            Notify();
            return;
        }

        Problem = string.Empty;
        var own = rules.RunFor(Agent);
        if (RunChoices.Count == 0)
        {
            RunChoices = [new SettingChoice(_run, _every), new SettingChoice(_run, "off"), new SettingChoice(_run, "on")];
        }

        // Changed in place, so a refresh rebuilds no segment and the keyboard stays where it was.
        RunChoices[0].Words = UseText.Default(rules.EveryAgentRuns ? Strings.On : Strings.Off);
        RunChoices[0].IsChosen = own is null;
        RunChoices[1].Words = Strings.Off;
        RunChoices[1].IsChosen = own == false;
        RunChoices[2].Words = Strings.On;
        RunChoices[2].IsChosen = own == true;
        RunSummary = rules.Runs(Agent) ? Strings.On : Strings.Off;

        ShowAsks(rules);

        Remembered =
        [
            .. rules.AnswersOf(Agent).Select(answer => new RememberedRow(
                $"{(answer.Rule == AccessRule.Allow ? "Always allowed" : "Always blocked")}: {Item(answer.Item)}, {Field(answer.Field)}",
                held => held.Forgetting(answer))),
            .. rules.PicksOf(Agent).Select(pick => new RememberedRow(
                $"Always picked: {Item(pick.Item)}, {Field(pick.Field)}, when it asks for {DisplayTextSanitizer.Sanitize(pick.Name).Text}",
                held => held.Forgetting(pick))),
            .. _authority.UntilLockedOf(Agent).Select(held => new RememberedRow(
                held.Name is { } name
                    ? $"Picked until the vault locks: {Item(held.Item)}, {Field(held.Field)}, when it asks for {DisplayTextSanitizer.Sanitize(name).Text}"
                    : $"Allowed until the vault locks: {Item(held.Item)}, {Field(held.Field)}",
                null,
                held)),
        ];

        if (ChangesAnswers && !HasRemembered)
        {
            Changing = null;
        }

        Notify();
    }

    /// <summary>Shows what is kept for each type in its own menu, and in the one menu what they share.</summary>
    private void ShowAsks(AgentRules rules)
    {
        var held = RuledType.All.Select(category => (Category: category, Default: rules.ForTarget(category).Rule, Own: rules.RuleFor(category, Agent))).ToList();

        if (Kinds.Count != held.Count)
        {
            Kinds = [.. held.Select(kind => new KindRule(kind.Category, Capitalized(kind.Category.Shown)))];
        }

        foreach (var (kind, row) in held.Zip(Kinds))
        {
            foreach (var choice in row.Choices)
            {
                choice.Words = choice.Rule is { } rule ? Words(rule) : Marked(kind.Default);
                choice.IsChosen = choice.Rule == kind.Own;
            }

            row.Held = row.Choices.Single(choice => choice.IsChosen).Words;
        }

        // The one menu offers no Allow; every type's own Allow, like types that differ, shows only on its button.
        var owns = held.Select(kind => kind.Own).Distinct().ToList();
        var defaults = held.Select(kind => kind.Default).Distinct().ToList();

        foreach (var choice in AskChoices)
        {
            choice.Words = choice.Rule is { } rule ? Words(rule) : defaults.Count == 1 ? Marked(defaults[0]) : Strings.EachTypesDefault;
            choice.IsChosen = owns.Count == 1 && owns[0] == choice.Rule;
        }

        AsksHeld = AskChoices.FirstOrDefault(choice => choice.IsChosen)?.Words ?? (owns is [{ } every] ? Words(every) : Strings.VariesByType);
        VariesByKind = owns.Count > 1;

        if (VariesByKind)
        {
            PerKindOpen = true;
        }
    }

    private static string Marked(AccessRule every) => UseText.Default(Words(every));

    private static string Words(AccessRule rule) => rule switch
    {
        AccessRule.Allow => Strings.AllowWithoutAsking,
        AccessRule.Block => Strings.Block,
        _ => Strings.AskEveryTime,
    };

    private void Notify()
    {
        ChooseCommand.NotifyCanExecuteChanged();
        ChooseRuleCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
    }

    private string Item(string item) => _authority.ItemShown(item) ?? "an item no longer in this vault";

    private static string Field(string field) => field.StartsWith(CredentialFields.Attachment + ":", StringComparison.Ordinal)
        ? $"attachment {EntryNameSanitizer.Sanitize(field[(CredentialFields.Attachment.Length + 1)..]).Text}"
        : EntryNameSanitizer.Sanitize(field).Text;

    private static string Capitalized(string shown) => char.ToUpperInvariant(shown[0]) + shown[1..];

    private void Choose(SettingChoice choice)
    {
        if (!choice.IsChosen)
        {
            bool? run = choice.Word == _every ? null : choice.Word == "on";
            Change(
                rules => rules.WithRun(Agent, run),
                run switch
                {
                    true => "Run is on. Each run is still asked.",
                    false => "Run is off.",
                    null => $"{Shown} follows Every agent's run.",
                });
        }
        else
        {
            Read();
            _changed?.Invoke();
        }
    }

    /// <summary>Puts an entry to the rules as they are now, not as the menu that offered it read them.</summary>
    private void Choose(RuleChoice choice)
    {
        if (!HasRules || !_authority.TryRules(out var rules, out _))
        {
            return;
        }

        IReadOnlyList<RuledType> kinds = choice.Kind is { } kind ? [kind] : RuledType.All;

        if (kinds.All(category => rules.RuleFor(category, Agent) == choice.Rule))
        {
            Confirming = null;
        }
        else if (choice.Kind is { } one)
        {
            ChooseForKind(rules, one, choice.Rule);
        }
        else
        {
            ChooseForEveryKind(rules, choice.Rule);
        }
    }

    /// <summary>Sets every type at once: to the default, asking first where that releases a type unasked, or to Ask or Block.</summary>
    private void ChooseForEveryKind(AgentRules rules, AccessRule? chosen)
    {
        if (chosen is { } rule)
        {
            Confirming = null;
            Change(
                // Unconfirmed, so judged against the rules when it is made: a type it would loosen, such as a private key, stays as it is.
                held => RuledType.All.Aggregate(held, (each, category) => each.Setting(Own(category), rule, confirmed: false)),
                rule == AccessRule.Block ? $"{Shown} is refused every kind of value without you being asked." : $"You're asked before {Shown} gets any value.");
            return;
        }

        var released = RuledType.All.Where(category => ReleasesMore(rules, category)).ToList();
        // Only the types the person is shown releasing are confirmed; any other is judged against the rules when it is made.
        Func<AgentRules, AgentRules> toDefaults = held => RuledType.All.Aggregate(held, (each, category) => each.Setting(Own(category), null, confirmed: released.Contains(category)));
        var made = $"{Shown} follows Every agent.";

        if (released.Count == 0)
        {
            Confirming = null;
            Change(held => RuledType.All.Aggregate(held, (each, category) => each.Setting(Own(category), null, confirmed: false)), made);
            return;
        }

        Message = string.Empty;
        Confirming = new Pending(
            $"{Shown} will receive every {Joined(released.Select(type => type.One))} value without asking, as the defaults give every agent.",
            Strings.UseTheDefaults,
            toDefaults,
            $"{made} Each release is recorded in the log.",
            RuledType.All,
            released)
        {
            Title = $"Let {Shown} follow Every agent?",
            Facts = [new("Agent", Shown), new("Types released", Capitalized(Joined(released.Select(type => type.Shown)))), new("Rule", "Every agent's, each type's default")],
        };
    }

    /// <summary>Sets one type: Allow, and the default where it is Allow, ask first; Ask and Block are made at once.</summary>
    private void ChooseForKind(AgentRules rules, RuledType category, AccessRule? chosen)
    {
        var shown = category.Shown;

        // An Allow, or an Ask that lets a type only a named rule loosens leave at all, is confirmed first, naming what it allows.
        if (chosen is { } loosening && rules.AllowConfirmation(Own(category), loosening) is { Length: > 0 } allows)
        {
            Message = string.Empty;
            Confirming = new Pending(
                LooseningForm.StatementOf(Own(category), allows),
                loosening == AccessRule.Allow ? $"Allow {shown}" : $"Ask about {shown}",
                held => Confirmed(held, Own(category), loosening, allows),
                loosening == AccessRule.Allow ? $"{Shown} gets {shown} without asking. Each release is recorded in the log." : $"You're asked before {Shown} gets {shown}.")
            {
                Title = LooseningForm.TitleOf(Own(category), loosening),
                Facts = LooseningForm.FactsOf(Own(category), loosening),
            };
            return;
        }

        if (chosen is null && ReleasesMore(rules, category))
        {
            Message = string.Empty;
            Confirming = new Pending(
                LooseningForm.StatementOf(Own(category), rules.AllowConfirmation(Own(category), null)),
                Strings.UseTheDefault,
                held => Confirmed(held, Own(category), null, rules.AllowConfirmation(Own(category), null)),
                $"{Shown} gets {shown} without asking, as the default says. Each release is recorded in the log.",
                [category],
                [category])
            {
                Title = $"Let {Shown} follow the default for {shown}?",
                Facts = LooseningForm.FactsOf(Own(category), null),
            };
            return;
        }

        Confirming = null;
        Change(
            held => held.Setting(Own(category), chosen, confirmed: false),
            chosen switch
            {
                AccessRule.Block => $"{Shown} is refused {shown} without you being asked.",
                AccessRule.Ask => $"You're asked before {Shown} gets {shown}.",
                _ => $"{Shown} gets {shown} as the default says.",
            });
    }

    /// <summary>A change the person confirmed, made only while it still allows exactly what they confirmed; otherwise only as far as it gives nothing more.</summary>
    private static AgentRules Confirmed(AgentRules held, TypeRule scope, AccessRule? rule, string confirmed) =>
        held.Setting(scope, rule, confirmed: string.Equals(held.AllowConfirmation(scope, rule), confirmed, StringComparison.Ordinal));

    /// <summary>Whether following the default would release this type to the agent unasked when its own rule does not.</summary>
    private bool ReleasesMore(AgentRules rules, RuledType category) => rules.LoosenedBy(Own(category), null).Count > 0;

    /// <summary>This agent's own rule for a type, in every project and every vault.</summary>
    private TypeRule Own(RuledType type) => new(type, Agent, ThisVault: false, Project: null, AccessRule.Ask);

    private static string Joined(IEnumerable<string> kinds)
    {
        var all = kinds.ToList();
        return all.Count == 1 ? all[0] : $"{string.Join(", ", all[..^1])} and {all[^1]}";
    }

    private void ConfirmAllow()
    {
        if (Confirming is not { } pending)
        {
            return;
        }

        // A default changed since the person was asked, so they are asked again about what following it releases now.
        if (pending.Following is { } kinds && _authority.TryRules(out var rules, out _) && !kinds.Where(category => ReleasesMore(rules, category)).SequenceEqual(pending.Released ?? []))
        {
            if (kinds.Count == 1)
            {
                ChooseForKind(rules, kinds[0], null);
            }
            else
            {
                ChooseForEveryKind(rules, null);
            }

            return;
        }

        Confirming = null;
        Change(pending.Change, pending.Made);
    }

    private void Remove(RememberedRow row)
    {
        if (row.UntilLocked is { } held)
        {
            Message = _authority.ForgetUntilLocked(held) ? "Forgotten. keypaste asks again the next time." : "Already ended: the vault locked or a rule changed.";
            Read();
            _changed?.Invoke();
            return;
        }

        Change(row.Forget!, "Removed. keypaste decides the next request as if you had never answered.");
    }

    private void Change(Func<AgentRules, AgentRules> change, string made)
    {
        var reply = _authority.ChangeRules(Agent, change);
        Message = reply.Changed ? made : $"Not changed: {reply.Reason}";
        Read();
        _changed?.Invoke();
    }

    /// <summary>A change that releases a type unasked, waiting on the person's confirmation.</summary>
    /// <param name="Text">What the agent will then receive.</param>
    /// <param name="Action">The confirming button's words.</param>
    /// <param name="Change">The change once confirmed.</param>
    /// <param name="Made">What the message says once it holds.</param>
    /// <param name="Following">The types it sets to follow the default, or null for an Allow.</param>
    /// <param name="Released">Which of them the default then released unasked, as <paramref name="Text"/> names them.</param>
    private sealed record Pending(string Text, string Action, Func<AgentRules, AgentRules> Change, string Made, IReadOnlyList<RuledType>? Following = null, IReadOnlyList<RuledType>? Released = null)
    {
        /// <summary>The action, asked, as the form's title.</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>What the change covers.</summary>
        public IReadOnlyList<LooseningFact> Facts { get; init; } = [];
    }
}
