using MyLife.Server.Infrastructure;
using Npgsql;

namespace MyLife.Tests.Server;

public sealed class DatabaseMigratorTests
{
    [Theory]
    [InlineData(PostgresErrorCodes.InvalidPassword, true)]
    [InlineData(PostgresErrorCodes.InvalidAuthorizationSpecification, true)]
    [InlineData(PostgresErrorCodes.InvalidCatalogName, true)]
    [InlineData(PostgresErrorCodes.CannotConnectNow, false)]
    [InlineData(PostgresErrorCodes.AdminShutdown, false)]
    public void StopsRetryingOnlyForConfigurationErrors(string sqlState, bool expected) =>
        Assert.Equal(expected, DatabaseMigrator.IsConfigurationError(new PostgresException("Fehler", "FATAL", "FATAL", sqlState)));
}
