using System;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class YandexConnectOption(string OrganizationId, string YcExecutable, WikiReadOption Wiki)
{
    public YandexConnectEndpoint? Connect { get; init; }
}

internal sealed record class WikiReadOption(string PageReadTool);

internal sealed record class YandexConnectEndpoint(Uri PublicOrigin, string FederationId, string CredentialDirectory);
