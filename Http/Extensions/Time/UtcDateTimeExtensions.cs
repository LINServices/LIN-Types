using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Http.Extensions.Time;

/// <summary>
/// Estándar de fechas de LIN: entrada y salida HTTP siempre en UTC.
/// - Salida JSON (controladores, minimal APIs y SignalR): ISO 8601 con 'Z'.
/// - Entrada JSON, query, ruta y formulario: lo que trae offset se convierte a UTC; lo que no trae zona se asume UTC.
/// </summary>
public static class UtcDateTimeExtensions
{

    /// <summary>
    /// Registra la normalización UTC de fechas. <see cref="HttpExtensions.AddLINHttp"/> ya la registra por defecto.
    /// </summary>
    public static IServiceCollection AddUtcDateTimes(this IServiceCollection services)
    {
        services.Configure<JsonOptions>(o => AddConverters(o.JsonSerializerOptions));
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => AddConverters(o.SerializerOptions));
        services.Configure<JsonHubProtocolOptions>(o => AddConverters(o.PayloadSerializerOptions));
        services.Configure<MvcOptions>(o =>
        {
            if (!o.ModelBinderProviders.OfType<UtcDateTimeModelBinderProvider>().Any())
                o.ModelBinderProviders.Insert(0, new UtcDateTimeModelBinderProvider());
        });
        return services;
    }


    /// <summary>
    /// Lleva un <see cref="DateTime"/> a UTC: Local se convierte; Unspecified se asume ya en UTC.
    /// </summary>
    public static DateTime ToUtc(this DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };


    private static void AddConverters(JsonSerializerOptions options)
    {
        if (options.Converters.OfType<UtcDateTimeJsonConverter>().Any())
            return;

        options.Converters.Add(new UtcDateTimeJsonConverter());
        options.Converters.Add(new UtcDateTimeOffsetJsonConverter());
    }

}


/// <summary>
/// DateTime en JSON siempre en UTC.
/// </summary>
public sealed class UtcDateTimeJsonConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.GetDateTime().ToUtc();

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToUtc());
}


/// <summary>
/// DateTimeOffset en JSON siempre en UTC ('Z').
/// </summary>
public sealed class UtcDateTimeOffsetJsonConverter : JsonConverter<DateTimeOffset>
{
    // Se lee como DateTime para que un valor sin zona se asuma UTC (GetDateTimeOffset asumiría la zona del servidor).
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => new(reader.GetDateTime().ToUtc());

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.UtcDateTime);
}


internal sealed class UtcDateTimeModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        var type = Nullable.GetUnderlyingType(context.Metadata.ModelType) ?? context.Metadata.ModelType;
        return type == typeof(DateTime) ? new UtcDateTimeModelBinder() : null;
    }
}


internal sealed class UtcDateTimeModelBinder : IModelBinder
{
    private const DateTimeStyles Styles = DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces;

    public Task BindModelAsync(ModelBindingContext context)
    {
        var result = context.ValueProvider.GetValue(context.ModelName);

        if (result == ValueProviderResult.None)
            return Task.CompletedTask;

        context.ModelState.SetModelValue(context.ModelName, result);
        var text = result.FirstValue;

        if (string.IsNullOrWhiteSpace(text))
        {
            if (Nullable.GetUnderlyingType(context.ModelType) is not null)
                context.Result = ModelBindingResult.Success(null);

            return Task.CompletedTask;
        }

        if (DateTime.TryParse(text, result.Culture ?? CultureInfo.InvariantCulture, Styles, out var value))
            context.Result = ModelBindingResult.Success(DateTime.SpecifyKind(value, DateTimeKind.Utc));
        else
            context.ModelState.TryAddModelError(context.ModelName, $"'{text}' no es una fecha válida (use ISO 8601 en UTC).");

        return Task.CompletedTask;
    }
}
