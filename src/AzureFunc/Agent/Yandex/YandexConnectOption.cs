using System;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class YandexConnectOption(string OrganizationId, string YcExecutable, WikiReadOption Wiki, YandexConnectUser[] Users)
{
    public YandexConnectEndpoint? Connect { get; init; }
}

internal sealed record class WikiReadOption(string PageReadTool);

internal sealed record class YandexConnectUser(long TelegramUserId, string Profile, string CloudUserId);

internal sealed record class YandexConnectEndpoint(Uri PublicOrigin, string FederationId, string CredentialDirectory);
