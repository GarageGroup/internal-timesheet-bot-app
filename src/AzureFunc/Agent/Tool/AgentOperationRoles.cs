using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace GarageGroup.Internal.Timesheet;

internal sealed class AgentOperationRoles
{
    private readonly Dictionary<string, string[]> requirements = new(StringComparer.OrdinalIgnoreCase);

    internal int Count => requirements.Count;

    internal bool IsAllowed(string? operation, string[] roles)
        =>
        Count is 0 || (string.IsNullOrWhiteSpace(operation) is false &&
            (requirements.TryGetValue(operation, out var required) is false || required.Any(roles.Contains)));

    internal static AgentOperationRoles Parse(byte[] content)
    {
        var result = new AgentOperationRoles();
        using var document = JsonDocument.Parse(content);

        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var method in path.Value.EnumerateObject())
            {
                if (method.Value.ValueKind is not JsonValueKind.Object ||
                    method.Value.TryGetProperty("x-required-roles", out var roles) is false)
                {
                    continue;
                }

                var id = method.Value.GetProperty("operationId").GetString();
                if (string.IsNullOrWhiteSpace(id))
                {
                    throw new JsonException("A role-protected operation must have an operationId.");
                }

                result.requirements.Add(id, ReadArray(roles));
            }
        }

        return result;
    }

    // Only controls tool visibility. APIM and the service validate the token independently.
    internal static string[] ReadTokenRoles(string? token)
    {
        if (token?.Split('.') is not [_, var payload, _] || Base64Url.IsValid(payload) is false)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(payload));

            return document.RootElement.ValueKind is JsonValueKind.Object &&
                document.RootElement.TryGetProperty("roles", out var roles) ? ReadArray(roles) : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string[] ReadArray(JsonElement roles)
        =>
        roles.ValueKind is JsonValueKind.Array
            ? roles.EnumerateArray().Where(static item => item.ValueKind is JsonValueKind.String)
                .Select(static item => item.GetString().OrEmpty()).Where(static value => string.IsNullOrWhiteSpace(value) is false).ToArray()
            : [];
}
