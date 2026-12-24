using System.Text.Json;
var builder = WebApplication.CreateBuilder(args);
Console.WriteLine($"ENVIRONMENT {builder.Environment.EnvironmentName}");
foreach (var name in new[] { "ConnectionStrings:Default", "Api:Token", "API_TOKEN", "QUOTED", "HASH", "SPACE_HASH", "MULTI", "ONLY_DEV", "NEW_KEY" })
    Console.WriteLine($"GOT {name}={(builder.Configuration[name] is { } v ? JsonSerializer.Serialize(v, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) : "<missing>")}");
