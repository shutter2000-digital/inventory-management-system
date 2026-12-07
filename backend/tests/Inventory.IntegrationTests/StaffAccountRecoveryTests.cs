using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.StaffAccountWritesTests;

namespace Inventory.IntegrationTests;

public sealed class StaffAccountRecoveryTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Users = "/api/v1/users";
    private const string Complete = "/api/v1/auth/complete-recovery";
    private const string NewPassword = "Synthetic-Recovery-Passphrase-2026!";

    private static readonly Dictionary<string, string?> Enabled = new()
    {
        ["Identity:Recovery:Enabled"] = "true",
        ["Identity:Recovery:PublicBaseUrl"] = "https://ims.example.invalid/",
        ["Identity:Recovery:FromAddress"] = "no-reply@example.invalid",
        ["Identity:Recovery:SmtpHost"] = "smtp.example.invalid"
    };

    [Fact]
    public async Task EnrollmentLinkSetsTheFirstPasswordOnceAndAuditsEachStep()
    {
        var mail = new CapturingMail();
        await using var host = CreateHost(mail);
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        var username = $"synthetic.{Guid.NewGuid():N}"[..40];

        using var created = await SendAsync(client, HttpMethod.Post, Users, csrf,
            new { username, displayName = "Synthetic Enrollee", reason = "Synthetic onboarding", email = " Synthetic.Enrollee@Example.Invalid " });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var account = await ReadJsonAsync(created);
        var id = account.GetProperty("id").GetGuid();
        Assert.Equal("s•••@example.invalid", account.GetProperty("recoveryEmailHint").GetString());
        Assert.DoesNotContain("enrollee@", account.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // An inactive account cannot receive a link, so nobody can enroll before an administrator activates it.
        using var inactive = await SendAsync(client, HttpMethod.Post, $"{Users}/{id}/password-reset", csrf, new { reason = "Synthetic setup" });
        await AssertProblemAsync(inactive, HttpStatusCode.Conflict, "recovery.accountInactive");
        Assert.Empty(mail.Sent);

        using var activated = await SendAsync(client, HttpMethod.Post, $"{Users}/{id}/set-status", csrf,
            new { isActive = true, reason = "Synthetic start date", expectedVersion = account.GetProperty("version").GetString() });
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);

        using var sent = await SendAsync(client, HttpMethod.Post, $"{Users}/{id}/password-reset", csrf, new { reason = "Synthetic setup" });
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        var body = await ReadJsonAsync(sent);
        Assert.Equal("enrollment", body.GetProperty("purpose").GetString());
        Assert.Equal(["expiresAt", "purpose"], body.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        var message = Assert.Single(mail.Sent);
        Assert.Equal("synthetic.enrollee@example.invalid", message.ToAddress);
        Assert.True(message.Enrollment);
        var token = TokenOf(message);
        Assert.DoesNotContain(token, body.GetRawText(), StringComparison.Ordinal);

        using var anonymous = CreateClient(host);
        var anonymousCsrf = await GetCsrfAsync(anonymous);
        using var weak = await SendAsync(anonymous, HttpMethod.Post, Complete, anonymousCsrf, new { token, newPassword = "short" });
        var weakProblem = await AssertProblemAsync(weak, HttpStatusCode.BadRequest, "request.invalid");
        Assert.Contains("newPassword", weakProblem.GetRawText(), StringComparison.Ordinal);

        // A rejected password leaves the link usable.
        using var completed = await SendAsync(anonymous, HttpMethod.Post, Complete, anonymousCsrf, new { token, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.True((await ReadJsonAsync(completed)).GetProperty("requiresSignIn").GetBoolean());

        using var reused = await SendAsync(anonymous, HttpMethod.Post, Complete, await GetCsrfAsync(anonymous), new { token, newPassword = NewPassword });
        await AssertProblemAsync(reused, HttpStatusCode.BadRequest, "recovery.invalidToken");

        using var signIn = CreateClient(host);
        using var login = await LoginAsync(signIn, new StaffFixture(id, username, "Synthetic Enrollee", NewPassword), await GetCsrfAsync(signIn));
        var after = await GetAsync(client, $"{Users}/{id}");
        Assert.False(after.GetProperty("enrollmentPending").GetBoolean());
        Assert.False(after.GetProperty("mustChangePassword").GetBoolean());

        var issued = Assert.Single(await database.AuditAsync(admin.Id), row => row.Action == "auth.recovery.enrollmentIssued");
        using (var json = JsonDocument.Parse(issued.Json))
        {
            Assert.Equal(id.ToString(), json.RootElement.GetProperty("target_id").GetString());
            Assert.Equal("Synthetic setup", json.RootElement.GetProperty("reason").GetString());
        }
        Assert.Single(await database.AuditAsync(id), row => row.Action == "auth.recovery.enrollmentCompleted");
        Assert.DoesNotContain(token, string.Concat((await database.AuditAsync(admin.Id)).Select(row => row.Json)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResetKeepsTheOldPasswordUntilUsedWithdrawsEarlierLinksAndSignsTheAccountOut()
    {
        var mail = new CapturingMail();
        await using var host = CreateHost(mail);
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        using var targetClient = CreateClient(host);
        await SignInAsync(targetClient, target);

        var version = (await GetAsync(client, $"{Users}/{target.Id}")).GetProperty("version").GetString();
        using var email = await SendAsync(client, HttpMethod.Put, $"{Users}/{target.Id}/email", csrf,
            new { email = "reset.target@example.invalid", reason = "Synthetic contact update", expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, email.StatusCode);
        var changed = await ReadJsonAsync(email);
        Assert.Equal("r•••@example.invalid", changed.GetProperty("recoveryEmailHint").GetString());
        Assert.NotEqual(version, changed.GetProperty("version").GetString());

        // Changing where links go signs the account out, and the old version is now stale.
        using (var me = await targetClient.GetAsync("/api/v1/auth/me"))
        {
            await AssertProblemAsync(me, HttpStatusCode.Unauthorized, "auth.required");
        }
        using var stale = await SendAsync(client, HttpMethod.Put, $"{Users}/{target.Id}/email", csrf,
            new { email = "other@example.invalid", reason = "Synthetic retry", expectedVersion = version });
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "resource.staleVersion");

        using var first = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/password-reset", csrf, new { reason = "Synthetic forgot" });
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal("reset", (await ReadJsonAsync(first)).GetProperty("purpose").GetString());
        using var second = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/password-reset", csrf, new { reason = "Synthetic resend" });
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(2, mail.Sent.Count);
        var (withdrawn, current) = (TokenOf(mail.Sent.First()), TokenOf(mail.Sent.Last()));

        // A request alone changes nothing: the current password still works.
        using var stillWorks = CreateClient(host);
        using (await LoginAsync(stillWorks, target, await GetCsrfAsync(stillWorks)))
        {
        }

        using var anonymous = CreateClient(host);
        using var old = await SendAsync(anonymous, HttpMethod.Post, Complete, await GetCsrfAsync(anonymous), new { token = withdrawn, newPassword = NewPassword });
        await AssertProblemAsync(old, HttpStatusCode.BadRequest, "recovery.invalidToken");
        using var done = await SendAsync(anonymous, HttpMethod.Post, Complete, await GetCsrfAsync(anonymous), new { token = current, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);

        using (var me = await stillWorks.GetAsync("/api/v1/auth/me"))
        {
            await AssertProblemAsync(me, HttpStatusCode.Unauthorized, "auth.required");
        }
        using var oldPassword = CreateClient(host);
        using var refused = await PostLoginAsync(oldPassword, target.Username, target.Password);
        await AssertProblemAsync(refused, HttpStatusCode.Unauthorized, "auth.invalidCredentials");
        using var fresh = CreateClient(host);
        using (await LoginAsync(fresh, target with { Password = NewPassword }, await GetCsrfAsync(fresh)))
        {
        }

        Assert.Single(await database.AuditAsync(admin.Id), row => row.Action == "authorization.account.emailChanged");
        Assert.Equal(2, (await database.AuditAsync(admin.Id)).Count(row => row.Action == "auth.recovery.resetIssued"));
        Assert.Single(await database.AuditAsync(target.Id), row => row.Action == "auth.recovery.resetCompleted");
    }

    [Fact]
    public async Task RefusesMissingEmailSelfServiceUnauthorizedCallersAndInvalidInput()
    {
        var mail = new CapturingMail();
        await using var host = CreateHost(mail);
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);

        using var noEmail = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/password-reset", csrf, new { reason = "Synthetic" });
        await AssertProblemAsync(noEmail, HttpStatusCode.Conflict, "recovery.emailMissing");

        using var self = await SendAsync(client, HttpMethod.Post, $"{Users}/{admin.Id}/password-reset", csrf, new { reason = "Synthetic" });
        await AssertProblemAsync(self, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");
        var adminVersion = (await GetAsync(client, $"{Users}/{admin.Id}")).GetProperty("version").GetString();
        using var selfEmail = await SendAsync(client, HttpMethod.Put, $"{Users}/{admin.Id}/email", csrf,
            new { email = "self@example.invalid", reason = "Synthetic", expectedVersion = adminVersion });
        await AssertProblemAsync(selfEmail, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");

        var version = (await GetAsync(client, $"{Users}/{target.Id}")).GetProperty("version").GetString();
        foreach (var invalid in new[] { "not-an-address", "a@b", "Name <x@example.invalid>", "x@example.invalid, y@example.invalid" })
        {
            using var response = await SendAsync(client, HttpMethod.Put, $"{Users}/{target.Id}/email", csrf,
                new { email = invalid, reason = "Synthetic", expectedVersion = version });
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "request.invalid");
        }

        using var viewerClient = CreateClient(host);
        var viewerCsrf = await SignInAsync(viewerClient, target);
        using var viewer = await SendAsync(viewerClient, HttpMethod.Post, $"{Users}/{admin.Id}/password-reset", viewerCsrf, new { reason = "Synthetic" });
        await AssertProblemAsync(viewer, HttpStatusCode.Forbidden, "auth.forbidden");

        using var anonymous = CreateClient(host);
        var anonymousCsrf = await GetCsrfAsync(anonymous);
        foreach (var body in new[]
        {
            """{"token":"x","newPassword":"Synthetic-Recovery-Passphrase-2026!"}""",
            """{"token":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","newPassword":"Synthetic-Recovery-Passphrase-2026!"}"""
        })
        {
            using var response = await SendRawAsync(anonymous, HttpMethod.Post, Complete, anonymousCsrf, body);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "recovery.invalidToken");
        }
        using var extra = await SendRawAsync(anonymous, HttpMethod.Post, Complete, anonymousCsrf,
            """{"token":"x","newPassword":"Synthetic-Recovery-Passphrase-2026!","username":"x"}""");
        await AssertProblemAsync(extra, HttpStatusCode.BadRequest, "request.invalid");
        using var noCsrf = await SendRawAsync(anonymous, HttpMethod.Post, Complete, null, """{"token":"x","newPassword":"y"}""");
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        Assert.Empty(mail.Sent);
    }

    [Fact]
    public async Task ExpiredLinksAreRefused()
    {
        var mail = new CapturingMail();
        var clock = new SteppingClock();
        await using var host = database.CreateHost(clock, settings: Enabled,
            configureServices: services => services.AddSingleton<IStaffRecoveryMail>(mail));
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        await SetEmailAsync(client, csrf, target.Id, "expiry@example.invalid");
        using var sent = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/password-reset", csrf, new { reason = "Synthetic" });
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);

        clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        using var anonymous = CreateClient(host);
        using var expired = await SendAsync(anonymous, HttpMethod.Post, Complete, await GetCsrfAsync(anonymous),
            new { token = TokenOf(Assert.Single(mail.Sent)), newPassword = NewPassword });
        await AssertProblemAsync(expired, HttpStatusCode.BadRequest, "recovery.invalidToken");
    }

    [Fact]
    public async Task FailedDeliveryWithdrawsTheLink()
    {
        await using var host = CreateHost(new FailingMail());
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        await SetEmailAsync(client, csrf, target.Id, "undeliverable@example.invalid");

        using var sent = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/password-reset", csrf, new { reason = "Synthetic" });
        await AssertProblemAsync(sent, HttpStatusCode.BadGateway, "recovery.deliveryFailed");
        Assert.Single(await database.AuditAsync(admin.Id), row => row.Action == "auth.recovery.deliveryFailed");
    }

    [Fact]
    public async Task DisabledRecoveryIsUnavailableAndTheCompletionRouteLooksAbsent()
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);

        using var sent = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/password-reset", csrf, new { reason = "Synthetic" });
        await AssertProblemAsync(sent, HttpStatusCode.ServiceUnavailable, "recovery.unavailable");
        using var anonymous = CreateClient(host);
        using var complete = await SendAsync(anonymous, HttpMethod.Post, Complete, await GetCsrfAsync(anonymous),
            new { token = "x", newPassword = NewPassword });
        await AssertProblemAsync(complete, HttpStatusCode.NotFound, "resource.notFound");
    }

    private InventoryTestHost CreateHost(IStaffRecoveryMail mail) =>
        database.CreateHost(settings: Enabled, configureServices: services => services.AddSingleton(mail));

    private static async Task SetEmailAsync(HttpClient client, string csrf, Guid id, string email)
    {
        var version = (await GetAsync(client, $"{Users}/{id}")).GetProperty("version").GetString();
        using var response = await SendAsync(client, HttpMethod.Put, $"{Users}/{id}/email", csrf,
            new { email, reason = "Synthetic contact", expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string username, string password) =>
        await SendAsync(client, HttpMethod.Post, "/api/v1/auth/login", await GetCsrfAsync(client), new { username, password });

    private static string TokenOf(StaffRecoveryMessage message)
    {
        Assert.Equal("https://ims.example.invalid/recover", message.Link.GetLeftPart(UriPartial.Path));
        Assert.StartsWith("#token=", message.Link.Fragment, StringComparison.Ordinal);
        return message.Link.Fragment["#token=".Length..];
    }

    private sealed class CapturingMail : IStaffRecoveryMail
    {
        private readonly ConcurrentQueue<StaffRecoveryMessage> sent = new();
        public IReadOnlyCollection<StaffRecoveryMessage> Sent => sent.ToArray();

        public Task SendAsync(StaffRecoveryMessage message, CancellationToken cancellationToken)
        {
            sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    private sealed class FailingMail : IStaffRecoveryMail
    {
        public Task SendAsync(StaffRecoveryMessage message, CancellationToken cancellationToken) =>
            throw new SmtpException("Synthetic delivery failure");
    }

    private sealed class SteppingClock : TimeProvider
    {
        private long ticks = DateTimeOffset.UtcNow.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
}
