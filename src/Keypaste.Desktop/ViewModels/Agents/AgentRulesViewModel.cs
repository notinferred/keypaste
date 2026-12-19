using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// Agents › Every agent: the rules every agent follows on this computer until the person adds an exception on its page: the username and
/// the hosts and references switches, each type's rule, whether agents may run commands, and how long a new Always allow lasts.
/// </summary>
/// <remarks>
/// Each change goes through the authority that answers agents, which seals it with the vault's key and records it. Allow and
/// turning a switch on take the person's confirmation first, since they give agents what nobody is asked about, or let them ask
/// to run commands; Ask, Block and turning a switch off take effect at once.
/// </remarks>
internal sealed partial class AgentRulesViewModel : ObservableObject, IDisposable
{
    private const string _everyAgent = Keypaste.Core.Ownership.SessionAuthority.EveryAgent;

    private readonly Session.AppAuthority _authority;
    private readonly Action<Action> _post;
    private IReadOnlyList<CategoryRow> _rows = [];
    private IReadOnlyList<LastsChoice> _lastsChoices = [];
    private AgentRules? _held;
    private bool _showsLinkedHosts;
    private bool _runsCommands;
    private Confirmation? _confirming;
    private string? _drawnOn;

    /// <param name="authority">The authority that answers agents, which reads and seals the rules.</param>
    /// <param name="post">Runs a switch's redraw on the UI thread once the binding that turned it has finished.</param>
    internal AgentRulesViewModel(Session.AppAuthority authority, Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(authority);

        _authority = authority;
        _post = post ?? (run => run());
        ChooseCommand = new RelayCommand<CategoryChoice>(choice => Choose(choice!), choice => choice is not null && !HasProblem);
        ChooseLastsCommand = new RelayCommand<LastsChoice>(choice => ChooseLasts(choice!), choice => choice is not null && !HasProblem);
        ConfirmGrantCommand = new RelayCommand(Confirm);
        CancelGrantCommand = new RelayCommand(Cancel);
        ChooseNewRuleCommand = new RelayCommand<NewRuleChoice>(choice => NewRule = choice!.Rule, choice => choice is not null);
        AddRuleCommand = new RelayCommand(AddRule, () => !HasProblem);
        RemoveRuleCommand = new RelayCommand<ScopedRuleRow>(row => RemoveRule(row!), row => row is not null && !HasProblem);
        ChooseEveryTypeCommand = new RelayCommand<RuleChoice>(choice => ChooseEveryType(choice!), choice => choice is not null && !HasProblem);

        Read();
    }

