using Keypaste.Cli.Commands;
using Keypaste.Cli.Prompting;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;

namespace Keypaste.Cli;

/// <summary>
/// Asks in the person's own terminal, with no app to ask, for each variable a run's set lacks: one keyed line per question, the
/// value read hidden, Use once the default; a save or a link writes the vault opened here.
/// </summary>
/// <remarks>
/// Only when standard input is a terminal, so a script or an agent piping in answers cannot type a value; anything else refuses. The
/// value is read without echo and never printed, and a stage another stage's value could fill is offered it first, never assumed,
/// and never for a protected stage. Values the vault holds under other names that the variable likely means are listed by item and
/// field, never by value, to use instead of typing one, as the app's prompt suggests them.
/// </remarks>
internal static class TerminalValuePrompt
{
    /// <summary>What asking came to: each value typed with Use once under the name the set gives it, whether the vault was written, or why not.</summary>
    /// <param name="Typed">Each Use once value.</param>
    /// <param name="Wrote">Whether a save, a link or a reuse wrote and saved the vault, so the set is read again.</param>
    /// <param name="Refusal">Why nothing is started, or null.</param>
    internal sealed record Answered(IReadOnlyList<EnvVariable> Typed, bool Wrote, string? Refusal);

    /// <summary>Asks for each missing variable, at most <see cref="SessionValues.MaximumAskedPerRequest"/>.</summary>
    /// <param name="vault">The vault opened here.</param>
    /// <param name="canSave">Whether this command may write and save it.</param>
    /// <param name="missing">What the set lacks.</param>
    /// <param name="command">The command line the run starts.</param>
    /// <param name="context">The terminal.</param>
    /// <returns>What was typed, written or refused.</returns>
    internal static Answered Ask(Vault vault, bool canSave, IReadOnlyList<EnvMissing> missing, string command, CliContext context)
    {
        if (!context.Prompt.IsInteractive)
        {
            return new Answered([], false, $"{string.Join(", ", missing.Select(gap => Named(gap.Key)))} {(missing.Count == 1 ? "is" : "are")} missing, and keypaste asks for a value only in a terminal");
        }

        if (missing.Count > SessionValues.MaximumAskedPerRequest)
        {
            return new Answered([], false, $"the set lacks {missing.Count} variables, more than the {SessionValues.MaximumAskedPerRequest} keypaste asks about at once");
        }

        List<EnvVariable> typed = [];
        var wrote = false;

        foreach (var gap in missing)
        {
            var survey = SessionValues.SurveyVariable(vault, gap.Project, gap.Stage, gap.Key, gap.Id ?? string.Empty, exposure: null, writes: canSave);

            if (survey.Refusal is { } refused)
            {
                return new Answered([], wrote, refused);
            }

            var variable = Named(survey.Variable);
            var place = $"{Named(survey.Project)} · {Named(survey.Stage)}";
            var suggestions = EnvProfileNames.IsProtected(survey.Stage)
                ? []
                : ExistingValues.Matching(vault, survey.Variable, (item, _) => !EnvProfileNames.RequiresLiveApproval(vault.Tags(item) ?? []));

            EditLines.Box(context, [
                $"{RunCommand.OneLine(command)} needs {variable}, which {place} doesn't have",
                .. EnvProfileNames.IsProtected(survey.Stage) ? [$"{Named(survey.Stage)} is protected: a value saved for another stage is never offered for it."] : Array.Empty<string>(),
                "What you type isn't shown or kept in shell history."]);

            if (survey is { Holding: ValueHolding.HeldInOtherStage, ReuseStage: { } from })
            {
                if (EditLines.Confirmed(context.Prompt.ReadLine(EditLines.Ask(context, $"{variable} is saved for {Named(from)}. Use the same value for {Named(survey.Stage)}? [y/N] "))))
                {
                    var value = EnvResolution.ListFilled(vault, survey.Project, from, context.Clock, out _).Variables
                        .FirstOrDefault(held => string.Equals(held.Key, survey.Variable, StringComparison.Ordinal))?.Value;

                    if (value is not { Length: > 0 })
                    {
                        return new Answered([], wrote, $"{Named(from)} no longer holds {variable}");
                    }

                    if (Write(vault, new EnvSetKey(survey.Project, survey.Stage, survey.Variable, null, NewSecret.Of(value)), survey, null, context) is { } failed)
                    {
                        return new Answered([], wrote, failed);
                    }

                    wrote = true;
                    continue;
                }
            }

            if (suggestions.Count > 0)
            {
                var used = UseExisting(vault, survey, gap, suggestions, context);

                if (used.Refusal is { } notUsed)
                {
                    return new Answered([], wrote, notUsed);
                }

                if (used.Typed is { } chosen)
                {
                    typed.Add(chosen);
                    continue;
                }
            }

            using var secret = context.Prompt.ReadNewSecret(EditLines.Ask(context, $"{variable} (hidden): "), out var problem);

            if (problem == SecretProblem.SeveralLines)
            {
                return new Answered([], wrote, $"more lines were pasted for {variable} than this prompt reads (keypaste project set --value-file saves a value of several lines)");
            }

            if (secret is not { Length: > 0 })
            {
                return new Answered([], wrote, $"no value was typed for {variable}");
            }

            var choices = canSave ? (survey.LinkTargets.Count > 0 ? "[U/s/l]" : "[U/s]") : "[U]";
            var answer = context.Prompt.ReadLine(EditLines.Ask(context, canSave ? $"Use once, save as a field{(survey.LinkTargets.Count > 0 ? ", or link" : string.Empty)}? {choices} " : $"Use once? {choices} "))?.Trim();

            switch (answer)
            {
                case null or "" or "u" or "U":
                    typed.Add(new EnvVariable(gap.Name, new string(secret.Value)));
                    break;

                case "s" or "S" when canSave && survey.SaveTargets.Count > 0:
                    if (Pick(context, "Save in", survey.SaveTargets.Select(target => target.IsStageItem ? $"new item {target.Title}" : $"{target.Title} · {target.Place}").ToList()) is not { } saveIn)
                    {
                        return new Answered([], wrote, "no item was chosen, so nothing was saved");
                    }

                    var target = survey.SaveTargets[saveIn];

                    if (Write(vault, new EnvSetKey(survey.Project, survey.Stage, survey.Variable, target.IsStageItem ? null : target.Path, NewSecret.Of(new string(secret.Value))), survey, target.IsStageItem ? null : target.Path, context) is { } saveFailed)
                    {
                        return new Answered([], wrote, saveFailed);
                    }

                    wrote = true;
                    break;

                case "l" or "L" when canSave && survey.LinkTargets.Count > 0:
                    if (Pick(context, "Link", survey.LinkTargets.Select(link => $"{link.Title} · {link.Place}").ToList()) is not { } linkTo)
                    {
                        return new Answered([], wrote, "no item was chosen, so nothing was linked");
                    }

                    var linked = survey.LinkTargets[linkTo];

                    if (Write(vault, new TagItem(survey.Project, survey.Stage, linked.Path, Tagging: true), survey, linked.Path, context) is { } linkFailed)
                    {
                        return new Answered([], wrote, linkFailed);
                    }

                    wrote = true;
                    break;

                default:
                    return new Answered([], wrote, $"'{RunCommand.OneLine(answer)}' is not one of {choices}, so nothing was used");
            }
        }

        return new Answered(typed, wrote, null);
    }

