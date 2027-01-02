using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One limit on agents' requests: what it is, what follows from it, and the menu of its choices.</summary>
internal sealed class RequestLimitRow : ObservableObject
{
    private readonly Func<ApprovalLimits> _inForce;
    private readonly Action<RequestLimitChoice> _choose;

    /// <param name="label">What it limits.</param>
    /// <param name="follows">What follows from it.</param>
    /// <param name="choices">Its choices, the least first.</param>
    /// <param name="inForce">The limits now.</param>
    /// <param name="choose">Takes a choice, and then has every row read what is in force.</param>
    internal RequestLimitRow(string label, string follows, IReadOnlyList<RequestLimitChoice> choices, Func<ApprovalLimits> inForce, Action<RequestLimitChoice> choose) =>
        (Label, Follows, Choices, _inForce, _choose) = (label, follows, choices, inForce, choose);

    internal string Label { get; }

    internal string Follows { get; }

    internal IReadOnlyList<RequestLimitChoice> Choices { get; }

    /// <summary>The choice in force, which is the one that changes nothing.</summary>
    internal RequestLimitChoice Chosen
    {
        get => Choices.First(choice => choice.Set(_inForce()) == _inForce());
        set
        {
            if (value is not null && value != Chosen)
            {
                _choose(value);
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(Chosen));
}
