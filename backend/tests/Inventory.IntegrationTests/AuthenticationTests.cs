using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Inventory.IntegrationTests;

public sealed class AuthenticationTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Auth = "/api/v1/auth";
    private const string SessionCookie = "ims-dev-session";

    [Fact]
    public async Task SuccessfulAndRejectedSignInsKeepCredentialsAndTokensOutOfLogs()
    {
        var capture = new AuthenticationLogCapture();
        await using var host = database.CreateHost(
            settings: new Dictionary<string, string?> { ["Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Information" },
            configureServices: services => services.AddSingleton<ILoggerProvider>(capture));
        var account = await CreateStaffAsync(host, InventoryRoleCodes.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await GetCsrfAsync(client);
        var invalid = TemporaryPassword();
        using var rejected = await PostAsync(client, "/login", new Credentials(account.Username, invalid), csrf);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        using var login = await LoginAsync(client, account, csrf);
        var session = GetCookie(login, SessionCookie).Value.ToString();
        var authenticated = await GetCsrfAsync(client);
        using var logout = await PostAsync(client, "/logout", null, authenticated);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        Assert.Contains(capture.Entries, entry => entry.Contains(Auth + "/login", StringComparison.Ordinal));
        foreach (var secret in new[] { invalid, account.Password, csrf, authenticated, session })
            Assert.False(capture.Entries.Any(entry => entry.Contains(secret, StringComparison.Ordinal)),
                "Credential material appeared in a log entry.");
    }

    private sealed class AuthenticationLogCapture : ILoggerProvider, ILogger, ISupportExternalScope
    {
        private IExternalScopeProvider? scopes;
        internal System.Collections.Concurrent.ConcurrentQueue<string> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => scopes = scopeProvider;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Dispose() { }
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue(formatter(state, exception));
            if (exception != null) Entries.Enqueue(exception.ToString());
            Capture(state);
            scopes?.ForEachScope((scope, _) => Capture(scope), 0);
        }

        private void Capture(object? state)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> fields)
                foreach (var field in fields) Entries.Enqueue(field.ToString());
            else if (state is not null) Entries.Enqueue(state.ToString() ?? "");
        }
    }

    [Fact]
    public async Task LoginRequiresCsrfAndLogoutRevokesTheCookie()
    {
        await using var host = database.CreateHost();
        var account = await CreateStaffAsync(host, InventoryRoleCodes.StaffViewer);
        using var client = CreateClient(host);
        using var replay = CreateClient(host, handleCookies: false);
        var anonymousToken = await GetCsrfAsync(client);

        using var missingToken = await PostAsync(client, "/login", account.Credentials);
        await AssertProblemAsync(missingToken, HttpStatusCode.BadRequest, "csrf.invalid");
        using var invalidToken = await PostAsync(client, "/login", account.Credentials, "invalid-test-token");
        await AssertProblemAsync(invalidToken, HttpStatusCode.BadRequest, "csrf.invalid");

        using var login = await LoginAsync(client, account with { Username = account.Username.ToUpperInvariant() }, anonymousToken);
        var loginDto = await ReadSessionDtoAsync(login, account, [InventoryRoleCodes.StaffViewer]);
        Assert.False(loginDto.MustChangePassword);
        var cookie = GetCookie(login, SessionCookie);
        Assert.True(cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Lax, cookie.SameSite);
        Assert.Equal("/", cookie.Path.ToString());
        Assert.False(cookie.Secure);
        Assert.False(cookie.Domain.HasValue);
        Assert.Null(cookie.Expires);
        Assert.Null(cookie.MaxAge);
        var oldCookie = $"{cookie.Name}={cookie.Value}";

        await ChangeStaffAsync(host, account, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, InventoryRoleCodes.OperationalViewer)).Succeeded));
        using var current = await client.GetAsync(Auth + "/me");
        await ReadSessionDtoAsync(current, account, [InventoryRoleCodes.OperationalViewer, InventoryRoleCodes.StaffViewer]);

        using var missingLogoutToken = await PostAsync(client, "/logout", null);
        await AssertProblemAsync(missingLogoutToken, HttpStatusCode.BadRequest, "csrf.invalid");
        using var replayedAnonymousToken = await PostAsync(client, "/logout", null, anonymousToken);
        await AssertProblemAsync(replayedAnonymousToken, HttpStatusCode.BadRequest, "csrf.invalid");

        var authenticatedToken = await GetCsrfAsync(client);
        using var logout = await PostAsync(client, "/logout", null, authenticatedToken);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.True(logout.Headers.CacheControl?.NoStore);
        Assert.Empty(await logout.Content.ReadAsStringAsync());
        Assert.True(GetCookie(logout, SessionCookie).Expires < DateTimeOffset.UtcNow);
        using var replayedCookie = await ReadMeAsync(replay, oldCookie);
        await AssertProblemAsync(replayedCookie, HttpStatusCode.Unauthorized, "auth.required");
        Assert.Null(replayedCookie.Headers.Location);

        var session = Assert.Single(await database.SessionsAsync(account.Id));
        Assert.Matches("^[0-9a-f]{64}$", session.ReferenceHash);
        Assert.DoesNotContain(session.ReferenceHash, oldCookie, StringComparison.Ordinal);
        Assert.NotNull(session.RevokedAt);
        var audit = await database.AuditAsync(account.Id);
        Assert.Contains(audit, row => row.Action == "auth.signIn.succeeded");
        Assert.Contains(audit, row => row.Action == "auth.logout");
        Assert.Contains(audit, row => row.Action == "auth.session.revoked");
        foreach (var entry in audit)
        {
            Assert.DoesNotContain(account.Password, entry.Json, StringComparison.Ordinal);
            Assert.DoesNotContain(cookie.Value.ToString(), entry.Json, StringComparison.Ordinal);
            Assert.DoesNotContain(authenticatedToken, entry.Json, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReauthenticationRotatesThePersistedSession(bool switchAccounts)
    {
        await using var host = database.CreateHost();
        var account = await CreateStaffAsync(host);
        var nextAccount = switchAccounts ? await CreateStaffAsync(host) : account;
        using var client = CreateClient(host);
        using var first = await LoginAsync(client, account, await GetCsrfAsync(client));
        var previousCookie = CookieHeader(first);
        var previousToken = await GetCsrfAsync(client);
        using var second = await LoginAsync(client, nextAccount, previousToken);
        Assert.NotEqual(previousCookie, CookieHeader(second));
        using var replay = CreateClient(host, handleCookies: false);
        using var stale = await ReadMeAsync(replay, previousCookie);
        await AssertProblemAsync(stale, HttpStatusCode.Unauthorized, "auth.required");
        using var staleCsrf = await PostAsync(client, "/logout", null, previousToken);
        await AssertProblemAsync(staleCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var current = await client.GetAsync(Auth + "/me");
        await ReadSessionDtoAsync(current, nextAccount, []);
        var sessions = await database.SessionsAsync(account.Id);
        Assert.Equal(switchAccounts ? 1 : 2, sessions.Count);
        Assert.Single(sessions, session => session.RevokedAt is not null);
        if (switchAccounts)
        {
            Assert.Null(Assert.Single(await database.SessionsAsync(nextAccount.Id)).RevokedAt);
        }
    }

    [Fact]
    public async Task InvalidUnknownInactiveAndLockedCredentialsLookTheSame()
    {
        await using var host = database.CreateHost();
        var active = await CreateStaffAsync(host);
        var inactive = await CreateStaffAsync(host, isActive: false);
        var locked = await CreateStaffAsync(host);
        await ChangeStaffAsync(host, locked, async (users, user) =>
            Assert.True((await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(15))).Succeeded));

        using var client = CreateClient(host);
        var token = await GetCsrfAsync(client);
        var deniedAccounts = new[]
        {
            active with { Password = "Intentionally-wrong!9" },
            active with { Username = $"unknown-{Guid.NewGuid():N}" },
            inactive,
            locked
        };
        string? genericTitle = null;
        string? genericDetail = null;
        foreach (var denied in deniedAccounts)
        {
            using var response = await PostAsync(client, "/login", denied.Credentials, token);
            var problem = await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "auth.invalidCredentials");
            Assert.False(response.Headers.Contains(HeaderNames.SetCookie));
            var title = problem.GetProperty("title").GetString();
            var detail = problem.TryGetProperty("detail", out var value) ? value.GetString() : null;
            if (genericTitle is null)
            {
                genericTitle = title;
                genericDetail = detail;
            }
            Assert.Equal(genericTitle, title);
            Assert.Equal(genericDetail, detail);
        }
        Assert.Empty(await database.SessionsAsync(active.Id));
        Assert.Empty(await database.SessionsAsync(inactive.Id));
        Assert.Empty(await database.SessionsAsync(locked.Id));
    }

    [Fact]
    public async Task ConcurrentFailuresTriggerIdentityLockout()
    {
        var clock = new TestClock();
        await using var host = database.CreateHost(clock);
        var account = await CreateStaffAsync(host);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            using var client = CreateClient(host);
            var token = await GetCsrfAsync(client);
            var wrongPassword = account with { Password = "Intentionally-wrong!9" };
            using var response = await PostAsync(client, "/login", wrongPassword.Credentials, token);
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "auth.invalidCredentials");
        }));

        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();
        var locked = Assert.IsType<InventoryUser>(await users.FindByIdAsync(account.Id.ToString()));
        Assert.True(locked.LockoutEnd > clock.GetUtcNow());
        Assert.Equal(clock.GetUtcNow().AddMinutes(15).ToUnixTimeSeconds(), locked.LockoutEnd.Value.ToUnixTimeSeconds());
        using var deniedClient = CreateClient(host);
        using var denied = await PostAsync(deniedClient, "/login", account.Credentials, await GetCsrfAsync(deniedClient));
        await AssertProblemAsync(denied, HttpStatusCode.Unauthorized, "auth.invalidCredentials");
        Assert.Empty(await database.SessionsAsync(account.Id));
        var audit = await database.AuditAsync(account.Id);
        Assert.Contains(audit, row => row.Action == "auth.signIn.failed");
        Assert.Single(audit, row => row.Action == "auth.lockout");

        clock.Advance(TimeSpan.FromMinutes(16));
        using var recoveredClient = CreateClient(host);
        using var recovered = await LoginAsync(recoveredClient, account, await GetCsrfAsync(recoveredClient));
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RateLimitsNormalizedAccountsAndIgnoresUntrustedForwardedIp(bool byAccount)
    {
        await using var host = database.CreateHost(settings: new Dictionary<string, string?>
        {
            ["Authentication:AccountSignInLimit"] = byAccount ? "2" : "10",
            ["Authentication:IpSignInLimit"] = byAccount ? "10" : "2"
        });
        using var client = CreateClient(host);
        var token = await GetCsrfAsync(client);
        var account = "synthetic-limited";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var username = byAccount
                ? (attempt % 2 == 0 ? account : account.ToUpperInvariant())
                : $"{account}-{attempt}";
            using var response = await PostAsync(client, "/login", new Credentials(username, "Intentionally-wrong!9"),
                token, $"192.0.2.{attempt + 1}");
            if (attempt < 2)
            {
                await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "auth.invalidCredentials");
            }
            else
            {
                await AssertProblemAsync(response, HttpStatusCode.TooManyRequests, "auth.rateLimited");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NextRequestRejectsDeactivatedAccountsAndStaleAuthorizationVersions(bool deactivate)
    {
        await using var host = database.CreateHost();
        var account = await CreateStaffAsync(host);
        using var client = CreateClient(host);
        using var login = await LoginAsync(client, account, await GetCsrfAsync(client));

        await ChangeStaffAsync(host, account, async (users, user) =>
        {
            if (deactivate)
            {
                user.IsActive = false;
            }
            else
            {
                user.AuthorizationVersion++;
            }
            Assert.True((await users.UpdateAsync(user)).Succeeded);
        });

        using var current = await client.GetAsync(Auth + "/me");
        await AssertProblemAsync(current, HttpStatusCode.Unauthorized, "auth.required");
        Assert.NotNull(Assert.Single(await database.SessionsAsync(account.Id)).RevokedAt);
    }

    [Fact]
    public async Task IdleRenewalIsThrottledAndExpiresAtTheDeadline()
    {
        var clock = new TestClock();
        await using var host = database.CreateHost(clock, settings: new Dictionary<string, string?>
        {
            ["Authentication:LastSeenInterval"] = "00:05:00"
        });
        var account = await CreateStaffAsync(host);
        using var client = CreateClient(host);
        using var login = await LoginAsync(client, account, await GetCsrfAsync(client));
        var initial = Assert.Single(await database.SessionsAsync(account.Id));
        Assert.Equal(initial.CreatedAt.AddMinutes(30), initial.IdleExpiresAt);

        clock.Advance(TimeSpan.FromMinutes(1));
        using var early = await client.GetAsync(Auth + "/me");
        Assert.Equal(HttpStatusCode.OK, early.StatusCode);
        Assert.Equal(initial.LastSeenAt, Assert.Single(await database.SessionsAsync(account.Id)).LastSeenAt);

        clock.Advance(TimeSpan.FromMinutes(5));
        using var renewed = await client.GetAsync(Auth + "/me");
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        var updated = Assert.Single(await database.SessionsAsync(account.Id));
        Assert.Equal(initial.LastSeenAt.AddMinutes(6), updated.LastSeenAt);
        Assert.Equal(updated.LastSeenAt.AddMinutes(30), updated.IdleExpiresAt);

        clock.Advance(TimeSpan.FromMinutes(30));
        using var expired = await client.GetAsync(Auth + "/me");
        await AssertProblemAsync(expired, HttpStatusCode.Unauthorized, "auth.required");
    }

    [Fact]
    public async Task IdleRenewalCannotExtendAbsoluteExpiry()
    {
        var clock = new TestClock();
        await using var host = database.CreateHost(clock, settings: new Dictionary<string, string?>
        {
            ["Authentication:IdleTimeout"] = "00:15:00",
            ["Authentication:AbsoluteLifetime"] = "00:25:00",
            ["Authentication:LastSeenInterval"] = "00:01:00"
        });
        var account = await CreateStaffAsync(host);
        using var client = CreateClient(host);
        using var login = await LoginAsync(client, account, await GetCsrfAsync(client));
        var initial = Assert.Single(await database.SessionsAsync(account.Id));
        Assert.Equal(initial.CreatedAt.AddMinutes(25), initial.AbsoluteExpiresAt);
        clock.Advance(TimeSpan.FromMinutes(13));

        using var current = await client.GetAsync(Auth + "/me");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        var updated = Assert.Single(await database.SessionsAsync(account.Id));
        Assert.Equal(initial.AbsoluteExpiresAt, updated.IdleExpiresAt);
        Assert.Equal(initial.AbsoluteExpiresAt, updated.AbsoluteExpiresAt);

        clock.Advance(TimeSpan.FromMinutes(12));
        using var expired = await client.GetAsync(Auth + "/me");
        await AssertProblemAsync(expired, HttpStatusCode.Unauthorized, "auth.required");
    }

    [Fact]
    public async Task ConcurrentRenewalDoesNotRestoreALoggedOutSession()
    {
        var clock = new TestClock();
        await using var host = database.CreateHost(clock, settings: new Dictionary<string, string?>
        {
            ["Authentication:LastSeenInterval"] = "00:00:30"
        });
        var account = await CreateStaffAsync(host);
        using var client = CreateClient(host);
        using var login = await LoginAsync(client, account, await GetCsrfAsync(client));
        var cookie = CookieHeader(login);
        var token = await GetCsrfAsync(client);
        clock.Advance(TimeSpan.FromMinutes(2));
        using var replay = CreateClient(host, handleCookies: false);

        var readers = Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var response = await ReadMeAsync(replay, cookie);
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized);
        }));
        using var logout = await PostAsync(client, "/logout", null, token);
        await readers;
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var after = await ReadMeAsync(replay, cookie);
        await AssertProblemAsync(after, HttpStatusCode.Unauthorized, "auth.required");
        var stored = Assert.Single(await database.SessionsAsync(account.Id));
        Assert.NotNull(stored.RevokedAt);
        Assert.True(stored.IdleExpiresAt <= stored.AbsoluteExpiresAt);
    }

    [Fact]
    public async Task ValidSessionSurvivesRestartButFailsClosedWithoutItsDatabase()
    {
        var keyDirectory = Directory.CreateTempSubdirectory("ims-test-persisted-keys-");
        try
        {
            var settings = new Dictionary<string, string?>
            {
                ["Authentication:DataProtectionKeyPath"] = keyDirectory.FullName
            };
            StaffFixture account;
            string cookie;
            await using (var host = database.CreateHost(settings: settings))
            {
                account = await CreateStaffAsync(host);
                using var client = CreateClient(host);
                using var login = await LoginAsync(client, account, await GetCsrfAsync(client));
                cookie = CookieHeader(login);
            }

            await using var restarted = database.CreateHost(settings: settings);
            using var replay = CreateClient(restarted, handleCookies: false);
            using var current = await ReadMeAsync(replay, cookie);
            await ReadSessionDtoAsync(current, account, []);

            var brokenRuntime = new NpgsqlConnectionStringBuilder(database.Runtime)
            {
                Database = $"unavailable_{Guid.NewGuid():N}",
                Timeout = 2,
                CommandTimeout = 2
            }.ConnectionString;
            await using var broken = new InventoryTestHost("Development", brokenRuntime, settings: settings);
            using var unavailable = CreateClient(broken, handleCookies: false);
            using var denied = await ReadMeAsync(unavailable, cookie);
            Assert.True(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.ServiceUnavailable);
            Assert.Equal("application/problem+json", denied.Content.Headers.ContentType?.MediaType);
            Assert.True(denied.Headers.CacheControl?.NoStore);
            Assert.Null(denied.Headers.Location);
        }
        finally
        {
            keyDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BootstrapPasswordChangeIsRestrictedAndRevokesEveryPriorSession()
    {
        await using var host = database.CreateHost(mapProtectedProbe: true);
        var username = $"initial-admin-{Guid.NewGuid():N}";
        var oldPassword = TemporaryPassword();
        StaffFixture account;
        string originalHash;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();
            var bootstrap = scope.ServiceProvider.GetRequiredService<AdminBootstrap>();
            Assert.Equal(AdminBootstrapResult.Provisioned, await bootstrap.RunAsync(
                new AdminBootstrapOptions(username, "Synthetic Administrator", oldPassword), CancellationToken.None));
            var saved = Assert.IsType<InventoryUser>(await users.FindByNameAsync(username));
            account = new StaffFixture(saved.Id, username, saved.DisplayName, oldPassword);
            originalHash = Assert.IsType<string>(saved.PasswordHash);
        }

        using var first = CreateClient(host);
        using var second = CreateClient(host);
        using var login = await LoginAsync(first, account, await GetCsrfAsync(first));
        Assert.True((await ReadSessionDtoAsync(login, account, [InventoryRoleCodes.SystemAdmin])).MustChangePassword);
        using var secondLogin = await LoginAsync(second, account, await GetCsrfAsync(second));
        var firstCookie = CookieHeader(login);
        var secondCookie = CookieHeader(secondLogin);
        using var summary = await first.GetAsync(Auth + "/me");
        Assert.True((await ReadSessionDtoAsync(summary, account, [InventoryRoleCodes.SystemAdmin])).MustChangePassword);
        var token = await GetCsrfAsync(first);

        using var blocked = await PostAsync(first, "/login", account.Credentials, token);
        await AssertProblemAsync(blocked, HttpStatusCode.Forbidden, "auth.passwordChangeRequired");
        using var protectedOperation = await first.GetAsync(InventoryTestHost.ProtectedProbe);
        await AssertProblemAsync(protectedOperation, HttpStatusCode.Forbidden, "auth.passwordChangeRequired");
        var newPassword = TemporaryPassword();
        using var missing = await PostAsync(first, "/change-password", new PasswordChange(oldPassword, newPassword));
        await AssertProblemAsync(missing, HttpStatusCode.BadRequest, "csrf.invalid");
        using var invalidToken = await PostAsync(first, "/change-password",
            new PasswordChange(oldPassword, newPassword), "invalid-test-token");
        await AssertProblemAsync(invalidToken, HttpStatusCode.BadRequest, "csrf.invalid");
        using var wrongCurrent = await PostAsync(first, "/change-password",
            new PasswordChange("Intentionally-wrong!9", newPassword), token);
        await AssertProblemAsync(wrongCurrent, HttpStatusCode.Unauthorized, "auth.invalidCredentials");
        using var weak = await PostAsync(first, "/change-password", new PasswordChange(oldPassword, "weak"), token);
        await AssertProblemAsync(weak, HttpStatusCode.BadRequest, "request.invalid");
        await ChangeStaffAsync(host, account, (_, user) =>
        {
            Assert.True(user.MustChangePassword);
            Assert.Equal(originalHash, user.PasswordHash);
            Assert.Equal(1, user.AuthorizationVersion);
            return Task.CompletedTask;
        });

        using var changed = await PostAsync(first, "/change-password", new PasswordChange(oldPassword, newPassword), token);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.True(changed.Headers.CacheControl?.NoStore);
        var result = await ReadJsonAsync(changed);
        Assert.True(result.GetProperty("requiresSignIn").GetBoolean());
        Assert.Single(result.EnumerateObject());
        Assert.True(GetCookie(changed, SessionCookie).Expires < DateTimeOffset.UtcNow);

        using var replay = CreateClient(host, handleCookies: false);
        foreach (var staleCookie in new[] { firstCookie, secondCookie })
        {
            using var stale = await ReadMeAsync(replay, staleCookie);
            await AssertProblemAsync(stale, HttpStatusCode.Unauthorized, "auth.required");
        }
        var priorSessions = await database.SessionsAsync(account.Id);
        Assert.Equal(2, priorSessions.Count);
        Assert.All(priorSessions, session => Assert.NotNull(session.RevokedAt));

        using var newClient = CreateClient(host);
        using var rejectedOld = await PostAsync(newClient, "/login", account.Credentials, await GetCsrfAsync(newClient));
        await AssertProblemAsync(rejectedOld, HttpStatusCode.Unauthorized, "auth.invalidCredentials");
        using var acceptedNew = await LoginAsync(newClient, account with { Password = newPassword }, await GetCsrfAsync(newClient));
        Assert.False((await ReadSessionDtoAsync(acceptedNew, account, [InventoryRoleCodes.SystemAdmin])).MustChangePassword);
        using var allowedOperation = await newClient.GetAsync(InventoryTestHost.ProtectedProbe);
        Assert.Equal(HttpStatusCode.NoContent, allowedOperation.StatusCode);
        await ChangeStaffAsync(host, account, (_, user) =>
        {
            Assert.NotEqual(originalHash, user.PasswordHash);
            Assert.NotEqual(newPassword, user.PasswordHash);
            Assert.False(user.MustChangePassword);
            Assert.Equal(2, user.AuthorizationVersion);
            return Task.CompletedTask;
        });
        var audit = await database.AuditAsync(account.Id);
        Assert.Contains(audit, row => row.Action == "auth.password.changed");
        Assert.All(audit, row => Assert.DoesNotContain(newPassword, row.Json, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PasswordChangeRollsBackWhenTheSecurityEventCannotBeRecorded()
    {
        await using var host = database.CreateHost();
        var account = await CreateStaffAsync(host);
        var originalHash = string.Empty;
        await ChangeStaffAsync(host, account, (_, user) =>
        {
            originalHash = Assert.IsType<string>(user.PasswordHash);
            return Task.CompletedTask;
        });
        using var client = CreateClient(host);
        using var login = await LoginAsync(client, account, await GetCsrfAsync(client));
        var token = await GetCsrfAsync(client);

        // Fail the append after Identity writes the new hash in the credential transaction.
        await database.ExecuteAsMigratorAsync($"""
            ALTER TABLE control.audit_events ADD CONSTRAINT ck_test_password_event_failure
                CHECK (actor_id IS DISTINCT FROM '{account.Id:D}'::uuid OR action <> 'auth.password.changed')
            """);
        try
        {
            using var failed = await PostAsync(client, "/change-password",
                new PasswordChange(account.Password, TemporaryPassword()), token);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            using var current = await client.GetAsync(Auth + "/me");
            await ReadSessionDtoAsync(current, account, []);
            Assert.Null(Assert.Single(await database.SessionsAsync(account.Id)).RevokedAt);
            await ChangeStaffAsync(host, account, (_, user) =>
            {
                Assert.Equal(originalHash, user.PasswordHash);
                Assert.Equal(1, user.AuthorizationVersion);
                return Task.CompletedTask;
            });
            Assert.DoesNotContain(await database.AuditAsync(account.Id), row => row.Action == "auth.password.changed");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE control.audit_events DROP CONSTRAINT ck_test_password_event_failure");
        }
    }

    [Fact]
    public async Task ProductionUsesSecureHostOnlyCookiesAndJsonChallenges()
    {
        await using var host = database.CreateHost(environment: "Production");
        var account = await CreateStaffAsync(host);
        using var client = CreateClient(host, https: true);
        using var htmlRequest = new HttpRequestMessage(HttpMethod.Get, Auth + "/me");
        htmlRequest.Headers.TryAddWithoutValidation(HeaderNames.Accept, "text/html");
        using var initial = await client.SendAsync(htmlRequest);
        await AssertProblemAsync(initial, HttpStatusCode.Unauthorized, "auth.required");
        Assert.Null(initial.Headers.Location);

        using var csrf = await client.GetAsync(Auth + "/csrf");
        Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
        Assert.True(csrf.Headers.CacheControl?.NoStore);
        AssertProductionCookie(GetCookie(csrf, "__Host-ims-csrf"));
        var token = (await ReadJsonAsync(csrf)).GetProperty("requestToken").GetString();
        using var login = await LoginAsync(client, account, Assert.IsType<string>(token));
        var sessionCookie = GetCookie(login, "__Host-ims-session");
        AssertProductionCookie(sessionCookie);
        Assert.Null(sessionCookie.Expires);
        Assert.Null(sessionCookie.MaxAge);
        var persistedKey = Assert.Single(Directory.EnumerateFiles(host.KeyDirectory, "key-*.xml"));
        Assert.Contains(XDocument.Load(persistedKey).Descendants(), element => element.Name.LocalName == "encryptedSecret");

        using var replay = CreateClient(host, https: true, handleCookies: false);
        using var malformed = await ReadMeAsync(replay, "__Host-ims-session=malformed");
        await AssertProblemAsync(malformed, HttpStatusCode.Unauthorized, "auth.required");
        Assert.Null(malformed.Headers.Location);

        using var development = database.CreateHost();
        using var developmentClient = CreateClient(development);
        using var developmentLogin = await LoginAsync(developmentClient, account, await GetCsrfAsync(developmentClient));
        var localCookie = GetCookie(developmentLogin, SessionCookie);
        using var wrongEnvironment = await ReadMeAsync(replay, $"__Host-ims-session={localCookie.Value}");
        await AssertProblemAsync(wrongEnvironment, HttpStatusCode.Unauthorized, "auth.required");
    }

    [Theory]
    [InlineData("/register")]
    [InlineData("/complete-recovery")]
    public async Task UnsupportedCredentialRoutesAreAbsent(string operation)
    {
        await using var host = database.CreateHost();
        using var client = CreateClient(host);
        using var response = await PostAsync(client, operation, new { }, await GetCsrfAsync(client));
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "resource.notFound");
    }

    internal static HttpClient CreateClient(InventoryTestHost host, bool https = false, bool handleCookies = true) =>
        host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(https ? "https://localhost" : "http://localhost"),
            HandleCookies = handleCookies,
            AllowAutoRedirect = false
        });

    internal static async Task<StaffFixture> CreateStaffAsync(
        InventoryTestHost host, string? role = null, bool isActive = true)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();
        var password = TemporaryPassword();
        var user = new InventoryUser
        {
            UserName = $"synthetic-{Guid.NewGuid():N}",
            DisplayName = "Synthetic Staff",
            IsActive = isActive,
            MustChangePassword = false
        };
        var create = await users.CreateAsync(user, password);
        Assert.True(create.Succeeded, string.Join(", ", create.Errors.Select(error => error.Code)));
        if (role is not null)
        {
            Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        }
        return new StaffFixture(user.Id, Assert.IsType<string>(user.UserName), user.DisplayName, password);
    }

    internal static async Task ChangeStaffAsync(
        InventoryTestHost host, StaffFixture staff, Func<UserManager<InventoryUser>, InventoryUser, Task> operation)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();
        var user = Assert.IsType<InventoryUser>(await users.FindByIdAsync(staff.Id.ToString()));
        await operation(users, user);
    }

    internal static async Task<string> GetCsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync(Auth + "/csrf");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var dto = await ReadJsonAsync(response);
        var token = Assert.IsType<string>(dto.GetProperty("requestToken").GetString());
        Assert.False(string.IsNullOrWhiteSpace(token));
        return token;
    }

    internal static async Task<HttpResponseMessage> LoginAsync(HttpClient client, StaffFixture staff, string csrf)
    {
        var response = await PostAsync(client, "/login", staff.Credentials, csrf);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
            return response;
        }
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        throw new InvalidOperationException("Sign-in unexpectedly failed.");
    }

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, string endpoint, object? body, string? csrf = null, string? forwardedIp = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Auth + endpoint);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }
        if (forwardedIp is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedIp);
        }
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> ReadMeAsync(HttpClient client, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Auth + "/me");
        request.Headers.TryAddWithoutValidation(HeaderNames.Cookie, cookie);
        return await client.SendAsync(request);
    }

    internal static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await ReadJsonAsync(response);
        Assert.Equal(code, body.GetProperty("code").GetString());
        if (status is not HttpStatusCode.NotFound)
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
        return body;
    }

    private static async Task<SessionDto> ReadSessionDtoAsync(
        HttpResponseMessage response, StaffFixture account, string[] roles)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await ReadJsonAsync(response);
        Assert.Equal(6, body.EnumerateObject().Count());
        Assert.Equal(account.Id, body.GetProperty("userId").GetGuid());
        Assert.Equal(account.Username, body.GetProperty("username").GetString());
        Assert.Equal(account.DisplayName, body.GetProperty("displayName").GetString());
        Assert.Equal(roles.Order(StringComparer.Ordinal), body.GetProperty("roles").EnumerateArray().Select(role => role.GetString()));
        var mustChange = body.GetProperty("mustChangePassword").GetBoolean();
        var expected = mustChange ? [] : PermissionCatalogue.Definitions
            .Where(permission => permission.RoleCodes.Any(roles.Contains))
            .Select(permission => permission.Key).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, body.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()));
        return new SessionDto(mustChange);
    }

    internal static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.Clone();
    }

    private static SetCookieHeaderValue GetCookie(HttpResponseMessage response, string name)
    {
        var cookies = response.Headers.GetValues(HeaderNames.SetCookie).Select(value => SetCookieHeaderValue.Parse(value));
        return Assert.Single(cookies, cookie => cookie.Name.Equals(name, StringComparison.Ordinal));
    }

    internal static string CookieHeader(HttpResponseMessage response)
    {
        var cookie = GetCookie(response, SessionCookie);
        return $"{cookie.Name}={cookie.Value}";
    }

    private static void AssertProductionCookie(SetCookieHeaderValue cookie)
    {
        Assert.True(cookie.Secure);
        Assert.True(cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Lax, cookie.SameSite);
        Assert.Equal("/", cookie.Path.ToString());
        Assert.False(cookie.Domain.HasValue);
    }

    private static string TemporaryPassword() => $"Synthetic-only!A1{Guid.NewGuid():N}";

    internal sealed record Credentials(string Username, string Password);
    private sealed record PasswordChange(string CurrentPassword, string NewPassword);
    private sealed record SessionDto(bool MustChangePassword);

    internal sealed record StaffFixture(Guid Id, string Username, string DisplayName, string Password)
    {
        public Credentials Credentials => new(Username, Password);
    }

    private sealed class TestClock : TimeProvider
    {
        private long utcTicks = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).UtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref utcTicks), TimeSpan.Zero);

        public void Advance(TimeSpan duration) => Interlocked.Add(ref utcTicks, duration.Ticks);
    }
}

