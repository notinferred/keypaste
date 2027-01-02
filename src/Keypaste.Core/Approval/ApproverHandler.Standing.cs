using Keypaste.Core.Agents;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

// How a question, or a value on its way, stands once what agents may do has changed.
public sealed partial class ApproverHandler
{
    private int _changes;

    /// <summary>Says how a question stands by the settings of now, whenever it is called.</summary>
    /// <param name="sight">What it was decided by.</param>
    /// <param name="judge">Judges it by what decides now.</param>
    /// <returns>Its standing, which stays <see cref="StandsAs.Asked"/> until something has changed.</returns>
    internal Func<Standing> StandingOf(AgentAccess sight, Func<AgentAccess, Standing> judge) => () =>
        sight.AsOf == Volatile.Read(ref _changes) ? Standing.Asked
        : TryAccess(sight.Asker, sight.Line, out var now, out var refusal) ? judge(now)
        : Standing.Refused(new LoggedAs(refusal.Method, refusal.Reason));

    /// <summary>How a request to read one field or file stands: refused once the agent can't find it, as one that isn't there.</summary>
    private Standing StandingOf(AgentAccess now, EntryName name, CredentialRequest request, Referred? referred)
    {
        var (item, field) = referred is null ? (name, Subject(request)) : (referred.Name, RequestSubject.OfField(referred.Field));

        return !CanFind(now, item, field) || (referred is not null && !Reaches(now, referred.Source))
            ? Standing.Refused(now.WhyUnseen(item, _source.Tags(item), field))
            : Standing.Of([referred is null ? Decide(now, AskedFor.Read, name, field) : DecideReference(now, AskedFor.Read, referred.Name, referred.Field, referred.Source)]);
    }

    private bool CanFind(AgentAccess now, EntryName name, RequestSubject field) =>
        now.Reach(name, _source.Tags(name)) != ExposureReach.None && (field.IsAttachment || now.Permits(name, _source.Tags(name), field.Name));

    // Nothing but a changed setting is told to what waits, so the same settings never judge a request twice.
    private void SettingsChanged()
    {
        Interlocked.Increment(ref _changes);
        _gate.SettingsChanged();
        RulesChanged?.Invoke(this, EventArgs.Empty);
    }
}
