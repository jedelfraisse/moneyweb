using Delfraisse.Mail;
using MimeKit;

namespace MoneyWeb.Blazor.Services.Email;

/// <summary>
/// The "Smtp" section of appsettings (Host, Port, From, Username, Password, EnableSsl), read the same way everywhere:
/// once as the shared mail package's starting values (never the password), and once at startup by
/// <see cref="RunAsync"/>, which copies it, password included, into MailSettings when no account is saved there yet.
/// After that the account is edited on Admin → Email, and Smtp:Password can come out of appsettings.
/// </summary>
public static class LegacyMailImport
{
    public static MailAccount? FromConfig(IConfiguration config)
    {
        var host = config["Smtp:Host"]?.Trim();
        var username = config["Smtp:Username"]?.Trim();
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username))
            return null;

        var port = int.TryParse(config["Smtp:Port"], out var p) && p > 0 ? p : 25;
        string fromAddress = username;
        string? fromName = "MoneyWeb";
        if (!string.IsNullOrWhiteSpace(config["Smtp:From"]) && MailboxAddress.TryParse(config["Smtp:From"], out var from))
        {
            fromAddress = from.Address;
            if (!string.IsNullOrWhiteSpace(from.Name))
                fromName = from.Name;
        }

        return new MailAccount
        {
            Host = host,
            Port = port,
            UseSsl = bool.TryParse(config["Smtp:EnableSsl"], out var ssl) && ssl,
            Username = username,
            FromAddress = fromAddress,
            FromName = fromName,
        };
    }

    public static async Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        var storage = services.GetRequiredService<IMailSettingsStorage>();
        if (await storage.GetAsync(MailAccountStore.AccountKey, cancellationToken) is not null)
            return;

        var config = services.GetRequiredService<IConfiguration>();
        if (FromConfig(config) is not { } account)
            return;

        var password = config["Smtp:Password"];
        await services.GetRequiredService<MailAccountStore>()
            .ImportAsync(account, string.IsNullOrEmpty(password) ? null : password, cancellationToken);
        logger.LogInformation("Moved the mail account {Account} to the shared mail settings (password {Password}).",
            account.Username, string.IsNullOrEmpty(password) ? "not moved" : "moved");
    }
}
