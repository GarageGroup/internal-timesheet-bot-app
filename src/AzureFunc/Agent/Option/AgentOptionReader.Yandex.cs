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

        return new(organizationId, executable, wikiRead) { Connect = ReadYandexConnectEndpoint(section.GetSection("Connect")) };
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
