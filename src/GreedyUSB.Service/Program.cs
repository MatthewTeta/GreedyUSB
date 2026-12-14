using GreedyUSB.Core;
using GreedyUSB.Service;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options => options.ServiceName = AppPaths.ServiceName);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(20));

builder.Logging.ClearProviders();
builder.Logging.SetMinimumLevel(LogLevel.Information);
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.Logging.AddProvider(new FileLoggerProvider(AppPaths.LogDir));
if (Environment.UserInteractive)
    builder.Logging.AddConsole();

builder.Services.AddSingleton<BackupCoordinator>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupCoordinator>());
builder.Services.AddHostedService<ControlPipeServer>();

builder.Build().Run();
