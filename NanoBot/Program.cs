using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;
using NanoBot.Configuration;
using NanoBot.Events;
using NanoBot.Services;
using NanoBot.Util;
using Serilog;
using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;

namespace NanoBot;

public class Program
{
    public static async Task Main(string[] args)
    {            
        Console.OutputEncoding = Encoding.UTF8;

        // Choose the USB sound card before any audio library opens ALSA's "default" device
        var audioCardMessage = AlsaCardSelector.Apply();

        var host = Host.CreateDefaultBuilder(args)
            .UseSerilog((context, configuration) =>
            {
                configuration
                    .ReadFrom.Configuration(context.Configuration)
                    .WriteTo.Console(outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.ffffff} [{Level}] [{SourceContext}] {Message}{NewLine:l}{Exception:l}")
                    .WriteTo.File(
                        path: "log.txt",
                        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.ffffff} [{Level}] {Message}{NewLine:l}{Exception:l}",
                        fileSizeLimitBytes: 1 * 1024 * 1024, // 1MB
                        rollOnFileSizeLimit: true,
                        retainedFileCountLimit: 3,
                        shared: true);

                configuration.Enrich.FromLogContext();
            })
            .ConfigureLogging(logging =>
            {
                // MEL filters before Serilog; lift the floor so Trace reaches Serilog,
                // which then applies its own MinimumLevel/Override rules from appsettings.yaml.
                logging.SetMinimumLevel(LogLevel.Trace);
            })
            .ConfigureHostConfiguration(configurationBuilder =>
            {
                configurationBuilder.AddYamlFile("appsettings.yaml", optional: false, reloadOnChange: true);
                configurationBuilder.AddYamlFile("appsettings.local.yaml", optional: true, reloadOnChange: true);
                configurationBuilder.AddJsonFile("appsettings.user.json", optional: true, reloadOnChange: true);                
            })
            .ConfigureAppConfiguration(configurationBuilder =>
            {

            })
            .ConfigureServices((context, services) =>
            {
                var appConfig = context.Configuration.Get<AppConfig>();

                // Register ISystemService as background service
                services.AddSingleton<ISystemService, SystemService>();
                services.AddHostedService<ISystemService>(provider => provider.GetRequiredService<ISystemService>());

                // Register more application services
                services.AddSingleton(typeof(IDynamicOptions<>), typeof(DynamicOptions<>));
                services.AddSingleton<IWakeWordService, WakeWordService>();
                services.AddSingleton<IAlsaControllerService, AlsaControllerService>();
                services.AddSingleton<IEventBus, EventBus>();
                services.AddSingleton<ISystemInfoService, SystemInfoService>();
                
                // Register HttpClient for external API calls
                services.AddHttpClient();

                // Register dynamic embedding service that can be initialized at runtime
                services.AddSingleton<IDynamicEmbeddingService, DynamicEmbeddingService>();
                
                // Always register MemoryService - it will handle missing embedding service gracefully
                services.AddSingleton<IMemoryService, MemoryService>();

                // Bind AppConfig section to a strongly typed class
                services.Configure<AppConfig>(context.Configuration);               

                // Enable selected drivers                

                services.AddSingleton<IS330DeviceService, S330DeviceService>();
                services.AddHostedService<IS330DeviceService>(provider => provider.GetRequiredService<IS330DeviceService>());

                // Volume buttons of any brand (Linux input events), always on
                services.AddSingleton<IVolumeKeysService, VolumeKeysService>();
                services.AddHostedService<IVolumeKeysService>(provider => provider.GetRequiredService<IVolumeKeysService>());
                
                services.AddSingleton<IGpioDeviceService, GpioDeviceService>();
                services.AddHostedService<IGpioDeviceService>(provider => provider.GetRequiredService<IGpioDeviceService>());

                // WiFi setup mode (hotspot + captive portal); does nothing unless on a supported board with NetworkManager
                services.AddSingleton<INetworkManagerClient, NmcliClient>();
                services.AddSingleton<IWifiProvisioningService, WifiProvisioningService>();
                services.AddHostedService<IWifiProvisioningService>(provider => provider.GetRequiredService<IWifiProvisioningService>());

                // Software updates from the GitHub releases, started from the web page
                services.AddSingleton<ISoftwareUpdateService, SoftwareUpdateService>();

                // Restarting NanoBot's own systemd service from the web page
                services.AddSingleton<IServiceRestartService, ServiceRestartService>();
                               
                services
                    .AddControllers()
                    .AddJsonOptions(options =>
                    {
                        // Serialize enums as strings
                        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                    })
                    .AddApplicationPart(typeof(Program).Assembly);

                services.AddEndpointsApiExplorer();
                services.AddSwaggerGen(c =>
                {
                    c.SwaggerDoc("v1", new OpenApiInfo
                    {
                        Title = "NanoBot Web API",
                        Version = "v1"
                    });
                });

                services.AddSingleton<AudioOutputEngine>();
                services.AddSingleton<IVolumeAnnouncerService, VolumeAnnouncerService>();
                services.AddSingleton<IImageTranscriber, ImageTranscriber>();
                services.AddSingleton<IUploadedImageStore, UploadedImageStore>();
                services.AddSingleton<IRealtimeAgentFactory, RealtimeAgentFactory>();
                services.AddSingleton<ILocalTtsService, LocalTtsService>();
            })
            .ConfigureWebHostDefaults(webBuilder =>
            {
                webBuilder.ConfigureKestrel(options =>
                {
                });

                webBuilder.Configure((ctx, app) =>
                {
                    // First: in WiFi setup mode, redirects to the setup page and blocks everything else
                    app.UseMiddleware<WifiSetupPortalMiddleware>();

                    app.UseRouting();                    
                    app.UseDefaultFiles(); // Enable default files (e.g., index.html)
                    app.UseStaticFiles(); // Serve static files from wwwroot

                    app.UseCors(builder => {
                        builder
                            .AllowAnyOrigin() // Allows any origin to connect
                            .AllowAnyHeader()
                            .AllowAnyMethod();
                    });

                    app.UseSwagger();
                    app.UseSwaggerUI(c =>
                    {
                        c.DisplayRequestDuration();
                        c.EnableTryItOutByDefault();
                    });

                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapControllers();

                        // SPA fallback
                        endpoints.MapFallbackToFile("index.html");
                    });
                });
            })
            .Build();

        // Register shutdown handling
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var logger = host.Services.GetRequiredService<ILogger<Program>>();
        var bus = host.Services.GetRequiredService<IEventBus>();

        // Logged before the host starts: the audio output device is opened during start-up
        if (audioCardMessage != null)
            logger.LogInformation(audioCardMessage);
        var asoundConfWarning = AlsaCardSelector.GetAsoundConfWarning();
        if (asoundConfWarning != null)
            logger.LogWarning(asoundConfWarning);

        lifetime.ApplicationStopping.Register(() =>
        {
            logger.LogInformation("Application is stopping...");
            bus.Publish<ShutdownEvent>(default);

        });
        Console.CancelKeyPress += (sender, eventArgs) =>
        {
            logger.LogInformation("Ctrl+C pressed. Shutting down...");
            bus.Publish<ShutdownEvent>(default);

            eventArgs.Cancel = true; // Prevent the process from terminating immediately
            lifetime.StopApplication(); // Signal graceful shutdown
        };

        // Start the host
        await host.StartAsync();

        // Show version at startup
        logger.LogInformation("NanoBot {Version}", AppVersion.Full);

        // Show Kestrel endpoint info
        var serverAddressesFeature = host.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<IServerAddressesFeature>();
        if (serverAddressesFeature != null)
        {
            var listenAddresses = string.Join(", ", serverAddressesFeature.Addresses);
            logger.LogInformation($"Listening on: {@listenAddresses}");
            
            // Extract port and show localhost URL
            foreach (var address in serverAddressesFeature.Addresses)
            {
                if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
                {
                    var localhostUrl = $"http://localhost:{uri.Port}";
                    logger.LogInformation($"Open your browser and navigate to: {@localhostUrl}");
                    break; // Only show the first valid URL
                }
            }
        }

        // Wait for host to exit
        await host.WaitForShutdownAsync();
    }
}


