using System;
using System.Text.Json;
using GarageGroup.Infra.Telegram.Bot;
using ModelContextProtocol.Protocol;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class YandexConnectServiceTest
{
    private static readonly YandexConnectOption Option = new(
        "test-org", "test-yc", new WikiReadOption("read-page"),
        [new(11, "wiki-a", "test-a"), new(22, "wiki-b", "test-b")]);

    [Theory]
    [InlineData(11, "wiki-a")]
    [InlineData(22, "wiki-b")]
    public static void FindUser_EnrolledPrivateSender_ExpectBoundProfile(long senderId, string profile)
    {
        var update = CreateUpdate(senderId, BotChatType.Private);

        Assert.Equal(profile, YandexConnectService.FindUser(Option, update)?.Profile);
    }

    [Theory]
    [InlineData(33, BotChatType.Private)]
    [InlineData(11, BotChatType.Group)]
    [InlineData(22, BotChatType.Supergroup)]
    public static void FindUser_UnlinkedSenderOrGroupChat_ExpectNoProfile(long senderId, BotChatType chatType)
    {
        var update = CreateUpdate(senderId, chatType);

        Assert.Null(YandexConnectService.FindUser(Option, update));
    }

    [Fact]
    public static void FindUser_MissingMessageSender_ExpectNoProfile()
    {
        var update = CreateUpdate(11, BotChatType.Private, includeSender: false);

        Assert.Null(YandexConnectService.FindUser(Option, update));
    }

    [Theory]
    [InlineData("test-a", true)]
    [InlineData("test-b", false)]
    public static void MatchesIdentity_ProfileToken_ExpectOnlyBoundCloudUser(string cloudUserId, bool expected)
    {
        using var document = JsonDocument.Parse("""{"identity":{"cloud_uid":"test-a"}}""");

        Assert.Equal(expected, YandexConnectService.MatchesIdentity(document.RootElement, cloudUserId));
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

    private static ChatUpdate CreateUpdate(long senderId, BotChatType chatType, bool includeSender = true)
    {
        var user = new BotUser(id: senderId, isBot: false, firstName: "Test");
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
