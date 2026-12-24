using System.Runtime.InteropServices;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>What macOS says started the app, read from events made as macOS makes them. That a real login's event says so shows only on a Mac one logs in to.</summary>
[Trait("Level", "Unit")]
public sealed class MacStartTests
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";

    [Fact]
    public void Only_an_event_marked_as_a_login_items_is_a_start_at_login()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only macOS has it");
        _ = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");

        Assert.Equal(StartedBy.Unknown, MacStart.Read(0));
        Assert.Equal(StartedBy.Open, MacStart.Read(Opened(null)));
        Assert.Equal(StartedBy.Open, MacStart.Read(Opened(Code("svit"))));
        Assert.Equal(StartedBy.Login, MacStart.Read(Opened(MacStart.StartedAsLoginItem)));
    }

    [Fact]
    public void Apples_names_are_these_codes()
    {
        Assert.Equal(MacStart.StartDetail, Code("prdt"));
        Assert.Equal(MacStart.StartedAsLoginItem, Code("lgit"));
    }

    private static uint Code(string letters) => letters.Aggregate(0u, (code, letter) => (code << 8) | letter);

    private static nint Opened(uint? detail)
    {
        var descriptor = Class("NSAppleEventDescriptor");
        var opened = Send(descriptor, Selector("appleEventWithEventClass:eventID:targetDescriptor:returnID:transactionID:"), Code("aevt"), Code("oapp"), 0, -1, 0);

        if (detail is { } code)
        {
            Send(opened, Selector("setParamDescriptor:forKeyword:"), Send(descriptor, Selector("descriptorWithEnumCode:"), code), MacStart.StartDetail);
        }

        return opened;
    }

    [DllImport(_objc, EntryPoint = "objc_getClass", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Class(string name);

    [DllImport(_objc, EntryPoint = "sel_registerName", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Selector(string name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, uint code);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, nint value, uint keyword);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, uint kind, uint id, nint target, short answer, int transaction);
}
