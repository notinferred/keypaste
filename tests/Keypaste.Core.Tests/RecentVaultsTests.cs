using Keypaste.Core.Recent;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What the recent-vaults list promises: it round-trips, it forgets on request, and a file it
/// cannot read costs a shortcut rather than the file.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RecentVaultsTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "keypaste-recent-tests", Guid.NewGuid().ToString("n"));

    private string RecentFile => Path.Combine(_directory, "recent.toml");

    public RecentVaultsTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void An_absent_file_reads_as_an_empty_list() =>
        Assert.Empty(RecentVaults.Load(RecentFile));

    [Fact]
    public void It_round_trips()
    {
        var when = new DateTimeOffset(2026, 7, 28, 9, 12, 44, TimeSpan.Zero);
        var vault = Path.Combine(_directory, "personal.kdbx");

        Assert.True(RecentVaults.Save(RecentFile, [new RecentVault(vault, when)]));

        var read = RecentVaults.Load(RecentFile);

        var only = Assert.Single(read);
        Assert.Equal(Path.GetFullPath(vault), only.Path);
        Assert.Equal(when, only.OpenedAt);
    }

    [Fact]
    public void The_hardware_key_slot_a_vault_opened_with_round_trips_and_nothing_else_about_it_is_kept()
    {
        var vault = Path.Combine(_directory, "personal.kdbx");

        RecentVaults.Save(RecentFile, RecentVaults.Remember([], vault, DateTimeOffset.UtcNow, hardwareKeySlot: 2));

        Assert.Equal(2, Assert.Single(RecentVaults.Load(RecentFile)).HardwareKeySlot);
        Assert.Contains("hardware_key_slot = 2", File.ReadAllText(RecentFile), StringComparison.Ordinal);
    }

    [Fact]
    public void A_slot_that_is_not_one_or_two_is_forgotten_and_the_vault_kept()
    {
        var vault = RecentVaults.Portable(Path.Combine(_directory, "personal.kdbx"));
        File.WriteAllText(RecentFile, $"[[vault]]\npath = \"{vault}\"\nhardware_key_slot = 3\n");

        var only = Assert.Single(RecentVaults.Load(RecentFile));
        Assert.Null(only.HardwareKeySlot);
    }

    /// <summary>
    /// The reason paths are written with forward slashes: the parser refuses a backslash, and that
    /// refusal is a property of the policy file worth keeping.
    /// </summary>
    [Fact]
    public void The_file_it_writes_contains_no_backslash()
    {
        var vault = Path.Combine(_directory, "personal.kdbx");
        RecentVaults.Save(RecentFile, [new RecentVault(vault, DateTimeOffset.UtcNow)]);

        var text = File.ReadAllText(RecentFile);

        Assert.DoesNotContain('\\', text);
        Assert.Contains("personal.kdbx", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Opening_the_same_vault_again_moves_it_to_the_front_without_duplicating()
    {
        var first = Path.Combine(_directory, "one.kdbx");
        var second = Path.Combine(_directory, "two.kdbx");
        var now = DateTimeOffset.UtcNow;

        var list = RecentVaults.Remember([], first, now);
        list = RecentVaults.Remember(list, second, now.AddMinutes(1));
        list = RecentVaults.Remember(list, first, now.AddMinutes(2));

        Assert.Equal(2, list.Count);
        Assert.Equal(Path.GetFullPath(first), list[0].Path);
        Assert.Equal(Path.GetFullPath(second), list[1].Path);
    }

    [Fact]
    public void The_cap_drops_the_oldest()
    {
        IReadOnlyList<RecentVault> list = [];
        var now = DateTimeOffset.UtcNow;

        for (var i = 0; i < RecentVaults.Capacity + 5; i++)
        {
            list = RecentVaults.Remember(list, Path.Combine(_directory, $"v{i}.kdbx"), now.AddMinutes(i));
        }

        Assert.Equal(RecentVaults.Capacity, list.Count);
        Assert.Equal(Path.GetFullPath(Path.Combine(_directory, $"v{RecentVaults.Capacity + 4}.kdbx")), list[0].Path);
        Assert.DoesNotContain(list, v => v.Path.EndsWith("v0.kdbx", StringComparison.Ordinal));
    }

    [Fact]
    public void Forgetting_removes_exactly_one()
    {
        var first = Path.Combine(_directory, "one.kdbx");
        var second = Path.Combine(_directory, "two.kdbx");
        var now = DateTimeOffset.UtcNow;

        var list = RecentVaults.Remember(RecentVaults.Remember([], first, now), second, now);
        list = RecentVaults.Forget(list, first);

        var only = Assert.Single(list);
        Assert.Equal(Path.GetFullPath(second), only.Path);
    }

    /// <summary>
    /// Fail closed, and do not clobber. A file somebody is part-way through editing by hand must
    /// survive being read.
    /// </summary>
    [Fact]
    public void A_malformed_file_reads_as_empty_and_is_left_alone()
    {
        const string Broken = "[[vault]]\nthis is not a pair at all\n";
        File.WriteAllText(RecentFile, Broken);

        Assert.Empty(RecentVaults.Load(RecentFile));
        Assert.Equal(Broken, File.ReadAllText(RecentFile));
    }

    [Fact]
    public void TryLoad_names_the_line_a_malformed_file_goes_wrong_on_and_says_nothing_of_an_absent_or_good_one()
    {
        Assert.True(RecentVaults.TryLoad(RecentFile, out var nothing, out var absent));
        Assert.Empty(nothing);
        Assert.Empty(absent);

        File.WriteAllText(RecentFile, "[[vault]]\nthis is not a pair at all\n");

        Assert.False(RecentVaults.TryLoad(RecentFile, out var vaults, out var problem));
        Assert.StartsWith("line 2: ", problem, StringComparison.Ordinal);
        Assert.Empty(vaults);

        var vault = Path.Combine(_directory, "personal.kdbx");
        RecentVaults.Save(RecentFile, RecentVaults.Remember([], vault, DateTimeOffset.UtcNow));

        Assert.True(RecentVaults.TryLoad(RecentFile, out var read, out var none));
        Assert.Empty(none);
        Assert.Equal(Path.GetFullPath(vault), Assert.Single(read).Path);
    }

    [Fact]
    public void TryLoad_says_why_a_file_it_cannot_open_could_not_be_read()
    {
        Directory.CreateDirectory(RecentFile);

        Assert.False(RecentVaults.TryLoad(RecentFile, out var vaults, out var problem));
        Assert.Empty(vaults);
        Assert.NotEmpty(problem);
    }

    /// <summary>
    /// One unreadable section is skipped rather than voiding the file. A policy file is used whole
    /// or ignored whole because a rule nobody can read may have been the rule that said no; a
    /// forgotten shortcut is only a forgotten shortcut.
    /// </summary>
    [Fact]
    public void A_section_missing_its_path_is_skipped_and_the_rest_survive()
    {
        var good = RecentVaults.Portable(Path.Combine(_directory, "good.kdbx"));
        File.WriteAllText(
            RecentFile,
            $"[[vault]]\nopened_at = \"2026-07-28T09:12:44Z\"\n\n[[vault]]\npath = \"{good}\"\n");

        var only = Assert.Single(RecentVaults.Load(RecentFile));
        Assert.Equal(Path.GetFullPath(good), only.Path);
    }

    [Fact]
    public void A_section_with_no_timestamp_still_loads()
    {
        var vault = RecentVaults.Portable(Path.Combine(_directory, "v.kdbx"));
        File.WriteAllText(RecentFile, $"[[vault]]\npath = \"{vault}\"\n");

        var only = Assert.Single(RecentVaults.Load(RecentFile));
        Assert.Equal(DateTimeOffset.MinValue, only.OpenedAt);
    }

    [Fact]
    public void A_keyfile_round_trips_beside_its_vault_and_is_replaced_or_dropped_by_the_next_open()
    {
        var vault = Path.Combine(_directory, "keyed.kdbx");
        var keyfile = Path.Combine(_directory, "keys", "vault.key");

        var remembered = RecentVaults.Remember([], vault, DateTimeOffset.UtcNow, keyfile);
        Assert.True(RecentVaults.Save(RecentFile, remembered));
        Assert.DoesNotContain('\\', File.ReadAllText(RecentFile));

        var only = Assert.Single(RecentVaults.Load(RecentFile));
        Assert.Equal(Path.GetFullPath(keyfile), only.KeyfilePath);

        var without = RecentVaults.Remember(RecentVaults.Load(RecentFile), vault, DateTimeOffset.UtcNow);
        Assert.True(RecentVaults.Save(RecentFile, without));

        Assert.Null(Assert.Single(RecentVaults.Load(RecentFile)).KeyfilePath);
        Assert.DoesNotContain("keyfile", File.ReadAllText(RecentFile), StringComparison.Ordinal);
    }

    [Fact]
    public void A_keyfile_that_cannot_be_read_back_costs_the_keyfile_and_not_the_vault()
    {
        var vault = RecentVaults.Portable(Path.Combine(_directory, "v.kdbx"));
        File.WriteAllText(RecentFile, $"[[vault]]\npath = \"{vault}\"\nkeyfile = 7\n");

        var only = Assert.Single(RecentVaults.Load(RecentFile));
        Assert.Equal(Path.GetFullPath(vault), only.Path);
        Assert.Null(only.KeyfilePath);
    }

    /// <summary>
    /// The reader takes no escapes and refuses a file it cannot read whole, so one such path written into it would
    /// have emptied the list on the next read and the save after it. On Unix a backslash is part of a file name and
    /// was written as a slash, remembering another file.
    /// </summary>
    [Fact]
    public void A_path_the_file_cannot_hold_is_left_out_and_every_other_vault_kept()
    {
        var when = new DateTimeOffset(2026, 7, 28, 9, 12, 44, TimeSpan.Zero);
        var first = Path.Combine(_directory, "first.kdbx");
        var last = Path.Combine(_directory, "last.kdbx");
        List<string> unwritable =
        [
            Path.Combine(_directory, "say \"hi\".kdbx"),
            Path.Combine(_directory, "bell\u0007.kdbx"),
            Path.Combine(_directory, new string('v', TomlLimits.Paths.StringLength) + ".kdbx"),
        ];

        if (!OperatingSystem.IsWindows())
        {
            unwritable.Add(Path.Combine(_directory, "back\\slash.kdbx"));
        }

        List<RecentVault> vaults = [new(first, when), .. unwritable.Select(path => new RecentVault(path, when)), new(last, when)];

        Assert.True(RecentVaults.Save(RecentFile, vaults));

        Assert.True(Toml.TryParse(File.ReadAllText(RecentFile), TomlLimits.Paths, out _, out var error), error);
        Assert.Equal([Path.GetFullPath(first), Path.GetFullPath(last)], RecentVaults.Load(RecentFile).Select(vault => vault.Path));
    }

    [Fact]
    public void A_keyfile_the_file_cannot_hold_is_left_out_and_its_vault_kept()
    {
        var vault = Path.Combine(_directory, "keyed.kdbx");

        Assert.True(RecentVaults.Save(RecentFile, [new RecentVault(vault, DateTimeOffset.UtcNow, Path.Combine(_directory, "key \"1\".key"))]));

        var only = Assert.Single(RecentVaults.Load(RecentFile));
        Assert.Equal(Path.GetFullPath(vault), only.Path);
        Assert.Null(only.KeyfilePath);
    }

    /// <summary>A full list of the longest paths the file holds, keyfiles included, stays under its byte ceiling.</summary>
    [Fact]
    public void A_full_list_of_the_longest_paths_still_reads_back_whole()
    {
        var name = new string('é', TomlLimits.Paths.StringLength - _directory.Length - 16);
        var vaults = Enumerable
            .Range(0, RecentVaults.Capacity)
            .Select(i => new RecentVault(
                Path.Combine(_directory, $"{name}{i:00}.kdbx"), DateTimeOffset.UtcNow, Path.Combine(_directory, $"{name}{i:00}.key"), 1))
            .ToList();

        Assert.True(RecentVaults.Save(RecentFile, vaults));

        Assert.Equal(vaults.Select(vault => Path.GetFullPath(vault.KeyfilePath!)), RecentVaults.Load(RecentFile).Select(vault => vault.KeyfilePath ?? string.Empty));
    }

    [Fact]
    public void Saving_creates_the_directory_if_it_is_missing()
    {
        var nested = Path.Combine(_directory, "nested", "recent.toml");

        Assert.True(RecentVaults.Save(nested, [new RecentVault(Path.Combine(_directory, "v.kdbx"), DateTimeOffset.UtcNow)]));
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Only_the_capacity_is_ever_written()
    {
        var vaults = Enumerable
            .Range(0, RecentVaults.Capacity + 3)
            .Select(i => new RecentVault(Path.Combine(_directory, $"v{i}.kdbx"), DateTimeOffset.UtcNow))
            .ToList();

        RecentVaults.Save(RecentFile, vaults);

        Assert.Equal(RecentVaults.Capacity, RecentVaults.Load(RecentFile).Count);
    }
}
