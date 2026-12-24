var builder = WebApplication.CreateBuilder(args);
Console.WriteLine($"RESULT configuration={builder.Configuration["FAKE_SETTING"]}");
