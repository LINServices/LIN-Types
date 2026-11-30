using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Microsoft.EntityFrameworkCore;

/// <summary>
/// Estándar de fechas de LIN en EF Core: todo <see cref="DateTime"/> se guarda en UTC y se lee marcado como UTC.
/// Necesario con columnas sin zona (datetime2 en SQL Server, timestamp without time zone en PostgreSQL), que
/// devuelven <see cref="DateTimeKind.Unspecified"/>. Aplica también a parámetros de consultas y a ExecuteUpdate.
/// </summary>
public static class UtcDateTimeConventions
{

    /// <summary>
    /// Registra la conversión UTC para todas las propiedades DateTime y DateTime? del modelo.
    /// Uso: <c>protected override void ConfigureConventions(ModelConfigurationBuilder b) => b.UseUtcDateTimes();</c>
    /// </summary>
    public static ModelConfigurationBuilder UseUtcDateTimes(this ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        builder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
        return builder;
    }

}


/// <summary>
/// Al escribir: Local se convierte a UTC y Unspecified se asume UTC. Al leer: se marca <see cref="DateTimeKind.Utc"/>.
/// </summary>
public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    value => ToUtc(value),
    value => DateTime.SpecifyKind(value, DateTimeKind.Utc))
{
    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
