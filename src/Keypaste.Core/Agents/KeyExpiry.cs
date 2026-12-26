using System.Globalization;

namespace Keypaste.Core.Agents;

/// <summary>What a card says of a key that has expired or soon does, before the person answers; it changes no answer.</summary>
/// <param name="Words">The line.</param>
/// <param name="HasExpired">Whether one of the keys has expired.</param>
public sealed record KeyExpiry(IReadOnlyList<Word> Words, bool HasExpired)
{
    /// <summary>What to say of a request's keys, or null when none has expired or does within its days.</summary>
    /// <param name="ask">The request.</param>
    /// <param name="now">The time, in the person's time zone, whose days are counted.</param>
    /// <returns>The line, or null.</returns>
    public static KeyExpiry? Of(AgentAsk ask, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ask);

        List<(AskedKey Key, DateTimeOffset At)> near = [.. ask.Keys
            .Where(key => key.Expires is { } at && (at <= now || (ask.ExpiryReminderDays > 0 && at <= now.AddDays(ask.ExpiryReminderDays))))
            .Select(key => (key, key.Expires!.Value))
            .OrderBy(key => key.Value)];

        if (near.Count == 0)
        {
            return null;
        }

        var hasExpired = near[0].At <= now;

        if (near.Count > 1)
        {
            var what = near[^1].At <= now ? " have expired" : hasExpired ? " have expired or expire soon" : " expire soon";
            return new KeyExpiry([.. AskWords.Names([.. near.Select(each => ask.NameOf(each.Key).Text)], AskWords.LineLength), new Word(what)], hasExpired);
        }

        var at = near[0].At.ToOffset(now.Offset);
        var days = Math.Abs((at.Date - now.Date).Days);
        var when = (hasExpired, days) switch
        {
            (_, 0) => "today",
            (true, 1) => "yesterday",
            (false, 1) => "tomorrow",
            (true, _) => string.Create(CultureInfo.InvariantCulture, $"{days} days ago"),
            _ => string.Create(CultureInfo.InvariantCulture, $"in {days} days"),
        };
        var date = at.ToString(at.Year == now.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);
        return new KeyExpiry([new Word(ShownName.Of(ask.NameOf(near[0].Key).Text), IsName: true), new Word($" {(hasExpired ? "expired" : "expires")} {when}, {date}")], hasExpired);
    }
}
