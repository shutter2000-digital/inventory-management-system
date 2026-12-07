using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace Inventory.Infrastructure.Identity;

/// <summary>
/// Email password setup and reset (proposed, ADR 028). Disabled unless <see cref="Enabled"/> is set and the sender is
/// configured. Supply SMTP credentials through environment configuration, never source control.
/// </summary>
public sealed class StaffRecoveryOptions
{
    public const string Section = "Identity:Recovery";

    public bool Enabled { get; set; }
    /// <summary>The absolute HTTPS origin staff open, for example https://ims.example.invalid.</summary>
    public string? PublicBaseUrl { get; set; }
    public TimeSpan EnrollmentLifetime { get; set; } = TimeSpan.FromHours(72);
    public TimeSpan ResetLifetime { get; set; } = TimeSpan.FromHours(1);
    public string? FromAddress { get; set; }
    public string FromName { get; set; } = "Inventory Management";
    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 587;
    public bool SmtpStartTls { get; set; } = true;
    public string? SmtpUsername { get; set; }
    public string? SmtpPassword { get; set; }
    /// <summary>Development and test only: write each message as an .eml file here instead of sending it.</summary>
    public string? PickupDirectory { get; set; }

    internal Uri? BaseUri => Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        && uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) ? uri : null;

    public bool IsConfigured => Enabled && BaseUri is not null && MailAddress.TryCreate(FromAddress, out _)
        && (!string.IsNullOrWhiteSpace(SmtpHost) || !string.IsNullOrWhiteSpace(PickupDirectory))
        && EnrollmentLifetime > TimeSpan.Zero && ResetLifetime > TimeSpan.Zero;
}

public sealed record StaffRecoveryMessage(string ToAddress, string DisplayName, Uri Link, bool Enrollment, DateTimeOffset ExpiresAt);

public interface IStaffRecoveryMail
{
    Task SendAsync(StaffRecoveryMessage message, CancellationToken cancellationToken);
}

internal sealed class SmtpStaffRecoveryMail(IOptions<StaffRecoveryOptions> options) : IStaffRecoveryMail
{
    public async Task SendAsync(StaffRecoveryMessage message, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var mail = new MailMessage(new MailAddress(settings.FromAddress!, settings.FromName), new MailAddress(message.ToAddress))
        {
            Subject = message.Enrollment ? "Set your Inventory Management password" : "Reset your Inventory Management password",
            Body = Body(message),
            IsBodyHtml = false
        };
        using var client = new SmtpClient();
        if (!string.IsNullOrWhiteSpace(settings.PickupDirectory))
        {
            Directory.CreateDirectory(settings.PickupDirectory);
            client.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            client.PickupDirectoryLocation = Path.GetFullPath(settings.PickupDirectory);
        }
        else
        {
            client.Host = settings.SmtpHost!;
            client.Port = settings.SmtpPort;
            client.EnableSsl = settings.SmtpStartTls;
            client.DeliveryMethod = SmtpDeliveryMethod.Network;
            if (!string.IsNullOrEmpty(settings.SmtpUsername))
            {
                client.Credentials = new NetworkCredential(settings.SmtpUsername, settings.SmtpPassword);
            }
        }
        await client.SendMailAsync(mail, cancellationToken);
    }

    // Plain text with no account data beyond the display name; the link is the only secret.
    private static string Body(StaffRecoveryMessage message) => $"""
        Hello {message.DisplayName},

        {(message.Enrollment ? "An administrator created your Inventory Management account." : "An administrator started a password reset for your Inventory Management account.")}
        Open this link to choose your password. It works once and expires at {message.ExpiresAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC.

        {message.Link}

        If you did not expect this message, do not open the link. Tell your administrator.
        """;
}
