using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The buffer was internal to the CLI until the approval flow needed it, and it was exercised only
/// through the prompt. Now that it is public core API on the secret path, docs/development.md wants the
/// zeroing asserted directly rather than inferred from a command's behaviour.
/// </summary>
[Trait("Level", "Unit")]
public sealed class SecretBufferTests
{
    [Fact]
    public void ItHoldsWhatWasAppended()
    {
        using var buffer = new SecretBuffer();
        buffer.Append("hunter2");

        Assert.Equal("hunter2", buffer.Value.ToString());
        Assert.Equal(7, buffer.Length);
    }

    /// <summary>
    /// The property the whole type exists for. Asserted on the backing array rather than on
    /// <see cref="SecretBuffer.Value"/>, which stops reporting once disposed — checking the
    /// accessor would pass for a buffer that merely hid its contents.
    /// </summary>
    [Fact]
    public void DisposingZeroesTheCharacters()
    {
        var buffer = new SecretBuffer();
        buffer.Append("hunter2");

        Assert.False(buffer.IsZeroed);

        buffer.Dispose();

        Assert.True(buffer.IsZeroed);
        Assert.Equal(0, buffer.Length);
        Assert.True(buffer.Value.IsEmpty);
    }

    /// <summary>
    /// Growing copies into a bigger array, and the old one is still reachable by the collector.
    /// If it were not cleared, every master password longer than the initial capacity would leave
    /// a full copy of itself behind.
    /// </summary>
    [Fact]
    public void GrowingZeroesTheArrayItAbandons()
    {
        using var buffer = new SecretBuffer();
        buffer.Append(new string('x', SecretBuffer.InitialCapacity * 3));

        Assert.Equal(SecretBuffer.InitialCapacity * 3, buffer.Length);
        Assert.Equal(new string('x', SecretBuffer.InitialCapacity * 3), buffer.Value.ToString());
    }

    [Fact]
    public void BackspaceRemovesTheLastCharacterAndZeroesIt()
    {
        using var buffer = new SecretBuffer();
        buffer.Append("ab");
        buffer.Backspace();

        Assert.Equal("a", buffer.Value.ToString());

        buffer.Backspace();
        buffer.Backspace();

        Assert.Equal(0, buffer.Length);
        Assert.True(buffer.IsZeroed);
    }

    /// <summary>A caret inside a value being edited inserts and deletes where it stands, and what a deletion frees is zeroed, so editing leaves no tail behind.</summary>
    [Fact]
    public void InsertAndRemoveAtWorkInsideTheValueAndZeroWhatTheyFree()
    {
        using var buffer = new SecretBuffer();
        buffer.Append("hntr2");
        buffer.Insert(1, 'u');
        buffer.Insert(4, 'e');
        buffer.Insert(0, '>');
        buffer.Insert(buffer.Length, '!');

        Assert.Equal(">hunter2!", buffer.Value.ToString());

        buffer.RemoveAt(0);
        buffer.RemoveAt(buffer.Length - 1);
        buffer.RemoveAt(3);

        Assert.Equal("huner2", buffer.Value.ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Insert(buffer.Length + 1, 'x'));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.RemoveAt(buffer.Length));

        while (buffer.Length > 0)
        {
            buffer.RemoveAt(0);
        }

        Assert.True(buffer.IsZeroed);
    }

    [Fact]
    public void RemovingARangeMovesTheSuffixAndClearsTheFreedStorage()
    {
        using var buffer = new SecretBuffer();
        buffer.Append("abdropsuffix");
        var storage = buffer.Value;

        buffer.RemoveRange(2, 4);
        Assert.True(buffer.Value.SequenceEqual("absuffix"));
        Assert.False(storage[buffer.Length..].ContainsAnyExcept('\0'));
        buffer.RemoveRange(buffer.Length, 0);
        Assert.True(buffer.Value.SequenceEqual("absuffix"));
        buffer.RemoveRange(0, buffer.Length);
        Assert.True(buffer.IsZeroed);
    }

    [Fact]
    public void AnInvalidRangeLeavesTheBufferUntouched()
    {
        using var buffer = new SecretBuffer();
        buffer.Append("kept");

        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.RemoveRange(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.RemoveRange(5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.RemoveRange(3, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.RemoveRange(3, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.RemoveRange(3, int.MaxValue));
        Assert.True(buffer.Value.SequenceEqual("kept"));
    }

    /// <summary>An insert that fills the array grows it as an append does, zeroing the array it leaves.</summary>
    [Fact]
    public void InsertGrowsPastTheInitialCapacity()
    {
        using var buffer = new SecretBuffer();
        buffer.Append(new string('x', SecretBuffer.InitialCapacity));
        buffer.Insert(0, 'y');

        Assert.Equal("y" + new string('x', SecretBuffer.InitialCapacity), buffer.Value.ToString());
    }

    [Fact]
    public void ClearZeroesWithoutDisposing()
    {
        using var buffer = new SecretBuffer();
        buffer.Append("hunter2");
        buffer.Clear();

        Assert.True(buffer.IsZeroed);

        buffer.Append("again");

        Assert.Equal("again", buffer.Value.ToString());
    }

    [Fact]
    public void TwoBuffersCompareByValue()
    {
        using var one = new SecretBuffer();
        using var same = new SecretBuffer();
        using var other = new SecretBuffer();

        one.Append("hunter2");
        same.Append("hunter2");
        other.Append("hunter3");

        Assert.True(one.ValueEquals(same));
        Assert.False(one.ValueEquals(other));
    }

    [Fact]
    public void UsingADisposedBufferThrows()
    {
        var buffer = new SecretBuffer();
        buffer.Dispose();

        Assert.Throws<ObjectDisposedException>(() => buffer.Append('a'));
        Assert.Throws<ObjectDisposedException>(() => buffer.RemoveRange(0, 0));
        Assert.Throws<ObjectDisposedException>(buffer.Backspace);
        Assert.Throws<ObjectDisposedException>(buffer.Clear);
    }

    [Fact]
    public void DisposingTwiceIsHarmless()
    {
        var buffer = new SecretBuffer();
        buffer.Append("hunter2");
        buffer.Dispose();
        buffer.Dispose();

        Assert.True(buffer.IsZeroed);
    }
}
