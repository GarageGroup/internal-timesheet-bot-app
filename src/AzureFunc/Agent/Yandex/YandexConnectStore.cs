using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Data.Tables;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class YandexConnectRuntime(YandexConnectStore? Store);

internal sealed record class YandexConnection(string Home, string? CloudUid);

internal sealed class YandexConnectStore(YandexConnectEndpoint option, TableClient table, IAgentTokenProtector protector)
{
    internal const string TableName = "TimesheetBotYandexConnect";
    internal const string Pending = "pending";
    internal const string Queued = "queued";
    internal const string Starting = "starting";
    internal const string Ready = "ready";
    internal const string Received = "received";
    internal const string Connected = "connected";
    internal const string Failed = "failed";
    private const string Partition = "YandexConnect";

    internal YandexConnectEndpoint Option => option;

    internal async Task<Uri> CreateLinkAsync(long userId, long chatId, string locale, CancellationToken cancellationToken)
    {
        var invite = CreateSecret();
        var row = new TableEntity(Partition, Hash(invite))
        {
            ["UserId"] = userId,
            ["ChatId"] = chatId,
            ["Locale"] = locale,
            ["Status"] = Pending,
            ["Expires"] = DateTimeOffset.UtcNow.AddMinutes(10)
        };
        _ = await table.CreateIfNotExistsAsync(cancellationToken).ConfigureAwait(false);
        _ = await table.AddEntityAsync(row, cancellationToken).ConfigureAwait(false);
        return new(option.PublicOrigin, "wiki-connect?lang=" + (locale == "ru" ? "ru" : "en") + "#" + invite);
    }

    internal async Task<TableEntity?> ReadAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            var response = await table.GetEntityIfExistsAsync<TableEntity>(Partition, id, cancellationToken: cancellationToken).ConfigureAwait(false);
            return response.HasValue ? response.Value : null;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            // The first Connect Yandex request creates the table.
            return null;
        }
    }

    internal async Task<bool> UpdateAsync(TableEntity row, CancellationToken cancellationToken)
    {
        try
        {
            _ = await table.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (RequestFailedException e) when (e.Status is 404 or 412)
        {
            return false;
        }
    }

    internal async Task<YandexConnection?> GetConnectionAsync(long userId, CancellationToken cancellationToken)
    {
        var row = await ReadAsync(ConnectionKey(userId), cancellationToken).ConfigureAwait(false);
        var id = row?.GetString("HomeId");
        return IsId(id) is false ? null : new(GetHome(id!), row!.GetString("CloudUid"));
    }

    internal string GetHome(string id)
        => IsId(id) ? Path.Combine(option.CredentialDirectory, id) : throw new ArgumentException("Invalid enrollment ID.", nameof(id));

    internal async Task ActivateAsync(TableEntity session, CancellationToken cancellationToken)
    {
        var active = new TableEntity(Partition, ConnectionKey(GetUserId(session))) { ["HomeId"] = session.RowKey };
        if (session.GetString("CloudUid") is { Length: > 0 } cloudUid)
        {
            active["CloudUid"] = cloudUid;
        }

        if (session.GetString("Username") is { Length: > 0 } username)
        {
            active["Username"] = username;
        }

        ClearSensitive(session);
        session["Status"] = Connected;
        _ = await table.SubmitTransactionAsync(
            [new(TableTransactionActionType.UpsertReplace, active), new(TableTransactionActionType.UpdateReplace, session, session.ETag)],
            cancellationToken).ConfigureAwait(false);
    }

    internal void SetSensitive(TableEntity row, string property, string value)
        => row[property] = protector.Protect(value, GetUserId(row));

    internal string? GetSensitive(TableEntity row, string property)
        => row.GetString(property) is { } value ? protector.Unprotect(value, GetUserId(row)) : null;

    internal static void ClearSensitive(TableEntity row)
    {
        _ = row.Remove("Authorization");
        _ = row.Remove("Callback");
    }

    internal static bool IsLive(TableEntity? row)
        => row?.GetDateTimeOffset("Expires") > DateTimeOffset.UtcNow;

    internal static long GetUserId(TableEntity row) => row.GetInt64("UserId")!.Value;

    internal static string GetProfileName(long userId) => "tg-" + userId.ToString(CultureInfo.InvariantCulture);

    internal static string CreateSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    internal static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static bool IsId(string? value)
        => value is { Length: 64 } && value.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0;

    internal static bool IsAuthorized(TableEntity? row, string? secret)
        => IsLive(row) && IsId(secret) && row!.GetString("HelperHash") is { } expected &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(Hash(secret!)));

    // The active row "user-<TelegramId>" keeps the enrollment home ID and the Yandex identity (cloud_uid and
    // username) that the Wiki current-user endpoint returned when the user connected.
    private static string ConnectionKey(long userId) => "user-" + userId.ToString(CultureInfo.InvariantCulture);
}
