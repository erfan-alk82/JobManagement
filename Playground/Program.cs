using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Telemetry;
using JobManagement.DependencyInjection;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Playground;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");

builder.Services
    .AddSingleton<EventLog>()
    .AddSingleton<IJobEventSink>(sp => sp.GetRequiredService<EventLog>())
    .AddJobManagement(o => o.WorkerId = "browser")
    .AddInMemoryJobStore();

foreach (IJobHandler handler in DemoHandlers.All)
{
    builder.Services.AddSingleton(handler);
}

await builder.Build().RunAsync();