    /// <summary>
    /// Asks, for each variable a run's set has on two items with different values, which item answers for it in that stage, and keeps
    /// each pick in the project's record in the vault opened here; at most <see cref="SessionValues.MaximumAskedPerRequest"/>.
    /// </summary>
    /// <param name="vault">The vault opened here.</param>
    /// <param name="canSave">Whether this command may write and save it.</param>
    /// <param name="clashes">What the set has on more than one item.</param>
    /// <param name="command">The command line the run starts.</param>
    /// <param name="context">The terminal.</param>
    /// <returns>Null once every pick is kept, or why nothing is started.</returns>
    /// <remarks>
    /// The item the app's picker would open with chosen is marked, never one an agent supplied, but only a number picks: an empty answer picks
    /// nothing, as Return with nothing focused answers nothing in the app, and no value is printed.
    /// </remarks>
    internal static string? AskPicks(Vault vault, bool canSave, IReadOnlyList<EnvClash> clashes, string command, CliContext context)
    {
        var named = string.Join(", ", clashes.Select(clash => Named(clash.Key)).Distinct(StringComparer.Ordinal));

        if (!context.Prompt.IsInteractive)
        {
            return $"{named} {EnvResolution.OnSeveralItems} with different values, and keypaste asks which one to use only in a terminal";
        }

        if (!canSave)
        {
            return $"{named} {EnvResolution.OnSeveralItems} with different values, and no pick can be kept: {(vault.WriteBlock is { } block ? VaultWriteBlocks.Why(block) : "the vault can't be saved from here")}";
        }

        if (clashes.Count > SessionValues.MaximumAskedPerRequest)
        {
            return $"{clashes.Count} variables are each on more than one item with different values, more than the {SessionValues.MaximumAskedPerRequest} keypaste asks about at once";
        }

        foreach (var clash in clashes.DistinctBy(clash => (clash.Project, clash.Stage, clash.Key)))
        {
            if (SessionValues.OptionsOf(vault, clash) is not { } options)
            {
                return $"the items holding {Named(clash.Key)} changed while keypaste read them";
            }

            EditLines.Box(context, [
                $"{RunCommand.OneLine(command)} needs {Named(clash.Key)}, which two items in {Named(clash.Project)} · {Named(clash.Stage)} hold with different values",
                "The one you pick answers for this stage until you change it in Projects; the other keeps its value."]);

            var latest = ClashPrompt.ChosenToStart(options, context.Clock.GetUtcNow());

            for (var i = 0; i < options.Count; i++)
            {
                var option = options[i];
                var facts = string.Join(" · ", new[] { option.Place, option.Changed, i == latest ? "your most recent" : string.Empty, option.Origin }.Where(fact => fact.Length > 0));
                context.Stderr.WriteLine($"  {i + 1} {EntryNameSanitizer.SanitizeProse($"{option.Title} · {facts}", 200).Text}");
            }

            var answer = context.Prompt.ReadLine(EditLines.Ask(context, $"Which {Named(clash.Key)} should {Named(clash.Project)} · {Named(clash.Stage)} use? [1-{options.Count}] "))?.Trim();

            if (!int.TryParse(answer, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number < 1 || number > options.Count)
            {
                return $"no item was picked for {Named(clash.Key)}";
            }

            var checkpoint = vault.Checkpoint();

            if (!ProjectRecords.Pick(vault, clash, number - 1))
            {
                return $"the pick for {Named(clash.Key)} could not be kept: the item is no longer in the project";
            }

            // The pick's line comes before the save, as the app's does, so a kept pick always has its record.
            if (!RecordPick(clash, number - 1, context))
            {
                vault.Restore(checkpoint);
                return $"the pick for {Named(clash.Key)} was not kept: the audit log could not be written";
            }

            vault.Save();
            EditLines.Done(context, $"picked {Named(clash.Key)}", EntryName.Shown(clash.Holders[number - 1].Source.Entry), $"{Named(clash.Project)} {Named(clash.Stage)}");
        }

        return null;
    }

    /// <summary>Writes the line for the person's pick of a clash's holder in this terminal, naming the item and never a value; whether it was written.</summary>
    private static bool RecordPick(EnvClash clash, int holder, CliContext context)
    {
        var path = KeypasteHome.AuditPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        if (!AuditLog.TryOpen(path, context.Clock, out var log, out _))
        {
            return false;
        }

        using (log)
        {
            var record = RequestRecords.Pick(AuditClient.Of(AuditActor.Terminal, SessionAuthority.RunnerClient, CoreInfo.Version, null), clash, holder, RequestRecords.RunsTerminal, session: null, vault: null);
            return log.TryAppend(record, out _);
        }
    }

    /// <summary>
    /// Lists the values the vault holds under other names that the variable likely means and reads which one to use, if any: Return
    /// types a new value instead. The chosen value is read as a release reads it and goes into this command only; nothing is copied, so
    /// the next run asks again. Its line, naming the item and the field and never the value, is written once the value was read.
    /// </summary>
    private static (EnvVariable? Typed, string? Refusal) UseExisting(
        Vault vault,
        ValueSurvey survey,
        EnvMissing gap,
        IReadOnlyList<ValueSuggestion> suggestions,
        CliContext context)
    {
        var variable = Named(survey.Variable);
        context.Stderr.WriteLine("  Already in keypaste:");

        for (var i = 0; i < suggestions.Count; i++)
        {
            context.Stderr.WriteLine($"  {i + 1} {EntryNameSanitizer.SanitizeProse(SuggestionShown(suggestions[i]), 200).Text}");
        }

        var answer = context.Prompt.ReadLine(EditLines.Ask(context, $"Use one for {variable}? [1-{suggestions.Count}, or Return to type a value] "))?.Trim();

        if (string.IsNullOrEmpty(answer))
        {
            return (null, null);
        }

        if (!int.TryParse(answer, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number < 1 || number > suggestions.Count)
        {
            return (null, $"'{RunCommand.OneLine(answer)}' is not one of 1-{suggestions.Count}, so nothing was used");
        }

        var chosen = suggestions[number - 1];
        using var value = ExistingValues.Read(new VaultCredentialSource(() => vault, context.Clock), chosen, out var refusal);

        if (value is null)
        {
            return (null, $"{Named(chosen.Field)} of {EditLines.Shown(chosen.Path)} was not used: {refusal}");
        }

        if (!RecordUse(survey, chosen, context))
        {
            return (null, $"{variable} was not used: the audit log could not be written");
        }

        EditLines.Done(context, $"used {Named(chosen.Field)}", EditLines.Shown(chosen.Path), $"for {variable} this time");
        return (new EnvVariable(gap.Name, value.Value.ToString()), null);
    }

    /// <summary>A suggestion as the terminal lists it: the item, the field and the place, what a login's use gives away, and the field's marks; never a value.</summary>
    internal static string SuggestionShown(ValueSuggestion suggestion) =>
        $"{suggestion.Title} › {suggestion.FieldShown} · {suggestion.Place}"
        + (suggestion.IsLogin ? $" · your login's password for {suggestion.Login}" : string.Empty)
        + (suggestion.Mark.Length > 0 ? $" · {suggestion.Mark}" : string.Empty);

    /// <summary>Writes the line for a suggested value used in this terminal, naming the item and the field and never the value; whether it was written.</summary>
    private static bool RecordUse(ValueSurvey survey, ValueSuggestion chosen, CliContext context)
    {
        var path = KeypasteHome.AuditPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        if (!AuditLog.TryOpen(path, context.Clock, out var log, out _))
        {
            return false;
        }

        using (log)
        {
            var record = RequestRecords.Value(
                AuditClient.Of(AuditActor.Terminal, SessionAuthority.RunnerClient, CoreInfo.Version, null),
                $"{survey.Project}/{survey.Stage}",
                survey.Variable,
                string.Empty,
                AuditDecision.Granted,
                AuditMethod.Prompt,
                $"a person chose the field {chosen.FieldShown} of an item in keypaste run's terminal, and it went into the command",
                chosen.Path,
                ValueRequestRules.HeldUnderAnotherName,
                ValueRequester.Run,
                [],
                session: null,
                vault: null);
            return log.TryAppend(record with { Args = record.Args with { Item = chosen.Item } }, out _);
        }
    }

    /// <summary>Makes one edit in the vault opened here and saves it, printing its done line; the refusal, or null once saved.</summary>
    private static string? Write(Vault vault, TerminalEdit edit, ValueSurvey survey, string? item, CliContext context)
    {
        var result = TerminalEdits.Apply(vault, edit, EditLines.Scene(context), shown: null);

        if (result.Refusal is { } refusal)
        {
            return refusal.Reason;
        }

        var where = item ?? (result.Done?.Entry is { } written ? (written.GroupPath.Length == 0 ? written.Title : $"{written.GroupPath}/{written.Title}") : string.Empty);
        var reference = SessionValues.ReferenceOf(vault, survey.Project, survey.Variable, where);
        vault.Save();
        EditLines.Done(context, $"{(edit is TagItem ? "linked" : "saved")} {Named(survey.Variable)}", EditLines.Shown(where), $"{Named(survey.Project)} {Named(survey.Stage)}", reference);
        return null;
    }

    /// <summary>Lists choices numbered from 1 and reads one, the first by default.</summary>
    private static int? Pick(CliContext context, string question, List<string> choices)
    {
        for (var i = 0; i < choices.Count; i++)
        {
            context.Stderr.WriteLine($"  {i + 1} {EntryNameSanitizer.SanitizeProse(choices[i], 200).Text}");
        }

        var answer = context.Prompt.ReadLine(EditLines.Ask(context, $"{question} [1]: "))?.Trim();

        return string.IsNullOrEmpty(answer) ? 0
            : int.TryParse(answer, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= choices.Count ? number - 1
            : null;
    }

    private static string Named(string name) => EditLines.Named(name);
}
