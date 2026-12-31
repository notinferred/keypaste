using Keypaste.Core.Ownership;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The parts of a terminal's file, one file at a time, held until an edit on its own connection takes them: only a whole file
/// sent in order under the same unlock is handed over, anything else is zeroed and released, and a second connection's file
/// waits its turn.
/// </summary>
[Trait("Level", "Unit")]
public sealed class AttachmentStagingTests
{
    private const string _connection = "conn-1";
    private const string _session = "session-one";

    private readonly AttachmentStaging _staging = new();

    private static AttachmentPartRequest Part(int total, int offset, int length, byte fill = 7) =>
        new(total, offset, Enumerable.Repeat(fill, length).ToArray());

    [Fact]
    public void A_file_sent_whole_and_in_order_is_handed_to_its_edit_once()
    {
        Assert.Equal(new AttachmentPartReply(true, 4, string.Empty), _staging.Add(_connection, _session, Part(6, 0, 4, fill: 1)));
        Assert.Equal(new AttachmentPartReply(true, 6, string.Empty), _staging.Add(_connection, _session, Part(6, 4, 2, fill: 2)));

        Assert.Equal(new byte[] { 1, 1, 1, 1, 2, 2 }, _staging.Take(_connection, _session));
        Assert.Equal(0, _staging.Held);
        Assert.Empty(_staging.Take(_connection, _session));
    }

    [Fact]
    public void A_part_out_of_order_is_refused_and_releases_what_was_held()
    {
        _staging.Add(_connection, _session, Part(6, 0, 2));

        var refused = _staging.Add(_connection, _session, Part(6, 4, 2));

        Assert.False(refused.Accepted);
        Assert.Equal(0, refused.Received);
        Assert.Equal(0, _staging.Held);
        Assert.False(_staging.Add(_connection, _session, Part(6, 2, 2)).Accepted);
    }

    [Fact]
    public void A_file_sent_in_part_or_under_another_unlock_hands_its_edit_nothing()
    {
        _staging.Add(_connection, _session, Part(6, 0, 4));
        Assert.Empty(_staging.Take(_connection, _session));

        _staging.Add(_connection, _session, Part(4, 0, 4));
        Assert.Empty(_staging.Take(_connection, "session-two"));

        _staging.Add(_connection, _session, Part(8, 0, 4));
        Assert.False(_staging.Add(_connection, "session-two", Part(8, 4, 4)).Accepted);
        Assert.Equal(0, _staging.Held);
    }

    [Fact]
    public void A_second_connections_file_is_refused_while_the_first_is_held_and_taken_once_it_is_gone()
    {
        _staging.Add(_connection, _session, Part(2, 0, 2, fill: 1));

        var refused = _staging.Add("conn-2", _session, Part(2, 0, 2, fill: 2));

        Assert.False(refused.Accepted);
        Assert.Contains("another file is being sent", refused.Reason, StringComparison.Ordinal);
        Assert.Equal(1, _staging.Held);

        _staging.Discard("conn-2");
        Assert.Equal(1, _staging.Held);

        _staging.Discard(_connection);
        Assert.True(_staging.Add("conn-2", _session, Part(2, 0, 2, fill: 2)).Accepted);
        Assert.Equal(new byte[] { 2, 2 }, _staging.Take("conn-2", _session));
    }

    [Fact]
    public void A_file_that_received_nothing_for_30_seconds_gives_way_to_a_new_first_part()
    {
        var clock = new ManualClock();
        var staging = new AttachmentStaging(clock);
        staging.Add(_connection, _session, Part(4, 0, 2, fill: 1));

        clock.Advance(AttachmentStaging.Stalled - TimeSpan.FromSeconds(1));
        Assert.False(staging.Add("conn-2", _session, Part(2, 0, 2, fill: 2)).Accepted);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(staging.Add("conn-2", _session, Part(2, 1, 1, fill: 2)).Accepted);
        Assert.True(staging.Add("conn-2", _session, Part(2, 0, 2, fill: 2)).Accepted);

        Assert.Empty(staging.Take(_connection, _session));
        Assert.Equal(new byte[] { 2, 2 }, staging.Take("conn-2", _session));
    }

    [Fact]
    public void An_edit_on_another_connection_takes_nothing_and_leaves_the_file_with_its_sender()
    {
        _staging.Add(_connection, _session, Part(2, 0, 2, fill: 1));

        Assert.Empty(_staging.Take("conn-2", _session));
        Assert.Equal(new byte[] { 1, 1 }, _staging.Take(_connection, _session));
    }

    [Fact]
    public void A_file_grown_part_by_part_is_taken_whole_at_exactly_its_length()
    {
        _staging.Add(_connection, _session, Part(7, 0, 3, fill: 1));
        _staging.Add(_connection, _session, Part(7, 3, 3, fill: 2));
        _staging.Add(_connection, _session, Part(7, 6, 1, fill: 3));

        Assert.Equal(new byte[] { 1, 1, 1, 2, 2, 2, 3 }, _staging.Take(_connection, _session));
    }

    [Fact]
    public void A_new_first_part_starts_the_file_again()
    {
        _staging.Add(_connection, _session, Part(4, 0, 2, fill: 1));
        _staging.Add(_connection, _session, Part(2, 0, 2, fill: 3));

        Assert.Equal(new byte[] { 3, 3 }, _staging.Take(_connection, _session));
    }
}
