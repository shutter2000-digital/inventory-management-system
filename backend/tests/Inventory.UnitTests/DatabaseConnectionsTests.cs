using Inventory.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace Inventory.UnitTests;

public sealed class DatabaseConnectionsTests
{
    private const string NeonHost = "ep-synthetic.eu-central-1.aws.neon.tech";
    private const string SyntheticPassword = "synthetic-private-marker";
    private const string RuntimeUrl = $"postgresql://ims_runtime:{SyntheticPassword}@{NeonHost}/ims_dev?sslmode=require";
    private const string MigrationUrl = $"postgresql://ims_migrator:{SyntheticPassword}@{NeonHost}/ims_dev";

    [Fact]
    public void LocalNativeConnectionPreservesQuotedValuesAndLocalOptions()
    {
        const string value = """Host=127.0.0.1;Port=55432;Database=ims_dev;Username=ims_runtime;Password="synthetic://value;with=delimiters";SSL Mode=Disable;Pooling=false""";
        var connection = Runtime(("ConnectionStrings:InventoryRuntime", value));

        Assert.Equal("127.0.0.1", connection.Host);
        Assert.Equal(55432, connection.Port);
        Assert.Equal("ims_dev", connection.Database);
        Assert.Equal("ims_runtime", connection.Username);
        Assert.Equal("synthetic://value;with=delimiters", connection.Password);
        Assert.Equal(SslMode.Disable, connection.SslMode);
        Assert.False(connection.Pooling);
    }

    [Fact]
    public void UrlDecodesCredentialsDatabaseNameAndOptionsExactlyOnce()
    {
        var connection = Runtime(("DATABASE_URL",
            "postgres://user%3Aname:pw%3B%40%252F+%3Dpass@localhost:55432/ims%2Fdev%20caf%C3%A9"
            + "?sslmode=disable&application_name=ims%20local%26tools&connect_timeout=20"));

        Assert.Equal("localhost", connection.Host);
        Assert.Equal(55432, connection.Port);
        Assert.Equal("user:name", connection.Username);
        Assert.Equal("pw;@%2F+=pass", connection.Password);
        Assert.Equal("ims/dev café", connection.Database);
        Assert.Equal(SslMode.Disable, connection.SslMode);
        Assert.Equal("ims local&tools", connection.ApplicationName);
        Assert.Equal(20, connection.Timeout);
    }

    [Fact]
    public void CanonicalKeysWinAndBlankCanonicalValuesUseTheirMatchingAliases()
    {
        var configured = Config(
            ("ConnectionStrings:InventoryRuntime", "Host=localhost;Username=canonical_runtime"),
            ("ConnectionStrings:InventoryMigrations", "Host=localhost;Username=canonical_migrator"),
            ("DATABASE_URL", RuntimeUrl),
            ("DATABASE_MIGRATION_URL", MigrationUrl));
        Assert.Equal("canonical_runtime", new NpgsqlConnectionStringBuilder(DatabaseConnections.Runtime(configured)).Username);
        Assert.Equal("canonical_migrator", new NpgsqlConnectionStringBuilder(DatabaseConnections.Migrations(configured)).Username);

        configured["ConnectionStrings:InventoryRuntime"] = "   ";
        configured["ConnectionStrings:InventoryMigrations"] = "";
        Assert.Equal("ims_runtime", new NpgsqlConnectionStringBuilder(DatabaseConnections.Runtime(configured)).Username);
        Assert.Equal("ims_migrator", new NpgsqlConnectionStringBuilder(DatabaseConnections.Migrations(configured)).Username);
    }

    [Fact]
    public void AConfiguredRuntimeDoesNotSatisfyMissingMigrationConfiguration()
    {
        var exception = Assert.Throws<DatabaseConfigurationException>(
            () => DatabaseConnections.Migrations(Config(("DATABASE_URL", RuntimeUrl))));
        Assert.Contains("ConnectionStrings__InventoryMigrations", exception.Message, StringComparison.Ordinal);
        Assert.Contains("DATABASE_MIGRATION_URL", exception.Message, StringComparison.Ordinal);
        AssertSanitized(exception);
        Assert.Null(DatabaseConnections.Runtime(Config(("DATABASE_MIGRATION_URL", MigrationUrl))));
    }

    [Fact]
    public void AnInvalidCanonicalValueDoesNotFallThroughToAnAlias()
    {
        var exception = Assert.Throws<DatabaseConfigurationException>(
            () => DatabaseConnections.Runtime(Config(
                ("ConnectionStrings:InventoryRuntime", $"Host=localhost;{SyntheticPassword}=bad-option"),
                ("DATABASE_URL", RuntimeUrl))));
        Assert.Contains("ConnectionStrings__InventoryRuntime", exception.Message, StringComparison.Ordinal);
        AssertSanitized(exception);
    }

