using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Infrastructure;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Worker;
using Sentinel.Worker.Jobs;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSentinelAdapters(builder.Configuration);
builder.Services.AddSentinelWorker(builder.Configuration);
if (builder.Environment.IsDevelopment())
{
    builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, DevSleepHandler>());
}

var host = builder.Build();
host.Run();
