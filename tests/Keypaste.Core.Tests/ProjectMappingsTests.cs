using System.Text.Json;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A project's directory and command are kept on this machine, one per vault and project, with no
/// field a value could be written to, and a file keypaste cannot read is never replaced.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectMappingsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-projects-").FullName;

    private string File_ => Path.Combine(_directory, "home", "projects.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_mapping_round_trips_with_quotes_and_backslashes_and_replaces_the_one_before_it()
    {
        var vault = Path.Combine(_directory, "a.kdbx");
        var first = new ProjectMapping(vault, "dev", _directory, "make");
        var second = first with { Command = "\"C:\\Program Files\\nodejs\\npm.cmd\" run dev" };
        var other = first with { Project = "ops" };

        Assert.True(ProjectMappings.Save(File_, ProjectMappings.Put(ProjectMappings.Put([first, other], second), second)));

        Assert.True(ProjectMappings.TryLoad(File_, out var loaded));
        Assert.Equal(2, loaded.Count);
        Assert.Equal(second, ProjectMappings.Find(loaded, vault, "dev"));
        Assert.Equal(other, ProjectMappings.Find(loaded, vault, "ops"));
        Assert.Null(ProjectMappings.Find(loaded, Path.Combine(_directory, "b.kdbx"), "dev"));
    }

    [Fact]
    public void The_file_holds_only_the_vault_the_project_the_directory_and_the_command()
    {
        Assert.True(ProjectMappings.Save(File_, [new ProjectMapping(Path.Combine(_directory, "a.kdbx"), "dev", _directory, "make")]));

        using var document = JsonDocument.Parse(File.ReadAllBytes(File_));
        var item = Assert.Single(document.RootElement.GetProperty("projects").EnumerateArray());

        Assert.Equal(["vault", "project", "directory", "command"], item.EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public void Saving_replaces_the_file_owner_only_and_leaves_nothing_beside_it()
    {
        var mapping = new ProjectMapping(Path.Combine(_directory, "a.kdbx"), "dev", _directory, "make");

        Assert.True(ProjectMappings.Save(File_, [mapping]));
        Assert.True(ProjectMappings.Save(File_, [mapping with { Command = "make test" }]));

        Assert.Equal([File_], Directory.GetFiles(Path.GetDirectoryName(File_)!));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(File_));
        }
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_reported_and_left_as_it_is()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, "{ half an edit");

        Assert.False(ProjectMappings.TryLoad(File_, out var loaded));
        Assert.Empty(loaded);
        Assert.Equal("{ half an edit", File.ReadAllText(File_));

        Assert.True(ProjectMappings.TryLoad(Path.Combine(_directory, "absent.json"), out var none));
        Assert.Empty(none);
    }

    [Fact]
    public void A_malformed_mapping_is_skipped_and_the_rest_are_kept()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        var vault = JsonEncodedText.Encode(Path.Combine(_directory, "a.kdbx"));
        var directory = JsonEncodedText.Encode(_directory);
        File.WriteAllText(File_, $$"""
            { "projects": [
              { "vault": "{{vault}}", "project": "dev", "directory": "relative", "command": "make" },
              { "vault": "{{vault}}", "project": "ops", "directory": "{{directory}}", "command": "make" }
            ] }
            """);

        Assert.True(ProjectMappings.TryLoad(File_, out var loaded));
        Assert.Equal("ops", Assert.Single(loaded).Project);
    }

    /// <summary>What a newer version wrote and this one does not read survives a save of another mapping.</summary>
    [Fact]
    public void A_mapping_it_cannot_read_and_properties_it_does_not_know_survive_a_save()
    {
        WriteFile();
        Assert.True(ProjectMappings.TryLoad(File_, out var loaded));

        var added = new ProjectMapping(Path.Combine(_directory, "a.kdbx"), "web", _directory, "npm start");
        Assert.True(ProjectMappings.Save(File_, ProjectMappings.Put(loaded, added)));

        using var document = JsonDocument.Parse(File.ReadAllBytes(File_));
        Assert.Equal(2, document.RootElement.GetProperty("version").GetInt32());
        var items = document.RootElement.GetProperty("projects").EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        Assert.Equal("relative", Item(items, "dev").GetProperty("directory").GetString());
        Assert.Equal("dev-note", Item(items, "dev").GetProperty("note").GetString());
        Assert.Equal("pwsh", Item(items, "ops").GetProperty("shell").GetString());

        Assert.True(ProjectMappings.TryLoad(File_, out var reloaded));
        Assert.Equal(["ops", "web"], reloaded.Select(mapping => mapping.Project));
    }

    [Fact]
    public void Replacing_a_mapping_keeps_the_properties_it_does_not_know_and_takes_the_place_of_one_it_could_not_read()
    {
        WriteFile();
        Assert.True(ProjectMappings.TryLoad(File_, out var loaded));
        var ops = Assert.Single(loaded);

        Assert.True(ProjectMappings.Save(File_, ProjectMappings.Put(loaded, ops with { Command = "make deploy" })));
        Assert.True(ProjectMappings.TryLoad(File_, out loaded));
        Assert.True(ProjectMappings.Save(File_, ProjectMappings.Put(loaded, ops with { Project = "dev" })));

        using var document = JsonDocument.Parse(File.ReadAllBytes(File_));
        var items = document.RootElement.GetProperty("projects").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal("make deploy", Item(items, "ops").GetProperty("command").GetString());
        Assert.Equal("pwsh", Item(items, "ops").GetProperty("shell").GetString());
        Assert.Equal(_directory, Item(items, "dev").GetProperty("directory").GetString());
        Assert.Equal("dev-note", Item(items, "dev").GetProperty("note").GetString());
    }

    [Theory]
    [InlineData("relative/dir", "make", false)]
    [InlineData(null, "", false)]
    [InlineData(null, "make\nrm -rf /", false)]
    [InlineData(null, "npm run dev", true)]
    [InlineData(null, null, true)]
    [InlineData("relative/dir", null, false)]
    public void A_mapping_needs_a_full_directory_and_one_line_of_command(string? directory, string? command, bool usable)
    {
        Assert.Equal(usable, ProjectMappings.IsUsable(directory ?? _directory, command, out var error));
        Assert.Equal(usable, error.Length == 0);
    }

    /// <summary>A file exactly as release 1.0.0 writes it reads with the default stage and autoload, and saves back unchanged.</summary>
    [Fact]
    public void A_file_written_by_1_0_0_keeps_working_and_saves_back_as_1_0_0_wrote_it()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        var vault = Path.Combine(_directory, "a.kdbx");
        var written = $$"""
            {
              "projects": [
                {
                  "vault": {{JsonSerializer.Serialize(vault)}},
                  "project": "acme-api",
                  "directory": {{JsonSerializer.Serialize(_directory)}},
                  "command": "npm start"
                }
              ]
            }
            """.ReplaceLineEndings("\n");
        File.WriteAllText(File_, written);

        Assert.True(ProjectMappings.TryLoad(File_, out var loaded));
        var mapping = Assert.Single(loaded);
        Assert.Equal((EnvProfileNames.Default, true, "npm start"), (mapping.Stage, mapping.Autoload, mapping.Command));

        Assert.True(ProjectMappings.Save(File_, loaded));
        Assert.Equal(written, File.ReadAllText(File_).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void A_folder_with_no_command_and_its_own_stage_round_trips_and_writes_no_command()
    {
        var mapping = new ProjectMapping(Path.Combine(_directory, "a.kdbx"), "acme-api", _directory) { Stage = "staging", Autoload = false };

        Assert.True(ProjectMappings.Save(File_, [mapping]));

        using (var document = JsonDocument.Parse(File.ReadAllBytes(File_)))
        {
            var item = Assert.Single(document.RootElement.GetProperty("projects").EnumerateArray());
            Assert.Equal(["vault", "project", "directory", "stage", "autoload"], item.EnumerateObject().Select(property => property.Name));
        }

        Assert.True(ProjectMappings.TryLoad(File_, out var loaded));
        Assert.Equal(mapping, Assert.Single(loaded));
    }

    /// <summary>Changing the folder from a mapping loaded with a command keeps the command, so 1.0.0's <c>keypaste run</c> still finds it.</summary>
    [Fact]
    public void Changing_the_stage_of_a_loaded_mapping_keeps_its_command_and_what_it_does_not_know()
    {
        WriteFile();
        Assert.True(ProjectMappings.TryLoad(File_, out var loaded));

        Assert.True(ProjectMappings.Save(File_, ProjectMappings.Put(loaded, Assert.Single(loaded) with { Stage = "qa" })));

        using var document = JsonDocument.Parse(File.ReadAllBytes(File_));
        var ops = Item(document.RootElement.GetProperty("projects").EnumerateArray().ToList(), "ops");
        Assert.Equal("make", ops.GetProperty("command").GetString());
        Assert.Equal("qa", ops.GetProperty("stage").GetString());
        Assert.Equal("pwsh", ops.GetProperty("shell").GetString());
    }

    [Fact]
    public void A_mapping_with_an_unusable_stage_or_autoload_is_skipped_and_kept()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        var vault = JsonEncodedText.Encode(Path.Combine(_directory, "a.kdbx"));
        var directory = JsonEncodedText.Encode(_directory);
        File.WriteAllText(File_, $$"""
            { "projects": [
              { "vault": "{{vault}}", "project": "bad-stage", "directory": "{{directory}}", "stage": "Not A Stage" },
              { "vault": "{{vault}}", "project": "bad-autoload", "directory": "{{directory}}", "autoload": "yes" },
              { "vault": "{{vault}}", "project": "bad-command", "directory": "{{directory}}", "command": 7 },
              { "vault": "{{vault}}", "project": "empty-command", "directory": "{{directory}}", "command": "", "stage": "prod" }
            ] }
            """);

        Assert.True(ProjectMappings.TryLoad(File_, out var loaded));
        var only = Assert.Single(loaded);
        Assert.Equal(("empty-command", null, "prod"), (only.Project, only.Command, only.Stage));

        Assert.True(ProjectMappings.Save(File_, loaded));
        using var document = JsonDocument.Parse(File.ReadAllBytes(File_));
        Assert.Equal(4, document.RootElement.GetProperty("projects").GetArrayLength());
    }

    /// <summary>A file a newer version might write: a top-level property, a mapping with a relative directory and a note, and one with a shell.</summary>
    private void WriteFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        var vault = JsonEncodedText.Encode(Path.Combine(_directory, "a.kdbx"));
        var directory = JsonEncodedText.Encode(_directory);
        File.WriteAllText(File_, $$"""
            { "version": 2, "projects": [
              { "vault": "{{vault}}", "project": "dev", "directory": "relative", "command": "make", "note": "dev-note" },
              { "vault": "{{vault}}", "project": "ops", "directory": "{{directory}}", "command": "make", "shell": "pwsh" }
            ] }
            """);
    }

    private static JsonElement Item(List<JsonElement> items, string project) =>
        Assert.Single(items, item => string.Equals(item.GetProperty("project").GetString(), project, StringComparison.Ordinal));
}
