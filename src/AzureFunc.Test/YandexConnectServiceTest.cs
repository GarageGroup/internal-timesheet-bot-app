using System;
using System.Text.Json;
using GarageGroup.Infra.Telegram.Bot;
using ModelContextProtocol.Protocol;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class YandexConnectServiceTest
{
    private static readonly YandexConnectOption Option = new("test-org", "test-yc", new WikiReadOption("read-page"));

    [Theory]
    [InlineData(11)]
    [InlineData(33)]
    public static void FindSenderId_AnyPrivateChatSender_ExpectSenderId(long senderId)
    {
        var update = CreateUpdate(senderId, BotChatType.Private);

        Assert.Equal(senderId, YandexConnectService.FindSenderId(Option, update));
    }

    [Theory]
    [InlineData(11, BotChatType.Group)]
    [InlineData(22, BotChatType.Supergroup)]
    public static void FindSenderId_GroupChat_ExpectNoSender(long senderId, BotChatType chatType)
    {
        var update = CreateUpdate(senderId, chatType);

        Assert.Null(YandexConnectService.FindSenderId(Option, update));
    }

    [Fact]
    public static void FindSenderId_BotSender_ExpectNoSender()
    {
        var update = CreateUpdate(11, BotChatType.Private, isBot: true);

        Assert.Null(YandexConnectService.FindSenderId(Option, update));
    }

    [Fact]
    public static void FindSenderId_MissingMessageSender_ExpectNoSender()
    {
        var update = CreateUpdate(11, BotChatType.Private, includeSender: false);

        Assert.Null(YandexConnectService.FindSenderId(Option, update));
    }

    [Fact]
    public static void FindSenderId_DisabledPilot_ExpectNoSender()
    {
        var update = CreateUpdate(11, BotChatType.Private);

        Assert.Null(YandexConnectService.FindSenderId(null, update));
    }

    [Theory]
    [InlineData(11, "tg-11")]
    [InlineData(123456789, "tg-123456789")]
    public static void GetProfileName_TelegramUser_ExpectGeneratedProfileName(long userId, string expected)
    {
        Assert.Equal(expected, YandexConnectStore.GetProfileName(userId));
    }

    [Theory]
    [InlineData("""{"identity":{"cloud_uid":"test-a"},"username":"user-a"}""", "test-a", "user-a")]
    [InlineData("""{"identity":{"cloud_uid":"test-b"}}""", "test-b", null)]
    public static void ParseIdentity_CurrentUserResponse_ExpectCloudUidAndUsername(string json, string? cloudUid, string? username)
    {
        using var document = JsonDocument.Parse(json);

        var identity = YandexConnectService.ParseIdentity(document.RootElement);
        Assert.Equal(cloudUid, identity.CloudUid);
        Assert.Equal(username, identity.Username);
    }

    [Theory]
    [InlineData("""{"identity":{}}""")]
    [InlineData("""{"identity":{"cloud_uid":null}}""")]
    [InlineData("""{"identity":{"cloud_uid":""}}""")]
    [InlineData("""{"identity":{"uid":"test-a"}}""")]
    [InlineData("""{"username":"user-a"}""")]
    [InlineData("""{"error":"denied"}""")]
    public static void ParseIdentity_MissingCloudUid_ExpectNoCloudUid(string json)
    {
        using var document = JsonDocument.Parse(json);

        var identity = YandexConnectService.ParseIdentity(document.RootElement);
        Assert.Null(identity.CloudUid);
    }

    [Theory]
    [InlineData("test-a", true)]
    [InlineData("test-b", false)]
    [InlineData(null, false)]
    public static void MatchesIdentity_SavedCloudUid_ExpectOnlyExactMatch(string? savedCloudUid, bool expected)
    {
        var identity = new YandexConnectIdentity(YandexConnectStatus.Success, "test-a");

        Assert.Equal(expected, identity.Matches(savedCloudUid));
    }

    [Fact]
    public static void MatchesIdentity_MissingCloudUid_ExpectNoMatch()
    {
        var identity = new YandexConnectIdentity(YandexConnectStatus.Success);

        Assert.False(identity.Matches("test-a"));
    }

    [Fact]
    public static void IsPageReadTool_OtherOrWriteOperation_ExpectRejected()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{}}""");
        var other = new Tool { Name = "other", InputSchema = schema.RootElement };
        var write = new Tool
        {
            Name = "read-page",
            InputSchema = schema.RootElement,
            Annotations = new() { DestructiveHint = true }
        };

        Assert.False(YandexConnectService.IsPageReadTool("read-page", other));
        Assert.False(YandexConnectService.IsPageReadTool("read-page", write));
    }

    [Fact]
    public static void GetPageText_McpErrorEmbeddedInSuccess_ExpectNoPage()
    {
        var result = new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = """{"error":"Access denied","content":"restricted"}""" }]
        };

        Assert.Null(YandexConnectService.GetPageText(result));
    }

    [Fact]
    public static void GetPageText_AllowedPage_ExpectTitleAndContent()
    {
        var result = new CallToolResult
        {
            Content = [new TextContentBlock { Text = """{"title":"Test page","content":"Allowed text"}""" }]
        };

        Assert.Equal("Test page\n\nAllowed text", YandexConnectService.GetPageText(result));
    }

    private static ChatUpdate CreateUpdate(long senderId, BotChatType chatType, bool includeSender = true, bool isBot = false)
    {
        var user = new BotUser(id: senderId, isBot: isBot, firstName: "Test");
        var chat = new BotChat(id: 10, type: chatType);
        return new(updateId: 1, user: user, chat: chat)
        {
            Message = new(messageId: 2, date: DateTime.UtcNow, chat: chat)
            {
                From = includeSender ? user : null,
                Text = "/wiki sample/page"
            }
        };
    }
}
