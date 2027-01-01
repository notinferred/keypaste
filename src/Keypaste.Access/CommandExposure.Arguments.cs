using System.Buffers;

namespace Keypaste.Access;

public sealed partial class CommandExposure
{
    private static readonly SearchValues<char> _host = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._:[]");

    private static readonly HashSet<string> _takesAfterI = [.. Names("ssh scp sftp nc ncat netcat wget")];
    private static readonly HashSet<string> _takesBareHost = [.. Names("ftp ssh curl wget")];

    // A file of values, or the one Linux shows a program's own environment as.
    private static bool EnvFile(Word word)
    {
        var text = word.Text.AsSpan();
        if (text.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        var path = text[(text.LastIndexOfAny("@=") + 1)..];
        if (path.StartsWith("/proc/", StringComparison.Ordinal) && path.EndsWith("/environ", StringComparison.Ordinal))
        {
            return true;
        }

        var file = path[(path.LastIndexOfAny("/\\") + 1)..];
        if (file.EndsWith(".env", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (file.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
        {
            var suffix = file[(file.LastIndexOf('.') + 1)..];
            return suffix.Length > 0 && suffix is not ("example" or "sample" or "template" or "dist" or "defaults" or "keypaste");
        }

        if (!word.Pattern || file is not ['.', ..])
        {
            return false;
        }

        // Only five prefix lengths are possible, however many stars the pattern contains.
        const string target = ".env";
        Span<bool> matches = [true, false, false, false, false];
        foreach (var c in file)
        {
            if (c == '*')
            {
                for (var i = 1; i <= target.Length; i++)
                {
                    matches[i] |= matches[i - 1];
                }
            }
            else
            {
                for (var i = target.Length; i > 0; i--)
                {
                    matches[i] = matches[i - 1] && (c == '?' || c == target[i - 1]);
                }

                matches[0] = false;
            }
        }

        return matches[^1];
    }

    private static string? Address(string program, List<Word> words, int start)
    {
        var remoteFile = program is "scp" or "sftp";
        var socket = program is "nc" or "ncat" or "netcat" or "telnet";
        string? bare = null;
        string? port = null;
        for (var i = start; i < words.Count; i++)
        {
            var value = words[i].Text;
            if (remoteFile && value == "-P" && i + 1 < words.Count)
            {
                var number = words[++i].Text;
                port = number.Length > 0 && number.All(char.IsAsciiDigit) ? number : null;
                continue;
            }

            if (value is "-H" or "--header" or "-d" or "--data" or "--data-binary" or "--data-raw" or "--data-urlencode"
                or "-F" or "--form" or "-T" or "--upload-file" or "--post-file" or "-u" or "--user" or "-X" or "--request"
                or "-o" or "--output" or "-w" or "-p" or "-P" or "-InFile" or "-Body" or "-Headers" or "--connect-timeout"
                || (value == "-i" && _takesAfterI.Contains(program)))
            {
                i++;
                continue;
            }

            var address = value.AsSpan();
            if (address.StartsWith("--url=", StringComparison.Ordinal))
            {
                address = address[6..];
            }
            else if (address is [] or ['-' or '@', ..])
            {
                continue;
            }

            var scheme = address.IndexOf("://", StringComparison.Ordinal);
            if (scheme > 0)
            {
                address = address[(scheme + 3)..];
            }
            else if (remoteFile)
            {
                var colon = address.LastIndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }

                address = address[..colon];
            }
            else if ((!socket && !_takesBareHost.Contains(program)) || EnvFile(words[i]))
            {
                continue;
            }

            // A URL can itself contain a password, a token in its path or a query bearing the value.
            var end = address.IndexOfAny('/', '?', '#');
            var authority = end < 0 ? address : address[..end];
            var host = authority[(authority.LastIndexOf('@') + 1)..];
            if (host.IsEmpty || host.ContainsAnyExcept(_host))
            {
                return null;
            }

            if (socket && i + 1 < words.Count && words[i + 1].Text is { Length: > 0 } numberAfterHost && numberAfterHost.All(char.IsAsciiDigit))
            {
                port = numberAfterHost;
            }

            if (scheme > 0 || remoteFile || socket || program is "ftp" or "ssh")
            {
                return port is null ? host.ToString() : string.Concat(host, ":", port);
            }

            // Prefer an explicit URL to a bare word that could be an option's argument.
            if (host.Contains('.') || host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase))
            {
                bare ??= host.ToString();
            }
        }

        return bare;
    }
}