public sealed class AuthenticationDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer database = PostgreSqlTestDatabase.Create();
    private string migration = string.Empty;
    internal string Migration => migration;
    internal string Runtime { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await StartEmptyAsync(timeout.Token);
        await InventoryPersistence.ApplyMigrationsAsync(migration, timeout.Token);
    }

    internal PostgreSqlContainer Container => database;

    internal async Task StartEmptyAsync(CancellationToken ct) =>
        (migration, Runtime) = await PostgreSqlTestDatabase.StartAsync(database, ct);

    public async Task DisposeAsync() => await database.DisposeAsync();

    internal async Task ExecuteAsMigratorAsync(string sql, params object[] parameters)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var connection = new NpgsqlConnection(migration);
        await connection.OpenAsync(timeout.Token);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in parameters) command.Parameters.AddWithValue(value);
        await command.ExecuteNonQueryAsync(timeout.Token);
    }

    internal async Task<T> ReadScalarAsMigratorAsync<T>(string sql, params object[] parameters)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var connection = new NpgsqlConnection(migration);
        await connection.OpenAsync(timeout.Token);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in parameters) command.Parameters.AddWithValue(value);
        return Assert.IsType<T>(await command.ExecuteScalarAsync(timeout.Token));
    }

    internal async Task ExecuteAsMigratorAsync(NpgsqlBatch batch)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var connection = new NpgsqlConnection(migration);
        await connection.OpenAsync(timeout.Token);
        await using var transaction = await connection.BeginTransactionAsync(timeout.Token);
        batch.Connection = connection;
        batch.Transaction = transaction;
        await batch.ExecuteNonQueryAsync(timeout.Token);
        await transaction.CommitAsync(timeout.Token);
    }

    // This fixture uses an isolated owner transaction to stand in for the future approved opening flow.
    internal async Task SetSyntheticPositionAsync(Guid materialId, decimal onHand, decimal reserved = 0, long revision = 0)
    {
        await using var connection = new NpgsqlConnection(migration);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var disable = new NpgsqlCommand(
            "ALTER TABLE ims.stock_positions DISABLE TRIGGER require_physical_position_effect", connection, transaction);
        await disable.ExecuteNonQueryAsync();
        await using var command = new NpgsqlCommand("""
            UPDATE ims.stock_positions SET opening_established = true, on_hand = $1, reserved = $2,
                physical_version = $3, version = $3 WHERE material_id = $4
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter<decimal> { TypedValue = onHand });
        command.Parameters.Add(new NpgsqlParameter<decimal> { TypedValue = reserved });
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = revision });
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = materialId });
        await command.ExecuteNonQueryAsync();
        await using var enable = new NpgsqlCommand(
            "ALTER TABLE ims.stock_positions ENABLE TRIGGER require_physical_position_effect", connection, transaction);
        await enable.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }

    internal InventoryTestHost CreateHost(
        TimeProvider? clock = null, string environment = "Development", IReadOnlyDictionary<string, string?>? settings = null,
        bool mapProtectedProbe = false, Action<IEndpointRouteBuilder>? mapTestEndpoints = null,
        Action<IServiceCollection>? configureServices = null) =>
        new(environment, Runtime, timeProvider: clock, settings: settings, mapProtectedProbe: mapProtectedProbe,
            mapTestEndpoints: mapTestEndpoints, configureServices: configureServices);

    internal async Task<IReadOnlyList<SessionRow>> SessionsAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(migration);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT ticket_key_hash, created_at, last_seen_at, idle_expires_at, absolute_expires_at, revoked_at
            FROM identity.sessions WHERE user_id = $1
            """, connection);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = userId });
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<SessionRow>();
        while (await reader.ReadAsync())
        {
            rows.Add(new SessionRow(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetFieldValue<DateTimeOffset>(4), reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5)));
        }
        return rows;
    }

    internal async Task<IReadOnlyList<AuditRow>> AuditAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(migration);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT event.action, to_jsonb(event)::text
            FROM control.audit_events AS event WHERE event.scope = 'security' AND event.actor_id = $1
            """, connection);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = userId });
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<AuditRow>();
        while (await reader.ReadAsync())
        {
            rows.Add(new AuditRow(reader.GetString(0), reader.GetString(1)));
        }
        return rows;
    }

    internal sealed record SessionRow(string ReferenceHash, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt,
        DateTimeOffset IdleExpiresAt, DateTimeOffset AbsoluteExpiresAt, DateTimeOffset? RevokedAt);
    internal sealed record AuditRow(string Action, string Json);
}
