using Sentinel.Infrastructure;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSentinelAdapters(builder.Configuration);

var host = builder.Build();
host.Run();
