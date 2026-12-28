using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;

namespace GarageGroup.Internal.Timesheet;

internal static partial class AgentOptionReader
{
    private static YandexConnectOption? ReadYandexConnect(IConfigurationSection section)
    {
        if (section.Exists() is false)
        {
            return null;
        }

        var organizationId = RequireYandexValue(section, "OrganizationId");
        var executable = RequireYandexValue(section, "YcExecutable", allowWhitespace: true);
        var wikiRead = new WikiReadOption(RequireYandexValue(section.GetSection("Wiki"), "PageReadTool"));

        if (Path.IsPathFullyQualified(executable) is false)
        {
            throw new InvalidOperationException($"{section.Path}:YcExecutable must be an absolute path.");
        }

        var usersSection = section.GetSection("Users");
        var users = usersSection.GetChildren().Select(static user =>
        {
            if (long.TryParse(user["TelegramUserId"], out var telegramUserId) is false || telegramUserId <= 0)
            {
                throw new InvalidOperationException($"{user.Path}:TelegramUserId must be a positive Telegram sender ID.");
            }

            return new YandexConnectUser(telegramUserId, RequireYandexValue(user, "Profile"), RequireYandexValue(user, "CloudUserId"));
        }).ToArray();

        if (users.Length is not 2 ||
            users[0].TelegramUserId == users[1].TelegramUserId ||
            string.Equals(users[0].Profile, users[1].Profile, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(users[0].CloudUserId, users[1].CloudUserId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{usersSection.Path} must define two distinct Telegram users, CLI profiles, and Yandex user IDs.");
        }

        return new(organizationId, executable, wikiRead, users) { Connect = ReadYandexConnectEndpoint(section.GetSection("Connect")) };
    }

    private static YandexConnectEndpoint? ReadYandexConnectEndpoint(IConfigurationSection section)
    {
        if (section.Exists() is false)
        {
            return null;
        }

        var origin = RequireYandexValue(section, "PublicOrigin");
        if (Uri.TryCreate(origin, UriKind.Absolute, out var uri) is false || uri.Scheme != Uri.UriSchemeHttps ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
        {
            throw new InvalidOperationException($"{section.Path}:PublicOrigin must be an HTTPS origin.");
        }

        var directory = RequireYandexValue(section, "CredentialDirectory", allowWhitespace: true);
        if (Path.IsPathFullyQualified(directory) is false)
        {
            throw new InvalidOperationException($"{section.Path}:CredentialDirectory must be an absolute path on durable storage.");
        }

        return new(uri, RequireYandexValue(section, "FederationId"), directory);
    }

    private static string RequireYandexValue(IConfigurationSection section, string name, bool allowWhitespace = false)
    {
        var value = section[name]?.Trim();
        if (string.IsNullOrEmpty(value) || (allowWhitespace is false && value.Any(char.IsWhiteSpace)))
        {
            throw new InvalidOperationException($"{section.Path}:{name} must be a valid, non-empty value.");
        }

        return value;
    }
}
