namespace Keypaste.Core.Agents;

/// <summary>The earlier rules a confirmed move takes out of use once the vault counts the new rules.</summary>
/// <param name="Source">The earlier path's file in this home.</param>
/// <param name="Fingerprint">Which sealed rules were read there.</param>
internal sealed record RulesMove(AgentRulesFile Source, string Fingerprint)
{
    internal const string Busy = "the earlier agent rules are changing or cannot be locked; try again";
    internal const string Unfinished = "the earlier agent rules have an unfinished change; open the vault there to finish it, then try again";

    /// <summary>What goes with the count in the vault, so the next read can finish this move after a stop.</summary>
    internal string Recorded(AgentRulesFile destination, string seal) => $"{destination.VaultKey}:{seal}:{Source.VaultKey}:{Fingerprint}";

    /// <summary>Only the exact change counted at this path can finish the move.</summary>
    internal static RulesMove? Counted(AgentRulesFile destination, string seal, string? recorded) =>
        recorded?.Split(':') is [var to, var counted, var from, var fingerprint]
        && string.Equals(to, destination.VaultKey, StringComparison.Ordinal) && string.Equals(seal, counted, StringComparison.Ordinal)
        && destination.At(from) is { } source ? new RulesMove(source, fingerprint) : null;

    // A hand edit can change what the seal covered without changing the seal itself.
    internal static string FingerprintOf(RulesFileRead read) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{read.Seal}\n{read.Covered}")));

    /// <summary>Whether these are still the rules the move took along.</summary>
    internal bool Matches(RulesFileRead read) => string.Equals(FingerprintOf(read), Fingerprint, StringComparison.Ordinal);

    /// <summary>Puts only the earlier file aside. The caller holds both locks.</summary>
    internal bool TrySetAside(string destination, AccessSentences moved, out string problem)
    {
        if (Source.HasNext)
        {
            problem = Unfinished;
            return false;
        }

        if (!Source.TryReadFile(out var previous, out problem))
        {
            return false;
        }

        if (previous.Present && !Matches(previous))
        {
            // The copy may have been settled between putting the earlier file aside and finishing the move.
            var now = previous.Rules.Sentences;
            if (moved.Vaults.Any(vault => string.Equals(vault.Key, destination, StringComparison.Ordinal)
                && AccessMap.KnownAt(now, destination, vault.Root)?.Id == vault.Id
                && AccessMap.KnownAt(now, Source.VaultKey, vault.Root) is { } copy && copy.Id != vault.Id))
            {
                return true;
            }

            problem = "the earlier agent rules changed while the move was unfinished; keypaste left them in place";
            return false;
        }

        if (previous.Present && !Source.TrySetAside(out _, out problem))
        {
            return false;
        }

        RulesWrite.MovedFrom(Source.VaultKey);
        Source.DropOldest();
        return true;
    }
}
