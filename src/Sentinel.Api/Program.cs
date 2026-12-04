using Sentinel.Api;
using Sentinel.Infrastructure;
using Sentinel.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddSentinelPersistence(builder.Configuration);
builder.Services.AddSentinelAdapters(builder.Configuration);

var app = builder.Build();

// Command-line modes (deep-end R4): migrations run once, by this command, never at normal startup.
if (args.Length > 0 && CommandLineModes.TryGet(args[0], out var mode))
{
    return await mode(app.Services, CancellationToken.None);
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapControllers();

await app.RunAsync();
return 0;

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
