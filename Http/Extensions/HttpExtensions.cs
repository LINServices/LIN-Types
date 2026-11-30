using Http.Extensions.Json;
using Http.Extensions.Time;
using Http.Middlewares;
using LIN.Access.Logger;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using System.Net;

namespace Http.Extensions;

public static class HttpExtensions
{

    /// <summary>
    /// Usar swagger.
    /// </summary>
    private static bool UseSwagger { get; set; } = true;
    private static bool UseCors { get; set; } = true;
    internal static Func<object>? Func { get; set; } = null;


    /// <summary>
    /// Agregar LIN Services.
    /// </summary>
    public static IServiceCollection AddDatabaseAction(this IServiceCollection services, Func<object>? execute = null)
    {
        Func = execute;
        return services;
    }


    /// <summary>
    /// Agregar LIN Services.
    /// </summary>
    public static IServiceCollection AddLINHttp(this IServiceCollection services, bool useSwagger = true, Action<Swashbuckle.AspNetCore.SwaggerGen.SwaggerGenOptions>? options = null, bool useCors = true)
    {
        JsonConvert.DefaultSettings = () => new JsonSerializerSettings
        {
            Converters = { new JsonElementNewtonsoftConverter() },
            // Estándar LIN: fechas siempre en UTC también en Newtonsoft.
            DateTimeZoneHandling = DateTimeZoneHandling.Utc
        };

        UseCors = useCors;

        // Lee X-Forwarded-For, X-Forwarded-Proto y X-Forwarded-Host que enviará YARP.
        // X-Forwarded-For reemplaza Connection.RemoteIpAddress por la IP real del cliente.
        services.AddOptions<ForwardedHeadersOptions>().Configure<IConfiguration>((options, config) =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;

            // Solo se aceptan X-Forwarded-* de los proxies de confianza: 'ForwardedHeaders:KnownProxies' (IPs) y
            // 'ForwardedHeaders:KnownNetworks' (CIDR), como arreglo o lista separada por comas. Sin ninguno, solo loopback
            // (gateway en el mismo host). Nunca se confía en cualquiera: quien llegara directo al puerto falsearía su IP.
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();

            foreach (var value in ReadList(config, "ForwardedHeaders:KnownProxies"))
                options.KnownProxies.Add(IPAddress.TryParse(value, out var address) ? address : throw new InvalidOperationException($"'ForwardedHeaders:KnownProxies' contiene una IP inválida: '{value}'."));

            foreach (var value in ReadList(config, "ForwardedHeaders:KnownNetworks"))
                options.KnownIPNetworks.Add(System.Net.IPNetwork.TryParse(value, out var network) ? network : throw new InvalidOperationException($"'ForwardedHeaders:KnownNetworks' contiene un CIDR inválido: '{value}'."));

            if (options.KnownProxies.Count == 0 && options.KnownIPNetworks.Count == 0)
            {
                options.KnownProxies.Add(IPAddress.Loopback);
                options.KnownProxies.Add(IPAddress.IPv6Loopback);
            }

            // Número de proxies en cadena (ej. Cloudflare/LB -> Gateway -> Servicio = 2). Por defecto 1.
            if (int.TryParse(config["LIN:forwardLimit"], out var forwardLimit) && forwardLimit > 0)
                options.ForwardLimit = forwardLimit;
        });

        UseSwagger = useSwagger;
        services.AddSingleton<TimeMiddleware>();
        services.AddSingleton<IPMiddleware>();
        services.AddControllers();

        // Estándar LIN: entrada y salida de fechas siempre en UTC (ISO 8601 con 'Z').
        services.AddUtcDateTimes();

        services.AddEndpointsApiExplorer();
        services.AddHttpContextAccessor();
        services.AddHealthChecks();

        if (useSwagger)
            services.AddSwaggerGen(options);

        if (useCors)
        {
            services.AddCors(options =>
                    {
                        options.AddPolicy("AllowAnyOrigin",
                            builder =>
                            {
                                builder.AllowAnyOrigin()
                                       .AllowAnyHeader()
                                       .AllowAnyMethod();
                            });
                    });
        }

        return services;
    }


    /// <summary>
    /// Usar rate token limit.
    /// </summary>
    /// <param name="limit">Limite.</param>
    /// <param name="time">Tiempo.</param>
    public static IApplicationBuilder UseRateTokenLimit(this IApplicationBuilder app, int limit, TimeSpan time)
    {
        RateTokenLimitingMiddleware.TimeSpan = time;
        RateTokenLimitingMiddleware.RequestLimit = limit;
        app.UseMiddleware<RateTokenLimitingMiddleware>();
        app.UseMiddleware<GatewayBasePathMiddleware>();
        return app;
    }


    /// <summary>
    /// Agregar LIN Services.
    /// </summary>
    public static WebApplication UseLINHttp(this WebApplication app, bool useGateway = false)
    { 

        app.UseMiddleware<TimeMiddleware>();

        // Construye las opciones al arrancar: una IP o CIDR inválido en 'ForwardedHeaders:*' detiene el inicio.
        _ = app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        app.UseForwardedHeaders();
        if (useGateway)
            app.UseMiddleware<GatewayBasePathMiddleware>();
            
        // Usar CORS.
        app.UseMiddleware<IPMiddleware>();

        if (UseCors)
        {
            app.UseCors("AllowAnyOrigin");
        }

        var config = app.Services.GetService<IConfiguration>();

        if (config is not null)
        {
            var xformard = config["LIN:gateway"];
            if (!string.IsNullOrEmpty(xformard))
                app.UsePathBase(xformard);
        }

        app.UseRouting();
        // Swagger.
        if (UseSwagger)
        {
            app.UseSwagger(config => config.RouteTemplate = "{documentName}/swagger.json");
            app.UseSwaggerUI(config =>
            {
                config.SwaggerEndpoint("v1/swagger.json", "API");
                config.RoutePrefix = string.Empty;
                config.InjectStylesheet("./swagger/somee.css");
                config.InjectStylesheet("https://lin-experimental.github.io/cdn-private-css/somee.css");
            });
        }
        app.UseStaticFiles();

        app.MapHealthChecks("/health", new HealthCheckOptions
        {
            ResponseWriter = async (context, report) =>
            {
                var response = new
                {
                    status = report.Status.ToString(),
                    checks = report.Entries.Select(e => new
                    {
                        name = e.Key,
                        status = e.Value.Status.ToString(),
                        description = e.Value.Description
                    })
                };
            
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(response);
            }
        });

        return app;
    }

    /// <summary>
    /// Lee una lista de configuración como arreglo o como valor separado por comas (útil en variables de entorno).
    /// </summary>
    private static IEnumerable<string> ReadList(IConfiguration configuration, string key)
    {
        var section = configuration.GetSection(key);

        return section.GetChildren().Select(child => child.Value)
            .Append(section.Value)
            .OfType<string>()
            .SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>
    /// Agregar LIN Services de logging.
    /// </summary>
    public static IHostBuilder UseLoggingService(this IHostBuilder app, IConfiguration configuration)
    {
        LoggerExtensions.AddServiceLogging(app, configuration["logs:name"] ?? string.Empty, configuration["logs:key"] ?? string.Empty);
        return app;
    }

}