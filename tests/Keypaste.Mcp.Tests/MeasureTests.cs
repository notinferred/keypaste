using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>Prints the size of the tool list as a failure; never merged.</summary>
[Trait("Level", "Measure")]
public sealed class MeasureTests
{
    [Fact]
    public async Task Print()
    {
        await using var harness = new McpHarness("keypaste-nobody", "/nowhere/vault.kdbx");
        var client = await harness.StartAsync("--allow-run");
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var sizes = tools.Select(tool => (tool.Name, Size: tool.ProtocolTool.Name.Length + tool.ProtocolTool.Description!.Length + tool.ProtocolTool.InputSchema.GetRawText().Length)).ToList();
        Assert.Fail($"LIST to the model {sizes.Sum(each => each.Size)}: {string.Join(", ", sizes)}; instructions {client.ServerInstructions!.Length}");
    }
}
