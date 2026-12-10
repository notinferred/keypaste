using System.Diagnostics;
using System.Globalization;
using System.Text;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The env message on the owner's endpoint: a whole set on the one reply that releases it, and
/// nothing on any other.
/// </summary>
[Trait("Level", "Process")]
public sealed class ApproverEnvProtocolTests
{
    private const string _value = "sk_live_env_protocol_sentinel";

    [Fact]
    public void A_request_round_trips_with_its_command_as_arguments()
    {
        var sent = new EnvRequest("billing", ["npm", "run", "a b", "\"quoted\""], "/home/me/billing") { Vault = "/v.kdbx", Session = "s1" };

        Assert.Equal(ApproverMessageKind.EnvProfile, ApproverProtocol.KindOf(ApproverProtocol.Encode(sent)));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent), out EnvRequest? request));

        Assert.Equal("billing", request.Project);
        Assert.Equal("dev", request.Profile);
        Assert.Equal(sent.Command, request.Command);
        Assert.Equal("/home/me/billing", request.Directory);
        Assert.Equal("/v.kdbx", request.Vault);
        Assert.Equal("s1", request.Session);
    }

    [Fact]
    public void A_released_set_round_trips_whole_and_its_description_holds_no_value()
    {
        var reply = new EnvReply(EnvResolved.Released("billing", [new EnvVariable("A", _value), new EnvVariable("EMPTY", string.Empty)]), string.Empty);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out EnvReply? decoded));

        Assert.Equal(EnvOutcome.Resolved, decoded.Set.Outcome);
        Assert.Equal([new EnvVariable("A", _value), new EnvVariable("EMPTY", string.Empty)], decoded.Set.Variables);
        Assert.DoesNotContain(_value, reply.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_value, decoded.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_refusal_round_trips_its_problems_and_words()
    {
        var reply = new EnvReply(
            EnvResolved.Refused("billing", EnvOutcome.Unusable, [new EnvProblem("OLD", "expired 2020-01-02 03:04:05Z")]),
            "cannot be used");

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out EnvReply? decoded));

        Assert.Equal(EnvOutcome.Unusable, decoded.Set.Outcome);
        Assert.Equal([new EnvProblem("OLD", "expired 2020-01-02 03:04:05Z")], decoded.Set.Problems);
        Assert.Empty(decoded.Set.Variables);
        Assert.Equal("cannot be used", decoded.Reason);
    }

    /// <summary>A set travels in a reply of its own bound, so one far past a listing's or a credential's frame arrives whole.</summary>
    [Fact]
    public void A_set_of_a_mebibyte_round_trips_whole()
    {
        var certificate = new string('c', 1024 * 1024);
        var reply = new EnvReply(EnvResolved.Released("billing", [new EnvVariable("A", _value), new EnvVariable("CERTIFICATE", certificate)]), string.Empty);

        var frame = ApproverProtocol.Encode(reply);

        Assert.True(frame.Length > MessageFramer.MaximumPayloadBytes);
        Assert.True(ApproverProtocol.TryDecode(frame, out EnvReply? decoded));
        Assert.Equal(EnvOutcome.Resolved, decoded.Set.Outcome);
        Assert.Equal([new EnvVariable("A", _value), new EnvVariable("CERTIFICATE", certificate)], decoded.Set.Variables);
    }

    /// <summary>
    /// The env reply's bound carries any set macOS can start a program with: a value as long as
    /// <c>execve</c> takes arguments and environment together, of the character that escapes to six bytes.
    /// </summary>
    [Fact]
    public void On_macOS_a_value_of_ARG_MAX_characters_that_escape_to_six_bytes_each_fits_one_reply()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("The bound is sized to macOS's ARG_MAX.");
            return;
        }

        var start = new ProcessStartInfo("/usr/bin/getconf") { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("ARG_MAX");
        using var getconf = Process.Start(start)!;
        var argMax = int.Parse(getconf.StandardOutput.ReadToEnd().Trim(), CultureInfo.InvariantCulture);
        getconf.WaitForExit();

        var reply = new EnvReply(EnvResolved.Released("billing", [new EnvVariable("CERTIFICATE", new string('+', argMax))]), string.Empty);

        Assert.Equal(0, getconf.ExitCode);
        Assert.True(ApproverProtocol.Fits(reply));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out EnvReply? decoded));
        Assert.Equal(EnvOutcome.Resolved, decoded.Set.Outcome);
    }

    [Fact]
    public void A_set_too_large_for_one_frame_is_refused_whole_rather_than_trimmed()
    {
        var huge = new string('x', ApproverWire.MaximumEnvReplyFrameBytes);
        var reply = new EnvReply(EnvResolved.Released("billing", [new EnvVariable("A", _value), new EnvVariable("B", huge)]), string.Empty);

        var frame = ApproverProtocol.Encode(reply);

        Assert.False(ApproverProtocol.Fits(reply));
        Assert.True(frame.Length <= MessageFramer.MaximumPayloadBytes);
        Assert.DoesNotContain(_value, Encoding.UTF8.GetString(frame), StringComparison.Ordinal);
        Assert.True(ApproverProtocol.TryDecode(frame, out EnvReply? decoded));
        Assert.Equal(EnvOutcome.TooLarge, decoded.Set.Outcome);
        Assert.Empty(decoded.Set.Variables);
    }

    private const string _released = """{"kind":"env","project":"p","outcome":0,"reason":"","problems":[],"variables":[{"key":"A","value":"v"}]}""";
    private const string _refused = """{"kind":"env","project":"p","outcome":7,"reason":"no","problems":[]}""";

    /// <summary>A reply that refuses and carries values, releases with problems or no list, or carries a malformed warning, is not a release.</summary>
    /// <remarks>Each row is <see cref="_released"/> or <see cref="_refused"/>, which decode, with one defect.</remarks>
    [Theory]
    [InlineData("""{"kind":"env","project":"p","outcome":7,"reason":"no","problems":[],"variables":[{"key":"A","value":"v"}]}""")]
    [InlineData("""{"kind":"env","project":"p","outcome":0,"reason":"","problems":[{"key":"A","reason":"r"}],"variables":[{"key":"A","value":"v"}]}""")]
    [InlineData("""{"kind":"env","project":"p","outcome":0,"reason":"","problems":[]}""")]
    [InlineData("""{"kind":"env","project":"p","outcome":99,"reason":"no","problems":[]}""")]
    [InlineData("""{"kind":"env","project":"p","outcome":0,"reason":"","problems":[],"variables":[{"key":"A"}]}""")]
    [InlineData("""{"kind":"env","project":"p","outcome":0,"reason":"","problems":[],"variables":[{"key":"A","value":"v"}],"warnings":{}}""")]
    [InlineData("""{"kind":"env","project":"p","outcome":7,"reason":"no","problems":[],"warnings":[{"name":"A","reason":"r"}]}""")]
    [InlineData("""{"kind":"env","project":"p","outcome":7,"reason":"no","problems":[],"warnings":[{"name":"A","reference":"kp://p/dev/A","reason":"r","rewrite":1}]}""")]
    public void A_malformed_reply_is_refused(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_released), out EnvReply? _));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_refused), out EnvReply? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out EnvReply? reply));
        Assert.Null(reply);
    }

    private const string _devRequest = """{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev"}""";

    /// <summary>Each row is <see cref="_devRequest"/>, which decodes, with one defect.</summary>
    [Theory]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":"npm start","directory":"/d","profile":"dev"}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","project":"p","command":["npm"],"directory":"/d","profile":"dev"}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm",1],"directory":"/d","profile":"dev"}""")]
    public void A_malformed_request_is_refused(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_devRequest), out EnvRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out EnvRequest? request));
        Assert.Null(request);
    }

    [Fact]
    public void ADevWholeSetRequest_IsEnvProfileNamingDev()
    {
        var request = new EnvRequest("billing", ["npm", "start"], "/d") { Vault = "/v", Session = "s" };

        Assert.Equal(
            """{"v":2,"kind":"env-profile","vault":"/v","session":"s","project":"billing","command":["npm","start"],"directory":"/d","profile":"dev"}""",
            Encoding.UTF8.GetString(ApproverProtocol.Encode(request)));
    }

    [Fact]
    public void AProfileRequest_IsEnvProfile()
    {
        var sent = new EnvRequest("billing", ["npm"], "/d") { Vault = "/v", Session = "s", Profile = "staging" };
        var frame = ApproverProtocol.Encode(sent);

        Assert.Equal(ApproverMessageKind.EnvProfile, ApproverProtocol.KindOf(frame));
        Assert.True(ApproverProtocol.TryDecode(frame, out EnvRequest? request));
        Assert.Equal("staging", request.Profile);
        Assert.Null(request.Keys);
        Assert.Null(request.FileLines);
        Assert.Equal("billing", request.Project);
    }

    [Fact]
    public void AKeysSubset_IsEnvProfile()
    {
        var sent = new EnvRequest("billing", ["npm"], "/d")
        {
            Vault = "/v",
            Session = "s",
            Keys = ["B", "A"],
            FileLines = ["DB ← B", "PROXY=http://p"],
        };
        var frame = ApproverProtocol.Encode(sent);

        Assert.Equal(ApproverMessageKind.EnvProfile, ApproverProtocol.KindOf(frame));
        Assert.True(ApproverProtocol.TryDecode(frame, out EnvRequest? request));
        Assert.Equal("dev", request.Profile);
        Assert.Equal(["B", "A"], request.Keys);
        Assert.Equal(["DB ← B", "PROXY=http://p"], request.FileLines);
    }

    /// <summary>Each key's variable ID travels in the keys' order, a key without one as none, and a request from a runner sending none decodes with none.</summary>
    [Fact]
    public void A_requests_ids_round_trip_beside_its_keys_and_an_older_request_without_them_decodes_by_name()
    {
        var sent = new EnvRequest("billing", ["npm"], "/d") { Vault = "/v", Session = "s", Keys = ["B", "A"], Ids = ["r7bw2kna", null] };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent), out EnvRequest? request));
        Assert.Equal(["B", "A"], request.Keys);
        Assert.Equal(["r7bw2kna", null], request.Ids);

        Assert.True(ApproverProtocol.TryDecode(
            ApproverFrame.Versioned("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["A"]}"""),
            out EnvRequest? older));
        Assert.Equal(["A"], older.Keys);
        Assert.Null(older.Ids);
    }

    /// <summary>Each row is a request naming one key, which decodes with <c>"ids":["r7bw2kna"]</c>, with IDs it cannot pair with its keys or that are no ID.</summary>
    [Theory]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","ids":["r7bw2kna"]}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["A"],"ids":[]}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["A"],"ids":["r7bw2kna","abcdefgh"]}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["A"],"ids":["R7BW2KNA"]}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["A"],"ids":[null]}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["A"],"ids":"r7bw2kna"}""")]
    public void A_request_whose_ids_do_not_pair_with_its_keys_is_rejected(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverFrame.Versioned("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["A"],"ids":["r7bw2kna"]}"""),
            out EnvRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out EnvRequest? request));
        Assert.Null(request);
    }

    /// <summary>A reply's warnings about its references travel with a release and with a refusal, and a reply from an owner sending none decodes with none.</summary>
    [Fact]
    public void A_replys_warnings_round_trip_and_an_older_reply_without_them_decodes_with_none()
    {
        EnvReferenceWarning[] warnings =
        [
            new("TOKEN", "kp://billing/dev/TOKEN?id=r7bw2kna", "its variable is now billing/API_TOKEN", "kp://billing/dev/API_TOKEN?id=r7bw2kna"),
            new("DB", "kp://billing/dev/DB?id=zzzzzzzz", "its ID zzzzzzzz names no variable in this vault, so it was resolved by its name", null),
        ];
        var released = new EnvReply(EnvResolved.Released("billing", [new EnvVariable("TOKEN", _value)]).WithWarnings(warnings), string.Empty);
        var refused = new EnvReply(EnvResolved.Refused("billing", EnvOutcome.Unusable, [new EnvProblem("A", "was removed")]).WithWarnings(warnings), "no");

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(released), out EnvReply? decoded));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(refused), out EnvReply? decodedRefusal));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_released), out EnvReply? older));

        Assert.Equal(warnings, decoded.Set.Warnings);
        Assert.Equal(warnings, decodedRefusal.Set.Warnings);
        Assert.Empty(older.Set.Warnings);
    }

    /// <summary>The reply's kind is no request: an owner answers a request only as <c>env-profile</c>, as in <see cref="_devRequest"/>.</summary>
    [Theory]
    [InlineData("""{"kind":"env","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d"}""")]
    [InlineData("""{"kind":"env","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev"}""")]
    public void AnEnvFrame_IsNoRequest(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_devRequest), out EnvRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out EnvRequest? request));
        Assert.Null(request);
    }

    /// <summary>Each row is <see cref="_devRequest"/>, or it naming keys and file lines, which decode, with one defect.</summary>
    [Theory]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d"}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"Prod"}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":1}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["BAD-KEY"]}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":"A"}""")]
    [InlineData("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","file_lines":[1]}""")]
    public void AnEnvProfileFrameWithABadProfileOrKey_IsRejected(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_devRequest), out EnvRequest? _));
        Assert.True(ApproverProtocol.TryDecode(
            ApproverFrame.Versioned("""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","keys":["A"],"file_lines":["A=1"]}"""),
            out EnvRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out EnvRequest? request));
        Assert.Null(request);
    }

    [Fact]
    public void An_env_profile_frame_past_its_bounds_is_rejected()
    {
        var sent = new EnvRequest("p", ["npm"], "/d") { Keys = [.. Enumerable.Repeat("A", ApproverWire.MaximumEnvListLength + 1)] };
        var longLine = new EnvRequest("p", ["npm"], "/d") { FileLines = [new string('x', ApproverWire.MaximumFileLineLength + 1)] };

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent), out EnvRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(longLine), out EnvRequest? _));
    }

    /// <summary>A launch pass travels with the request it was issued for, and a request without one says none.</summary>
    [Fact]
    public void A_launch_pass_round_trips_and_its_absence_decodes_as_none()
    {
        var pass = new string('A', 20) + "-_" + new string('z', 21);
        var sent = new EnvRequest("billing", ["/bin/sh", "-c", "exec \"${SHELL:-/bin/sh}\"", "keypaste"], "/d") { Vault = "/v", Session = "s", Launch = pass };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent), out EnvRequest? launched));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent with { Launch = null }), out EnvRequest? asked));

        Assert.Equal(pass, launched.Launch);
        Assert.Equal(sent.Command, launched.Command);
        Assert.Null(asked.Launch);
        Assert.DoesNotContain(pass, sent.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(pass, launched.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A pass of any other shape is no request, so an empty or broken one never decodes as a request to ask about.</summary>
    [Theory]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("43")]
    [InlineData("\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"")]
    [InlineData("\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"")]
    [InlineData("\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+\"")]
    [InlineData("\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\"")]
    [InlineData("\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAé\"")]
    public void A_malformed_launch_pass_is_refused_at_decode(string launch)
    {
        Assert.True(ApproverProtocol.TryDecode(Launching("\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA-_\""), out EnvRequest? _));

        Assert.False(ApproverProtocol.TryDecode(Launching(launch), out EnvRequest? request));
        Assert.Null(request);

        static byte[] Launching(string pass) =>
            ApproverFrame.Versioned($$"""{"kind":"env-profile","vault":"/v","session":"s","project":"p","command":["npm"],"directory":"/d","profile":"dev","launch":{{pass}}}""");
    }

    [Fact]
    public void TheReplyCarriesTheProfile()
    {
        var released = new EnvReply(EnvResolved.Refused("billing", EnvOutcome.Declined, profile: "staging"), "no");
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(released), out EnvReply? refused));
        Assert.Equal("staging", refused.Set.Profile);

        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_released), out EnvReply? old));
        Assert.Equal("dev", old.Set.Profile);

        var huge = new EnvReply(EnvResolved.Refused("billing", EnvOutcome.Unusable, [new EnvProblem("A", new string('x', ApproverWire.MaximumEnvReplyFrameBytes))], "prod"), string.Empty);
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(huge), out EnvReply? tooLarge));
        Assert.Equal(EnvOutcome.TooLarge, tooLarge.Set.Outcome);
        Assert.Equal("prod", tooLarge.Set.Profile);
    }
}