    [Theory]
    [InlineData("https://u:synthetic-private-marker@localhost/db")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/a/../database")]
    [InlineData("postgresql://synthetic-private-marker@localhost/db")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost:0/db")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost:65536/db")]
    [InlineData("postgresql://u:synthetic-private-marker%ZZ@localhost/db")]
    [InlineData("postgresql://u:synthetic-private-marker%FF@localhost/db")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/ims%F0%9F")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/db?application_name=%C0%AF")]
    [InlineData("postgresql://u:synthetic-private-marker%00@localhost/db")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/db#fragment")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/db?sslmode=require&%73SLMode=disable")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/db?trust_server_certificate=true")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/db?sslmode=3")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/db?channel_binding=unexpected")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/db?connect_timeout=-1")]
    [InlineData("postgresql://u:synthetic-private-marker@localhost/db?application_name")]
    public void InvalidUrlsFailWithoutEchoingTheirInput(string value)
    {
        var exception = Assert.Throws<DatabaseConfigurationException>(
            () => DatabaseConnections.Runtime(Config(("DATABASE_URL", value))));
        Assert.Contains("DATABASE_URL", exception.Message, StringComparison.Ordinal);
        AssertSanitized(exception);
        Assert.DoesNotContain(value, exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void NeonUsesVerifiedTlsAndConservativeRuntimePooling()
    {
        var runtime = Runtime(("DATABASE_URL", RuntimeUrl + "&channel_binding=require"));

        Assert.Equal(NeonHost, runtime.Host);
        Assert.Equal(5432, runtime.Port);
        Assert.Equal(SslMode.VerifyFull, runtime.SslMode);
        Assert.Equal(ChannelBinding.Require, runtime.ChannelBinding);
        Assert.Equal(GssEncryptionMode.Disable, runtime.GssEncryptionMode);
        Assert.True(runtime.Pooling);
        Assert.Equal(0, runtime.MinPoolSize);
        Assert.Equal(5, runtime.MaxPoolSize);

        var migrations = new NpgsqlConnectionStringBuilder(
            DatabaseConnections.Migrations(Config(("DATABASE_MIGRATION_URL", MigrationUrl))));
        Assert.Equal(SslMode.VerifyFull, migrations.SslMode);
        Assert.False(migrations.Pooling);
    }

    [Fact]
    public void NeonNativeRequiresVerifiedTlsAndRetainsSmallerPoolCap()
    {
        var runtime = Runtime(("ConnectionStrings:InventoryRuntime",
            $"Host={NeonHost.ToUpperInvariant()}:5432;Database=ims_dev;Username=ims_runtime;Password={SyntheticPassword};"
            + "SSL Mode=Require;Maximum Pool Size=2;Minimum Pool Size=1"));

        Assert.Equal(SslMode.VerifyFull, runtime.SslMode);
        Assert.Equal(GssEncryptionMode.Disable, runtime.GssEncryptionMode);
        Assert.Equal(2, runtime.MaxPoolSize);
        Assert.Equal(0, runtime.MinPoolSize);
    }

    [Theory]
    [InlineData("sslmode=disable")]
    [InlineData("sslmode=allow")]
    [InlineData("sslmode=prefer")]
    [InlineData("sslmode=verify-ca")]
    [InlineData("sslmode=verify-full&channel_binding=disable")]
    public void NeonRejectsWeakerUrlSecuritySettings(string query)
    {
        var exception = Assert.Throws<DatabaseConfigurationException>(() =>
            DatabaseConnections.Runtime(Config(("DATABASE_URL", MigrationUrl + "?" + query))));
        Assert.Contains("hostname verification", exception.Message, StringComparison.Ordinal);
        AssertSanitized(exception);
    }

    [Theory]
    [InlineData("SSL Mode=Disable")]
    [InlineData("SSL Mode=VerifyCA")]
    [InlineData("Channel Binding=Disable")]
    [InlineData("Trust Server Certificate=true")]
    [InlineData("Multiplexing=true")]
    [InlineData("Include Error Detail=true")]
    [InlineData("Log Parameters=true")]
    [InlineData("Persist Security Info=true")]
    public void NativeSettingsCannotBypassNeonVerificationOrEnableSensitiveLogging(string option)
    {
        var exception = Assert.Throws<DatabaseConfigurationException>(() => DatabaseConnections.Runtime(Config(
            ("ConnectionStrings:InventoryRuntime", $"Host={NeonHost};Username=ims_runtime;Password={SyntheticPassword};{option}"))));
        Assert.Contains("ConnectionStrings__InventoryRuntime", exception.Message, StringComparison.Ordinal);
        AssertSanitized(exception);
    }

    [Theory]
    [InlineData("ep-synthetic-pooler.eu-central-1.aws.neon.tech")]
    [InlineData("localhost,ep-synthetic.eu-central-1.aws.neon.tech")]
    public void RuntimeAndMigrationsRequireASingleDirectNeonEndpoint(string hosts)
    {
        var value = $"Host={hosts};Username=ims_runtime;Password={SyntheticPassword}";
        var configuration = Config(("DATABASE_URL", value), ("DATABASE_MIGRATION_URL", value));

        Assert.Contains("direct Neon endpoint",
            Assert.Throws<DatabaseConfigurationException>(() => DatabaseConnections.Runtime(configuration)).Message,
            StringComparison.Ordinal);
        Assert.Contains("direct Neon endpoint",
            Assert.Throws<DatabaseConfigurationException>(() => DatabaseConnections.Migrations(configuration)).Message,
            StringComparison.Ordinal);
    }

    private static NpgsqlConnectionStringBuilder Runtime(params (string Key, string Value)[] settings) =>
        new(DatabaseConnections.Runtime(Config(settings)));

    private static IConfigurationRoot Config(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(
            setting => new KeyValuePair<string, string?>(setting.Key, setting.Value))).Build();

    private static void AssertSanitized(DatabaseConfigurationException exception)
    {
        Assert.Null(exception.InnerException);
        Assert.DoesNotContain(SyntheticPassword, exception.ToString(), StringComparison.Ordinal);
    }
}
