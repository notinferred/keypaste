using Keypaste.Core.Approval;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>Settings › General › Requests from agents: how long and how often agents may ask on this computer. A change is saved at once and counts for new requests.</summary>
internal sealed partial class RequestLimitsViewModel : ObservableObject
{
    private readonly Func<ApprovalLimits> _inForce;
    private readonly Action<Func<ApprovalLimits, ApprovalLimits>> _save;

    /// <param name="inForce">The limits now.</param>
    /// <param name="save">Saves a change to them, or says why it couldn't.</param>
    internal RequestLimitsViewModel(Func<ApprovalLimits> inForce, Action<Func<ApprovalLimits, ApprovalLimits>> save)
    {
        (_inForce, _save) = (inForce, save);
        Rows =
        [
            Row(Strings.ShowACardFor, Strings.ThenItMovesToWaitingForYou, ApprovalLimits.Windows, Time, (limits, value) => limits with { Window = value }),
            Row(Strings.KeepARequestFor, Strings.FromWhenItWasFirstAsked, ApprovalLimits.Keeps, Time, (limits, value) => limits with { KeptFor = value }),
            Row(Strings.AfterDenyRefuseRepeatsFor, Strings.NoCardInThatTime, ApprovalLimits.DenialCooldowns, Cooldown, (limits, value) => limits with { DenialCooldown = value }),
            Row(Strings.StopShowingTheSameRequest, Strings.ItStillWaitsInTheList, ApprovalLimits.DenialCounts, Denials, (limits, value) => limits with { QuietAfterDenials = value }),
            Row(Strings.StopShowingABusyAgentsCards, Strings.CardsYouDeniedOrLeft, ApprovalLimits.CardCounts, Cards, (limits, value) => limits with { QuietAfterCards = value }),
            Row(Strings.MostRequestsWaiting, Strings.MoreAreRefused, ApprovalLimits.WaitingCounts, count => UseText.Count(count), (limits, value) => limits with { MostWaiting = value }),
        ];
    }

    internal IReadOnlyList<RequestLimitRow> Rows { get; }

    /// <summary>Whether any differs from what keypaste starts with, so Reset shows.</summary>
    internal bool IsChanged => _inForce() != ApprovalLimits.Default;

    [RelayCommand]
    private void Reset() => Save(_ => ApprovalLimits.Default);

    private void Save(Func<ApprovalLimits, ApprovalLimits> change)
    {
        _save(change);

        foreach (var row in Rows)
        {
            row.Refresh();
        }

        OnPropertyChanged(nameof(IsChanged));
    }

    private RequestLimitRow Row<T>(string label, string follows, IReadOnlyList<T> values, Func<T, string> words, Func<ApprovalLimits, T, ApprovalLimits> set) =>
        new(label, follows, [.. values.Select(value => new RequestLimitChoice(words(value), limits => set(limits, value)))], _inForce, choice => Save(choice.Set));

    private static string Time(TimeSpan time) => ApprovalLimits.Describe((int)time.TotalSeconds);

    private static string Cooldown(TimeSpan time) =>
        time == TimeSpan.Zero ? Strings.DontRefuse : time == ApprovalLimits.UntilLocked ? Strings.UntilKeypasteLocks : Time(time);

    private static string Denials(int count) => count == ApprovalLimits.Never ? Strings.NeverStops : UseText.AfterDenials(count);

    private static string Cards(int count) => count switch
    {
        3 => Strings.AfterThreeInTenMinutes,
        5 => Strings.AfterFiveInTenMinutes,
        10 => Strings.AfterTenInTenMinutes,
        ApprovalLimits.Never => Strings.NeverStops,
        _ => throw new ArgumentOutOfRangeException(nameof(count)),
    };
}
