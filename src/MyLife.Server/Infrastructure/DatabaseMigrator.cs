using Microsoft.EntityFrameworkCore;
using MyLife.Server.Data;

namespace MyLife.Server.Infrastructure;

/// <summary>Spielt beim Start ausstehende Migrationen ein. Wartet, bis PostgreSQL erreichbar ist.</summary>
internal static partial class DatabaseMigrator
{
    public static async Task MigrateAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MyLifeDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseMigrator));

        const int maxAttempts = 30;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(cancellationToken);
                LogMigrated(logger);
                return;
            }
            catch (Npgsql.PostgresException ex) when (IsConfigurationError(ex))
            {
                // Falsches Passwort, unbekannter Benutzer oder fehlende Datenbank: Warten hilft nicht, also sofort mit klarer Meldung abbrechen.
                LogConfigurationError(logger, ex.SqlState, ex.MessageText);
                throw;
            }
            catch (Exception ex) when (attempt < maxAttempts && ex is Npgsql.NpgsqlException or TimeoutException)
            {
                LogWaiting(logger, attempt, maxAttempts, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Datenbank ist auf dem aktuellen Stand.")]
    private static partial void LogMigrated(ILogger logger);

    /// <summary>Anmeldung (Klasse 28) oder Datenbank (3D000) passen nicht zur Konfiguration; ein neuer Versuch ändert daran nichts.</summary>
    internal static bool IsConfigurationError(Npgsql.PostgresException exception) =>
        exception.SqlState.StartsWith("28", StringComparison.Ordinal) || exception.SqlState == Npgsql.PostgresErrorCodes.InvalidCatalogName;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Datenbank noch nicht erreichbar (Versuch {Attempt}/{MaxAttempts}): {Reason} Neuer Versuch in 2 s.")]
    private static partial void LogWaiting(ILogger logger, int attempt, int maxAttempts, string reason);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Anmeldung an der Datenbank abgelehnt ({SqlState}: {Reason}). Passt POSTGRES_PASSWORD in der .env noch zur Datenbank? PostgreSQL übernimmt das Passwort nur beim ersten Anlegen.")]
    private static partial void LogConfigurationError(ILogger logger, string sqlState, string reason);
}