    /// <summary>Each ruled type's row, in the order Every agent lists them.</summary>
    internal IReadOnlyList<CategoryRow> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(CanSee));
                OnPropertyChanged(nameof(CanSeeMenu));
                OnPropertyChanged(nameof(AsksHeld));
                OnPropertyChanged(nameof(AsksMenu));
            }
        }
    }

    /// <summary>Until the vault locks and Until I remove it, the one holding now chosen.</summary>
    internal IReadOnlyList<LastsChoice> LastsChoices
    {
        get => _lastsChoices;
        private set
        {
            if (SetProperty(ref _lastsChoices, value))
            {
                OnPropertyChanged(nameof(LastsHeld));
                OnPropertyChanged(nameof(LastsMenu));
            }
        }
    }

    internal IRelayCommand<LastsChoice> ChooseLastsCommand { get; }

    /// <summary>How long a new Always allow lasts, in its menu's words.</summary>
    internal string LastsHeld => LastsChoices.FirstOrDefault(choice => choice.IsChosen)?.Words ?? "—";

    /// <summary>The Always allow lasts menu.</summary>
    internal IReadOnlyList<AgentMenuChoice> LastsMenu => [.. LastsChoices.Select(choice => AgentMenuChoice.Of(choice.Words, choice.IsChosen, ChooseLastsCommand, choice))];

    /// <summary>What every agent sees of an item without asking: usernames too while text values are allowed, else when it asks.</summary>
    internal string CanSee => SeesUsernames ? Strings.CanSeeUsernames : Strings.CanSeeUsernamesOnRequest;

    /// <summary>The Can see menu: usernames seen, which allows text values, or seen only when an agent asks, which asks about them.</summary>
    internal IReadOnlyList<AgentMenuChoice> CanSeeMenu =>
        Rows.FirstOrDefault(row => row.Category.Type == FieldType.Text) is { } text
            ?
            [
                AgentMenuChoice.Of(Strings.CanSeeUsernames, SeesUsernames, ChooseCommand, text.Choices.Single(choice => choice.Rule == AccessRule.Allow)),
                AgentMenuChoice.Of(Strings.CanSeeUsernamesOnRequest, !SeesUsernames, ChooseCommand, text.Choices.Single(choice => choice.Rule == AccessRule.Ask)),
            ]
            : [];

    private bool SeesUsernames => Rows.FirstOrDefault(row => row.Category.Type == FieldType.Text)?.Choices.Any(choice => choice.IsChosen && choice.Rule == AccessRule.Allow) == true;

    /// <summary>What the When an agent asks menu says: each type's default, one answer every type shares, or Varies by type.</summary>
    internal string AsksHeld => EveryTypeHeld() switch
    {
        (true, _) => Strings.EachTypesDefault,
        (false, AccessRule.Ask) => Strings.AskEveryTime,
        (false, AccessRule.Block) => Strings.Block,
        _ => Strings.VariesByType,
    };

    /// <summary>The When an agent asks menu: each type's default, Ask every time or Block for every type at once; Allow is set per type.</summary>
    internal IReadOnlyList<AgentMenuChoice> AsksMenu
    {
        get
        {
            var (defaults, shared) = EveryTypeHeld();
            return
            [
                AgentMenuChoice.Of(Strings.EachTypesDefault, defaults, ChooseEveryTypeCommand, new RuleChoice(null, null)),
                AgentMenuChoice.Of(Strings.AskEveryTime, !defaults && shared == AccessRule.Ask, ChooseEveryTypeCommand, new RuleChoice(null, AccessRule.Ask)),
                AgentMenuChoice.Of(Strings.Block, !defaults && shared == AccessRule.Block, ChooseEveryTypeCommand, new RuleChoice(null, AccessRule.Block)),
            ];
        }
    }

    /// <summary>Whether Per type is open: closed at first, and opened whenever the rules are read with types that differ from their defaults.</summary>
    [ObservableProperty]
    internal partial bool PerTypeOpen { get; set; }

    /// <summary>Sets every type at once: back to its default, or to Ask or Block.</summary>
    internal IRelayCommand<RuleChoice> ChooseEveryTypeCommand { get; }

    /// <summary>Whether a search shows agents the host in an item's Host field and which items its fields reference.</summary>
    internal bool ShowsLinkedHosts
    {
        get => _showsLinkedHosts || _drawnOn == nameof(ShowsLinkedHosts);
        set
        {
            if (value == _showsLinkedHosts)
            {
                return;
            }

            if (value)
            {
                Ask(
                    nameof(ShowsLinkedHosts),
                    new Confirmation(Strings.EveryAgentsSearchesWillShowHostsAndReferences, Strings.ShowHostsAndReferencesToAgents, Strings.TurnTheSwitchOffHereToStopIt, rules => rules with { ShowsLinkedHosts = true }, "Agents' searches show hosts and references.") { Title = "Show agents hosts and references?" });
                return;
            }

            Confirming = null;
            Change(rules => rules with { ShowsLinkedHosts = false }, "Agents' searches no longer show hosts or references.");
        }
    }

    /// <summary>Whether every agent without a switch of its own may ask to run commands, each run still asked.</summary>
    internal bool RunsCommands
    {
        get => _runsCommands || _drawnOn == nameof(RunsCommands);
        set
        {
            if (value == _runsCommands)
            {
                return;
            }

            if (value)
            {
                Ask(
                    nameof(RunsCommands),
                    new Confirmation(AgentRules.RunConfirmation, Strings.LetAgentsRunCommands, Strings.TurnTheSwitchOffHereToStopIt, rules => rules with { EveryAgentRuns = true }, "Agents may ask to run commands. Each run is still asked.") { Title = "Let agents ask to run commands?" });
                return;
            }

            Confirming = null;
            Change(rules => rules with { EveryAgentRuns = false }, "Agents can't run commands, except one whose page turns run on.");
        }
    }

    /// <summary>Why the rules on file are ignored and the defaults hold, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIgnored))]
    internal partial string Ignored { get; private set; } = string.Empty;

    internal bool IsIgnored => Ignored.Length > 0;

    /// <summary>Why the rules cannot be read or changed here, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string Problem { get; private set; } = string.Empty;

    internal bool HasProblem => Problem.Length > 0;

    /// <summary>What became of the last change, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    internal partial string Message { get; private set; } = string.Empty;

    internal bool HasMessage => Message.Length > 0;

    private Confirmation? Confirming
    {
        get => _confirming;
        set
        {
            if (SetProperty(ref _confirming, value))
            {
                OnPropertyChanged(nameof(IsConfirming));
                OnPropertyChanged(nameof(ConfirmText));
                OnPropertyChanged(nameof(ConfirmAction));
                OnPropertyChanged(nameof(ConfirmCaption));
                OnPropertyChanged(nameof(Form));
            }
        }
    }

    /// <summary>Whether a category's Allow or a switch turned on waits on the person's confirmation.</summary>
    internal bool IsConfirming => Confirming is not null;

    /// <summary>What the person confirms agents will then get.</summary>
    internal string ConfirmText => Confirming?.Text ?? string.Empty;

    /// <summary>The confirming button's words, naming its result.</summary>
    internal string ConfirmAction => Confirming?.Action ?? string.Empty;

    /// <summary>Where the person undoes it once confirmed.</summary>
    internal string ConfirmCaption => Confirming?.Caption ?? string.Empty;

    /// <summary>The waiting change as DESIGN's Confirmation form draws it, or null.</summary>
    internal LooseningForm? Form => Confirming is { } waiting
        ? new LooseningForm(waiting.Title, waiting.Text, waiting.Facts, waiting.Action, waiting.Caption, ConfirmGrantCommand, CancelGrantCommand)
        : null;

    /// <summary>Every rule narrower than Every agent's for a type: one for an agent, this vault, a project or every type.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScopedRules))]
    internal partial IReadOnlyList<ScopedRuleRow> ScopedRules { get; private set; } = [];

    internal bool HasScopedRules => ScopedRules.Count > 0;

    /// <summary>Every type, then each type a rule can name.</summary>
    internal IReadOnlyList<ScopeOption> TypeOptions { get; } =
        [new("Every type"), .. RuledType.All.Select(type => new ScopeOption(char.ToUpperInvariant(type.Shown[0]) + type.Shown[1..], Type: type))];

    /// <summary>Every agent, then each agent this computer knows or a rule names.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChoosesAgent))]
    internal partial IReadOnlyList<ScopeOption> AgentOptions { get; private set; } = [];

    /// <summary>Whether the new rule's agent is a choice: with no agent known it is Every agent, said rather than offered.</summary>
    internal bool ChoosesAgent => AgentOptions.Count > 1;

    /// <summary>Every vault and this vault.</summary>
    internal IReadOnlyList<ScopeOption> VaultOptions { get; } = [new("Every vault"), new("This vault", ThisVault: true)];

    /// <summary>Every project, then each project the vault's items or a rule name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChoosesProject))]
    internal partial IReadOnlyList<ScopeOption> ProjectOptions { get; private set; } = [];

    /// <summary>Whether the new rule's project is a choice: with no project in the vault it is Every project, said rather than offered.</summary>
    internal bool ChoosesProject => ProjectOptions.Count > 1;

    /// <summary>The new rule's type.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeNow))]
    internal partial ScopeOption? NewType { get; set; }

    /// <summary>The new rule's agent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeNow))]
    internal partial ScopeOption? NewAgent { get; set; }

    /// <summary>The new rule's vault.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeNow))]
    internal partial ScopeOption? NewVault { get; set; }

    /// <summary>The new rule's project.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeNow))]
    internal partial ScopeOption? NewProject { get; set; }

    /// <summary>The new rule's answer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewRuleChoices))]
    internal partial AccessRule NewRule { get; set; } = AccessRule.Ask;

    /// <summary>Ask, Allow and Block for the new rule, the chosen one raised.</summary>
    internal IReadOnlyList<NewRuleChoice> NewRuleChoices =>
    [
        new(AccessRule.Ask, Strings.Ask, NewRule == AccessRule.Ask),
        new(AccessRule.Allow, Strings.Allow, NewRule == AccessRule.Allow),
        new(AccessRule.Block, Strings.Block, NewRule == AccessRule.Block),
    ];

    /// <summary>What decides the chosen scope now, in plain words, so the person sees what the new rule changes.</summary>
    internal string ScopeNow
    {
        get
        {
            if (_held is not { } rules || NewType?.Type is not { } type)
            {
                return "A rule for every type never gives setup keys, private keys or passkeys; name one to loosen it.";
            }

            var decided = rules.ForTarget(type, NewAgent?.Name, NewProject?.Name is { } project ? [project] : []);
            var by = decided.By is { } rule ? $"set for {EntryNameSanitizer.Sanitize(rule.Scope).Text}" : "the default";
            return $"Now: {Spoken(decided.Rule)}, {by}. Gives {FieldTypes.Gives(decided.Release)}.";
        }
    }

    internal IRelayCommand<NewRuleChoice> ChooseNewRuleCommand { get; }

    internal IRelayCommand AddRuleCommand { get; }

    internal IRelayCommand<ScopedRuleRow> RemoveRuleCommand { get; }

    internal IRelayCommand<CategoryChoice> ChooseCommand { get; }

    internal IRelayCommand ConfirmGrantCommand { get; }

    internal IRelayCommand CancelGrantCommand { get; }

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    /// <summary>Reads the rules again, after a change made elsewhere.</summary>
    internal void Refresh() => Read();

    private void Read()
    {
        if (!_authority.TryRules(out var rules, out var ignored))
        {
            Problem = "These rules can't be read or changed while the vault is locked or its agent rules can't be read. Correct that, then open Every agent again.";
            Ignored = string.Empty;
            Rows = [];
            LastsChoices = [];
            ScopedRules = [];
            ChooseCommand.NotifyCanExecuteChanged();
            ChooseLastsCommand.NotifyCanExecuteChanged();
            return;
        }

        Problem = string.Empty;
        Ignored = ignored is null ? string.Empty : $"{char.ToUpperInvariant(ignored[0])}{ignored[1..]}. Until then every value is asked about and no agent may run commands.";
        _held = rules;
        SetProperty(ref _showsLinkedHosts, rules.ShowsLinkedHosts, nameof(ShowsLinkedHosts));
        SetProperty(ref _runsCommands, rules.EveryAgentRuns, nameof(RunsCommands));

        List<CategoryRow> rows = [.. RuledType.All.Select(type => Row(type, rules.ForTarget(type).Rule))];

        // Kept when unchanged, so a refresh rebuilds no menu and the keyboard stays where it was.
        if (rows.Count != Rows.Count || !rows.Zip(Rows).All(pair => pair.First.Choices.SequenceEqual(pair.Second.Choices)))
        {
            Rows = rows;
        }

        if (!EveryTypeHeld().Defaults)
        {
            PerTypeOpen = true;
        }

        List<LastsChoice> lasts =
        [
            new(AlwaysAllowLasts.UntilLocked, "Until the vault locks", rules.AlwaysAllowLasts == AlwaysAllowLasts.UntilLocked),
            new(AlwaysAllowLasts.UntilRemoved, "Until I remove it", rules.AlwaysAllowLasts == AlwaysAllowLasts.UntilRemoved),
        ];

        if (!lasts.SequenceEqual(LastsChoices))
        {
            LastsChoices = lasts;
        }

        ShowScoped(rules);
        OnPropertyChanged(nameof(AsksHeld));
        OnPropertyChanged(nameof(AsksMenu));
        ChooseCommand.NotifyCanExecuteChanged();
        ChooseLastsCommand.NotifyCanExecuteChanged();
        ChooseEveryTypeCommand.NotifyCanExecuteChanged();
        AddRuleCommand.NotifyCanExecuteChanged();
        RemoveRuleCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Lists the rules narrower than the type table's and offers each agent and project a new one can name.</summary>
    private void ShowScoped(AgentRules rules)
    {
        List<ScopedRuleRow> scoped =
        [
            .. rules.Rules
                .Where(rule => rule.Type is null || rule.Agent is not null || rule.Project is not null || rule.ThisVault)
                .OrderBy(rule => rule.Agent ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(rule => rule.Project ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(rule => rule.Specificity)
                .Select(rule => new ScopedRuleRow(rule, Capitalized(EntryNameSanitizer.Sanitize(rule.Scope).Text), Spoken(rule.Rule))),
        ];

        if (!scoped.SequenceEqual(ScopedRules))
        {
            ScopedRules = scoped;
        }

        List<ScopeOption> agents =
        [
            new("Every agent"),
            .. rules.Agents.Select(agent => agent.Name).Concat(rules.Rules.Select(rule => rule.Agent).OfType<string>())
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(name => new ScopeOption(LooseningForm.AgentShown(name), Name: name)),
        ];

        List<ScopeOption> projects =
        [
            new("Every project"),
            .. ProjectsInVault().Concat(rules.Rules.Select(rule => rule.Project).OfType<string>())
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(name => new ScopeOption(EntryNameSanitizer.Sanitize(name).Text, Name: name)),
        ];

        // Kept when unchanged, so an open menu and its choice survive a refresh.
        if (!agents.SequenceEqual(AgentOptions))
        {
            AgentOptions = agents;
            NewAgent = agents.FirstOrDefault(option => option == NewAgent) ?? agents[0];
        }

        if (!projects.SequenceEqual(ProjectOptions))
        {
            ProjectOptions = projects;
            NewProject = projects.FirstOrDefault(option => option == NewProject) ?? projects[0];
        }

        NewType ??= TypeOptions[0];
        NewVault ??= VaultOptions[0];
        OnPropertyChanged(nameof(ScopeNow));
    }

    /// <summary>The projects the open vault's items are tagged into.</summary>
    private IEnumerable<string> ProjectsInVault()
    {
        using var read = _authority.Session.Read();
        return read.Vault is { } vault ? vault.ReadTags().SelectMany(item => ProjectTag.ProjectsOf(item.Tags)) : [];
    }

    /// <summary>The rule the scope menus and the answer name now.</summary>
    private TypeRule NewScope() => new(NewType?.Type, NewAgent?.Name, NewVault?.ThisVault ?? false, NewProject?.Name, NewRule);

    /// <summary>Adds the rule the menus name, or replaces the one set for that scope; a rule that gives more is confirmed first.</summary>
    private void AddRule()
    {
        var scope = NewScope();
        var shown = Capitalized(EntryNameSanitizer.Sanitize(scope.Scope).Text);
        Put(scope, NewRule, $"{shown}: {Spoken(NewRule)}.");
    }

    /// <summary>Removes a rule, so a broader rule or the default decides; a removal that gives more is confirmed first.</summary>
    private void RemoveRule(ScopedRuleRow row) =>
        Put(row.Rule, null, $"Removed the rule for {EntryNameSanitizer.Sanitize(row.Rule.Scope).Text}. A broader rule or the default decides now.");

    /// <summary>Sets or removes one scope's rule, putting a change that gives more to the person first, naming what it allows.</summary>
    private void Put(TypeRule scope, AccessRule? rule, string made)
    {
        if (_held?.AllowConfirmation(scope, rule) is { Length: > 0 } loosens)
        {
            Message = string.Empty;
            Confirming = new Confirmation(
                LooseningForm.StatementOf(scope, loosens),
                rule switch
                {
                    AccessRule.Allow => "Allow without asking",
                    AccessRule.Ask => "Ask each time",
                    AccessRule.Block => Strings.Block,
                    _ => "Remove rule",
                },
                Strings.EachReleaseIsRecordedInTheLogAndYouCanSetAskAgainHere,
                rules => rules.Setting(scope, rule, confirmed: string.Equals(rules.AllowConfirmation(scope, rule), loosens, StringComparison.Ordinal)),
                made)
            {
                Title = LooseningForm.TitleOf(scope, rule),
                Facts = LooseningForm.FactsOf(scope, rule),
                Agent = scope.Agent,
            };
            return;
        }

        Confirming = null;
        Change(rules => rules.Setting(scope, rule, confirmed: false), made, scope.Agent);
    }

    private static string Spoken(AccessRule rule) => rule switch
    {
        AccessRule.Allow => Strings.AllowWithoutAsking,
        AccessRule.Block => Strings.Block,
        _ => Strings.AskEveryTime,
    };

    private static string Capitalized(string shown) => shown.Length == 0 ? shown : char.ToUpperInvariant(shown[0]) + shown[1..];

    /// <summary>Sets how long each new Always allow lasts; answers already given keep the length they were given with.</summary>
    private void ChooseLasts(LastsChoice choice)
    {
        if (choice.IsChosen)
        {
            return;
        }

        Confirming = null;
        Change(
            rules => rules with { AlwaysAllowLasts = choice.Lasts },
            choice.Lasts == AlwaysAllowLasts.UntilLocked
                ? "A new Always allow lasts until the vault locks. Answers already given stay as they were given."
                : "A new Always allow lasts until you remove it on the agent's page. Answers already given stay as they were given.");
    }

    private CategoryRow Row(RuledType category, AccessRule held)
    {
        var shown = category.Shown;
        IReadOnlyList<CategoryChoice> choices =
        [
            new CategoryChoice(category, AccessRule.Ask, Strings.AskEveryTime, held == AccessRule.Ask),
            new CategoryChoice(category, AccessRule.Allow, Strings.AllowWithoutAsking, held == AccessRule.Allow),
            new CategoryChoice(category, AccessRule.Block, Strings.Block, held == AccessRule.Block),
        ];

        return new CategoryRow(category, char.ToUpperInvariant(shown[0]) + shown[1..], choices)
        {
            Menu = [.. choices.Select(choice => AgentMenuChoice.Of(choice.Words, choice.IsChosen, ChooseCommand, choice))],
        };
    }

    /// <summary>Whether every type follows its default, Every agent having no rule of its own for any, and else the one answer every type's own rule shares, or null.</summary>
    private (bool Defaults, AccessRule? Shared) EveryTypeHeld()
    {
        if (_held is not { } rules)
        {
            return (true, null);
        }

        var owns = RuledType.All.Select(type => rules.RuleFor(type, null)).Distinct().ToList();
        return owns switch
        {
            [null] => (true, null),
            [{ } shared] => (false, shared),
            _ => (false, null),
        };
    }

    /// <summary>
    /// Sets every type at once for Every agent: to Ask or Block, which a type that only a confirmed rule lets leave keeps as it is; or back to
    /// each type's default, confirmed first where that releases a type without asking.
    /// </summary>
    private void ChooseEveryType(RuleChoice choice)
    {
        if (_held is not { } rules)
        {
            return;
        }

        static TypeRule Scope(RuledType type) => new(type, Agent: null, ThisVault: false, Project: null, AccessRule.Ask);

        if (choice.Rule is { } rule)
        {
            Confirming = null;
            Change(
                held => RuledType.All.Aggregate(held, (each, type) => each.Setting(Scope(type), rule, confirmed: false)),
                rule == AccessRule.Block ? "Agents are refused every kind of value without you being asked." : "You're asked before an agent gets any value.");
            return;
        }

        var released = RuledType.All.Where(type => rules.LoosenedBy(Scope(type), null).Count > 0).ToList();
        Func<AgentRules, AgentRules> toDefaults = held => RuledType.All.Aggregate(held, (each, type) => each.Setting(Scope(type), null, confirmed: released.Contains(type)));
        const string made = "Every type follows its default.";

        if (released.Count == 0)
        {
            Confirming = null;
            Change(toDefaults, made);
            return;
        }

        var names = released.Select(type => type.Shown).ToList();
        var joined = names.Count == 1 ? names[0] : $"{string.Join(", ", names[..^1])} and {names[^1]}";
        Message = string.Empty;
        Confirming = new Confirmation(
            $"Every agent will receive {joined} without asking, as each type's default gives.",
            Strings.UseTheDefaults,
            Strings.EachReleaseIsRecordedInTheLogAndYouCanSetAskAgainHere,
            // Made only while the defaults release exactly what the person confirmed, since the rules may have changed meanwhile.
            held => RuledType.All.Where(type => held.LoosenedBy(Scope(type), null).Count > 0).SequenceEqual(released) ? toDefaults(held) : held,
            $"{made} Each release is recorded in the log.")
        {
            Title = "Let every type follow its default?",
            Facts = [new("Agent", "Every agent"), new("Types released", char.ToUpperInvariant(joined[0]) + joined[1..])],
        };
    }

    private void Choose(CategoryChoice choice)
    {
        if (choice.IsChosen)
        {
            Confirming = null;
            return;
        }

        var scope = new TypeRule(choice.Category, Agent: null, ThisVault: false, Project: null, choice.Rule);
        var shown = choice.Category.Shown;

        // A rule that gives more than what decides now, an Allow or a Block made Ask, is confirmed first, naming what it allows.
        if (_held?.AllowConfirmation(scope, choice.Rule) is { Length: > 0 } loosens)
        {
            Message = string.Empty;
            Confirming = new Confirmation(
                LooseningForm.StatementOf(scope, loosens),
                choice.Rule == AccessRule.Allow ? $"Allow {shown}" : $"Ask about {shown}",
                Strings.EachReleaseIsRecordedInTheLogAndYouCanSetAskAgainHere,
                // Made only while it still allows what the person confirmed, since the rules may have changed meanwhile.
                rules => rules.Setting(scope, choice.Rule, confirmed: string.Equals(rules.AllowConfirmation(scope, choice.Rule), loosens, StringComparison.Ordinal)),
                choice.Rule == AccessRule.Allow ? $"Every agent gets {shown} without asking. Each release is recorded in the log." : $"You're asked before an agent gets {shown}.")
            {
                Title = LooseningForm.TitleOf(scope, choice.Rule),
                Facts = LooseningForm.FactsOf(scope, choice.Rule),
            };
            return;
        }

        Confirming = null;
        Change(
            rules => rules.Setting(scope, choice.Rule, confirmed: false),
            choice.Rule switch
            {
                AccessRule.Block => $"Agents are refused {shown} without you being asked.",
                AccessRule.Allow => $"Every agent gets {shown} without asking. Each release is recorded in the log.",
                _ => $"You're asked before an agent gets {shown}.",
            });
    }

    /// <summary>Puts a switch's turning on to the person, leaving the switch drawn off until they confirm it.</summary>
    /// <remarks>The redraw is posted, since one raised inside the binding's own update may be ignored and leave the switch drawn on.</remarks>
    private void Ask(string property, Confirmation confirmation)
    {
        Message = string.Empty;
        Confirming = confirmation with { Switch = property };
        _post(() => Redraw(property));
    }

    /// <summary>Drops the confirmation and draws its switch as the stored rules hold it.</summary>
    private void Cancel()
    {
        var waiting = Confirming?.Switch;
        Confirming = null;
        Read();

        if (waiting is not null)
        {
            Redraw(waiting);
        }
    }

    /// <summary>Draws a switch as the rules hold it, though the person's click turned it on.</summary>
    /// <remarks>Read as on and then as held, since a binding ignores a value equal to the last one it read, and the click never changed that.</remarks>
    private void Redraw(string property)
    {
        _drawnOn = property;
        OnPropertyChanged(property);
        _drawnOn = null;
        OnPropertyChanged(property);
    }

    private void Confirm()
    {
        if (Confirming is not { } confirmation)
        {
            return;
        }

        Confirming = null;
        Change(confirmation.Change, confirmation.Made, confirmation.Agent);
    }

    /// <summary>Makes a change through the authority, recorded against the agent it is about, or Every agent.</summary>
    private void Change(Func<AgentRules, AgentRules> change, string made, string? agent = null)
    {
        var reply = _authority.ChangeRules(agent ?? _everyAgent, change);
        Message = reply.Changed ? made : $"Not changed: {reply.Reason}";
        Read();
    }

    /// <summary>A change that gives agents more, waiting on the person's confirmation.</summary>
    /// <param name="Text">What agents will then get.</param>
    /// <param name="Action">The confirming button's words.</param>
    /// <param name="Caption">Where the person undoes it.</param>
    /// <param name="Change">The change once confirmed.</param>
    /// <param name="Made">What the message says once it holds.</param>
    private sealed record Confirmation(string Text, string Action, string Caption, Func<AgentRules, AgentRules> Change, string Made)
    {
        /// <summary>The switch the person turned on, which stays drawn off while this waits; null for a category's Allow.</summary>
        public string? Switch { get; init; }

        /// <summary>The action, asked, as the form's title.</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>What the rule covers; empty for a switch.</summary>
        public IReadOnlyList<LooseningFact> Facts { get; init; } = [];

        /// <summary>The agent the change is about, or null for Every agent.</summary>
        public string? Agent { get; init; }
    }
}
