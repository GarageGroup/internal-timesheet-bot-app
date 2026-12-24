using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentOptionReaderTest
{
    [Fact]
    public static void Read_OnlyFoundryIsConfigured_ExpectDefaults()
    {
        var actual = AgentOptionReader.Read(BuildConfiguration([]));

        Assert.Empty(actual.Tools);
        Assert.Null(actual.SignIn);
        Assert.Null(actual.Voice);
        Assert.Equal(2000, actual.Message.MaxTextLength);
        Assert.Equal(500, actual.Message.MaxScheduledRequestLength);
        Assert.Equal(10, actual.Message.MaxScheduledRequestCount);
        Assert.Equal(300, actual.Message.MaxRuleLength);
        Assert.Equal(20, actual.Message.MaxRuleCount);
        Assert.Equal(20, actual.Message.MaxHistoryMessageCount);
        Assert.Equal("TimesheetBotAgentConversation", actual.Storage.ConversationTableName);
        Assert.Equal("TimesheetBotAgentScheduledRequest", actual.Storage.ScheduledRequestTableName);
        Assert.Equal("https://ai.azure.com/.default", actual.Foundry.TokenScope);
    }

    [Fact]
    public static void Read_ScheduledRequestTableNameIsConfigured_ExpectConfiguredName()
    {
        var actual = AgentOptionReader.Read(
            BuildConfiguration(new() { ["Agent:Storage:ScheduledRequestTableName"] = "SyntheticScheduledRequests" }));

        Assert.Equal("SyntheticScheduledRequests", actual.Storage.ScheduledRequestTableName);
    }

    [Fact]
    public static void Read_ScheduledRequestTableNameIsInvalid_ExpectErrorWithSettingName()
    {
        const string key = "Agent:Storage:ScheduledRequestTableName";
        var error = Assert.Throws<InvalidOperationException>(
            () => AgentOptionReader.Read(BuildConfiguration(new() { [key] = "invalid-name" })));

        Assert.Contains(key, error.Message);
    }

    [Theory]
    [InlineData("Agent:Foundry:ProjectEndpoint")]
    [InlineData("Agent:Foundry:ModelId")]
    public static void Read_FoundryIsNotConfigured_ExpectInvalidOperationException(string key)
        =>
        Assert.Throws<InvalidOperationException>(
            () => AgentOptionReader.Read(BuildConfiguration(new() { [key] = string.Empty })));

    [Fact]
    public static void Read_VoiceIsConfigured_ExpectParsedVoiceWithDeploymentAsDefaultModel()
    {
        var actual = AgentOptionReader.Read(
            BuildConfiguration(
                new()
                {
                    ["Agent:Voice:Endpoint"] = "https://ai.example.openai.azure.com/",
                    ["Agent:Voice:DeploymentName"] = "whisper"
                }));

        Assert.Equal(new("https://ai.example.openai.azure.com/"), actual.Voice?.Endpoint);
        Assert.Equal("whisper", actual.Voice?.DeploymentName);
        Assert.Equal("whisper", actual.Voice?.ModelId);
    }

    [Fact]
    public static void Read_ToolsAreConfigured_ExpectParsedTools()
    {
        var actual = AgentOptionReader.Read(
            BuildConfiguration(
                new()
                {
                    ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true",
                    ["Agent:SignIn:TenantId"] = "tenant",
                    ["Agent:SignIn:ClientId"] = "client",
                    ["Agent:SignIn:RedirectUri"] = "https://apim.example/oauth2/callback",
                    ["Agent:SignIn:TokenEncryptionKey"] = Convert.ToBase64String(new byte[32]),
                    ["Agent:Tools:0:Name"] = "Timesheet",
                    ["Agent:Tools:0:Type"] = "OpenApi",
                    ["Agent:Tools:0:Url"] = "https://apim.example/swagger/swagger.json",
                    ["Agent:Tools:0:BaseAddress"] = "https://apim.example/timesheet/",
                    ["Agent:Tools:0:Audience"] = "api://timesheet",
                    ["Agent:Tools:0:SubscriptionKey"] = "key",
                    ["Agent:Tools:0:SpecificationSubscriptionKey"] = "specification-key",
                    ["Agent:Tools:0:AllowedOperations:0"] = "GetTimesheets",
                    ["Agent:Tools:0:ExcludedOperations:0"] = "SignOut",
                    ["Agent:Tools:0:NoConfirmationOperations:0"] = "GetTimesheets",
                    ["Agent:Tools:1:Name"] = "Docs",
                    ["Agent:Tools:1:Type"] = "mcp",
                    ["Agent:Tools:1:Url"] = "https://apim.example/docs/mcp"
                }));

        Assert.Equal("UseDevelopmentStorage=true", actual.Storage.ConnectionString);
        Assert.Equal("https://ai.azure.com/.default", actual.Foundry.TokenScope);

        Assert.Collection(
            actual.Tools,
            tool =>
            {
                Assert.Equal("Timesheet", tool.Name);
                Assert.Equal(AgentToolType.OpenApi, tool.Type);
                Assert.Equal(new Uri("https://apim.example/timesheet/"), tool.BaseAddress);
                Assert.Equal("api://timesheet", tool.Audience);
                Assert.Equal("key", tool.SubscriptionKey);
                Assert.Equal("specification-key", tool.SpecificationSubscriptionKey);
                Assert.Equal(["GetTimesheets"], tool.AllowedOperations);
                Assert.Equal(["SignOut"], tool.ExcludedOperations);
                Assert.Equal(["GetTimesheets"], tool.NoConfirmationOperations);
            },
            tool =>
            {
                Assert.Equal("Docs", tool.Name);
                Assert.Equal(AgentToolType.Mcp, tool.Type);
                Assert.Null(tool.Audience);
                Assert.Empty(tool.AllowedOperations);
            });
    }

    [Theory]
    [InlineData("SubscriptionKey")]
    [InlineData("Audience")]
    public static void Read_ToolHasCredentialAndHttpBaseAddress_ExpectInvalidOperationException(string credential)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:Tools:0:Name"] = "Timesheet",
            ["Agent:Tools:0:Type"] = "OpenApi",
            ["Agent:Tools:0:Url"] = "https://apim.example/swagger/swagger.json",
            ["Agent:Tools:0:BaseAddress"] = "http://apim.example/timesheet/",
            [$"Agent:Tools:0:{credential}"] = "test-value"
        };

        var exception = Assert.Throws<InvalidOperationException>(() => AgentOptionReader.Read(BuildConfiguration(settings)));

        Assert.Contains("Agent tool 'Timesheet' BaseAddress must use HTTPS", exception.Message);
    }

    [Theory]
    [InlineData("https://apim.example/timesheet/", "test-key")]
    [InlineData("http://apim.example/timesheet/", null)]
    public static void Read_ToolBaseAddressIsAllowed_ExpectParsedTool(string baseAddress, string? subscriptionKey)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:Tools:0:Name"] = "Timesheet",
            ["Agent:Tools:0:Type"] = "OpenApi",
            ["Agent:Tools:0:Url"] = "https://apim.example/swagger/swagger.json",
            ["Agent:Tools:0:BaseAddress"] = baseAddress,
            ["Agent:Tools:0:SubscriptionKey"] = subscriptionKey
        };

        var tool = Assert.Single(AgentOptionReader.Read(BuildConfiguration(settings)).Tools);

        Assert.Equal(new Uri(baseAddress), tool.BaseAddress);
        Assert.Equal(subscriptionKey, tool.SubscriptionKey);
    }

    [Theory]
    [InlineData("Mcp", "Audience")]
    [InlineData("Mcp", "SubscriptionKey")]
    [InlineData("OpenApi", "SpecificationSubscriptionKey")]
    public static void Read_ToolSendsCredentialToHttpUrl_ExpectInvalidOperationException(string type, string credential)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:Tools:0:Name"] = "ExternalTool",
            ["Agent:Tools:0:Type"] = type,
            ["Agent:Tools:0:Url"] = "http://tools.example/endpoint",
            ["Agent:Tools:0:BaseAddress"] = "https://tools.example/api/",
            [$"Agent:Tools:0:{credential}"] = "test-value"
        };

        var exception = Assert.Throws<InvalidOperationException>(() => AgentOptionReader.Read(BuildConfiguration(settings)));

        Assert.Contains("Agent tool 'ExternalTool' Url must use HTTPS", exception.Message);
    }

    [Theory]
    [InlineData("Mcp", "https://tools.example/endpoint", "api://external-tool", null, null, null)]
    [InlineData("Mcp", "https://tools.example/endpoint", null, "test-key", null, null)]
    [InlineData("Mcp", "http://tools.example/endpoint", null, null, null, null)]
    [InlineData("OpenApi", "https://tools.example/spec", null, null, "test-spec-key", "http://tools.example/api/")]
    [InlineData("OpenApi", "http://tools.example/spec", "api://external-tool", "test-key", null, "https://tools.example/api/")]
    public static void Read_ToolUrlIsAllowed_ExpectParsedTool(
        string type, string url, string? audience, string? subscriptionKey, string? specificationSubscriptionKey, string? baseAddress)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:SignIn:TenantId"] = "tenant",
            ["Agent:SignIn:ClientId"] = "client",
            ["Agent:SignIn:RedirectUri"] = "https://tools.example/oauth2/callback",
            ["Agent:SignIn:TokenEncryptionKey"] = Convert.ToBase64String(new byte[32]),
            ["Agent:Tools:0:Name"] = "ExternalTool",
            ["Agent:Tools:0:Type"] = type,
            ["Agent:Tools:0:Url"] = url,
            ["Agent:Tools:0:BaseAddress"] = baseAddress,
            ["Agent:Tools:0:Audience"] = audience,
            ["Agent:Tools:0:SubscriptionKey"] = subscriptionKey,
            ["Agent:Tools:0:SpecificationSubscriptionKey"] = specificationSubscriptionKey
        };

        var tool = Assert.Single(AgentOptionReader.Read(BuildConfiguration(settings)).Tools);

        Assert.Equal(new Uri(url), tool.Url);
        Assert.Equal(baseAddress, tool.BaseAddress?.AbsoluteUri);
        Assert.Equal(audience, tool.Audience);
        Assert.Equal(subscriptionKey, tool.SubscriptionKey);
        Assert.Equal(specificationSubscriptionKey, tool.SpecificationSubscriptionKey);
    }

    [Theory]
    [InlineData("Agent:Tools:0:BaseAddress", "")]
    [InlineData("Agent:Tools:0:Name", "time sheet")]
    [InlineData("Agent:Tools:0:Type", "Soap")]
    [InlineData("Agent:Tools:0:Url", "swagger.json")]
    public static void Read_ToolIsInvalid_ExpectInvalidOperationException(string key, string value)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:Tools:0:Name"] = "Timesheet",
            ["Agent:Tools:0:Type"] = "OpenApi",
            ["Agent:Tools:0:Url"] = "https://apim.example/swagger/swagger.json",
            ["Agent:Tools:0:BaseAddress"] = "https://apim.example/timesheet/",
            [key] = value
        };

        _ = Assert.Throws<InvalidOperationException>(() => AgentOptionReader.Read(BuildConfiguration(settings)));
    }

    [Fact]
    public static void Read_ToolNamesAreDuplicated_ExpectInvalidOperationException()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:Tools:0:Name"] = "Docs",
            ["Agent:Tools:0:Type"] = "Mcp",
            ["Agent:Tools:0:Url"] = "https://apim.example/docs/mcp",
            ["Agent:Tools:1:Name"] = "docs",
            ["Agent:Tools:1:Type"] = "Mcp",
            ["Agent:Tools:1:Url"] = "https://apim.example/other/mcp"
        };

        _ = Assert.Throws<InvalidOperationException>(() => AgentOptionReader.Read(BuildConfiguration(settings)));
    }

    [Fact]
    public static void Read_SignInIsConfigured_ExpectParsedSignInWithAgentIdentityByDefault()
    {
        var actual = AgentOptionReader.Read(
            BuildConfiguration(
                new()
                {
                    ["Agent:Foundry:ManagedIdentityClientId"] = "agent-identity",
                    ["Agent:SignIn:TenantId"] = "tenant",
                    ["Agent:SignIn:ClientId"] = "client",
                    ["Agent:SignIn:RedirectUri"] = "https://apim.example/oauth2/callback",
                    ["Agent:SignIn:TokenEncryptionKey"] = Convert.ToBase64String(new byte[32])
                }));

        Assert.NotNull(actual.SignIn);
        Assert.Equal("tenant", actual.SignIn.TenantId);
        Assert.Equal("client", actual.SignIn.ClientId);
        Assert.Equal(new Uri("https://apim.example/oauth2/callback"), actual.SignIn.RedirectUri);
        Assert.Equal(32, actual.SignIn.TokenEncryptionKey.Length);
        Assert.Equal("agent-identity", actual.SignIn.ManagedIdentityClientId);
        Assert.Null(actual.SignIn.ClientSecret);
    }

    [Fact]
    public static void Read_SignInClientSecretIsConfigured_ExpectClientSecret()
    {
        // Generated for every run: no secret, even a fake one, is kept in the repository
        var clientSecret = Guid.NewGuid().ToString("N");

        var actual = AgentOptionReader.Read(
            BuildConfiguration(
                new()
                {
                    ["Agent:SignIn:TenantId"] = "tenant",
                    ["Agent:SignIn:ClientId"] = "client",
                    ["Agent:SignIn:ClientSecret"] = clientSecret,
                    ["Agent:SignIn:RedirectUri"] = "https://local.example/oauth2/callback",
                    ["Agent:SignIn:TokenEncryptionKey"] = Convert.ToBase64String(new byte[32])
                }));

        Assert.Equal(clientSecret, actual.SignIn?.ClientSecret);
    }

    [Theory]
    [InlineData("Agent:SignIn:TenantId", "")]
    [InlineData("Agent:SignIn:RedirectUri", "http://apim.example/oauth2/callback")]
    [InlineData("Agent:SignIn:TokenEncryptionKey", "not base64")]
    [InlineData("Agent:SignIn:TokenEncryptionKey", "AAAA")]
    public static void Read_SignInIsInvalid_ExpectInvalidOperationException(string key, string value)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:SignIn:TenantId"] = "tenant",
            ["Agent:SignIn:ClientId"] = "client",
            ["Agent:SignIn:RedirectUri"] = "https://apim.example/oauth2/callback",
            ["Agent:SignIn:TokenEncryptionKey"] = Convert.ToBase64String(new byte[32]),
            [key] = value
        };

        _ = Assert.Throws<InvalidOperationException>(() => AgentOptionReader.Read(BuildConfiguration(settings)));
    }

    [Fact]
    public static void Read_ToolRequiresUserTokenAndSignInIsNotConfigured_ExpectInvalidOperationException()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:Tools:0:Name"] = "Timesheet",
            ["Agent:Tools:0:Type"] = "OpenApi",
            ["Agent:Tools:0:Url"] = "https://apim.example/swagger/swagger.json",
            ["Agent:Tools:0:BaseAddress"] = "https://apim.example/timesheet/",
            ["Agent:Tools:0:Audience"] = "api://timesheet"
        };

        _ = Assert.Throws<InvalidOperationException>(() => AgentOptionReader.Read(BuildConfiguration(settings)));
    }

    [Fact]
    public static void Read_HealthIsConfigured_ExpectTimesheetHealthAddressAndKey()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:Health:TimesheetUrl"] = "https://apim.example/health/timesheet",
            ["Agent:Health:SubscriptionKey"] = "health-key"
        };

        var actual = AgentOptionReader.Read(BuildConfiguration(settings));

        Assert.Equal("https://apim.example/health/timesheet", actual.Health.TimesheetUrl?.AbsoluteUri);
        Assert.Equal("health-key", actual.Health.SubscriptionKey);
    }

    [Fact]
    public static void Read_HealthIsNotConfigured_ExpectNoTimesheetHealthAddress()
    {
        var actual = AgentOptionReader.Read(BuildConfiguration([]));

        Assert.Null(actual.Health.TimesheetUrl);
        Assert.Null(actual.Health.SubscriptionKey);
    }

    [Theory]
    [InlineData("health/timesheet")]
    [InlineData("http://apim.example/health/timesheet")]
    public static void Read_HealthAddressIsNotAbsoluteHttps_ExpectException(string url)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Agent:Health:TimesheetUrl"] = url
        };

        _ = Assert.Throws<InvalidOperationException>(() => AgentOptionReader.Read(BuildConfiguration(settings)));
    }

    [Fact]
    public static void Read_CustomMessageLimits_ExpectConfiguredValues()
    {
        var option = AgentOptionReader.Read(BuildConfiguration(new()
        {
            ["Agent:Message:MaxTextLength"] = "4096",
            ["Agent:Message:MaxScheduledRequestLength"] = "3500",
            ["Agent:Message:MaxScheduledRequestCount"] = "15",
            ["Agent:Message:MaxRuleLength"] = "1000",
            ["Agent:Message:MaxRuleCount"] = "25"
        }));

        Assert.Equal(4096, option.Message.MaxTextLength);
        Assert.Equal(3500, option.Message.MaxScheduledRequestLength);
        Assert.Equal(15, option.Message.MaxScheduledRequestCount);
        Assert.Equal(1000, option.Message.MaxRuleLength);
        Assert.Equal(25, option.Message.MaxRuleCount);

        var prompt = AgentPromptProvider.ApplyLimits(AgentPromptProvider.ReadPackagedTemplate(), option.Message);

        Assert.Contains("3500 символов", prompt);
        Assert.Contains("на пользователя — 15", prompt);
        Assert.Contains("1000 символов", prompt);
        Assert.Contains("25 правил", prompt);
        Assert.DoesNotContain("{{Max", prompt);
    }

    [Theory]
    [InlineData("MaxTextLength", "0")]
    [InlineData("MaxScheduledRequestLength", "-1")]
    [InlineData("MaxScheduledRequestCount", "0")]
    [InlineData("MaxRuleLength", "0")]
    [InlineData("MaxRuleCount", "-1")]
    [InlineData("MaxRuleCount", "invalid")]
    public static void Read_InvalidMessageLimit_ExpectKeyInError(string name, string value)
    {
        var key = $"Agent:Message:{name}";
        var error = Assert.Throws<InvalidOperationException>(() => AgentOptionReader.Read(BuildConfiguration(new() { [key] = value })));

        Assert.Contains(key, error.Message);
    }

    // The chat model settings are always required, so every configuration starts from them
    private static IConfiguration BuildConfiguration(Dictionary<string, string?> settings)
    {
        var values = new Dictionary<string, string?>
        {
            ["Agent:Foundry:ProjectEndpoint"] = "https://foundry.example/api/projects/test",
            ["Agent:Foundry:ModelId"] = "gpt-test"
        };

        foreach (var setting in settings)
        {
            values[setting.Key] = setting.Value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
