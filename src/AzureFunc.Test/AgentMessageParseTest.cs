using System;
using GarageGroup.Infra.Telegram.Bot;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

// Which command handles an update: the welcome is only for commands, images go to the agent with their caption,
// and edited or unsupported messages get a hint
public static class AgentMessageParseTest
{
    private static readonly BotUser User = new(id: 15, isBot: false, firstName: "Ivan") { LanguageCode = "ru" };

    private static readonly BotChat Chat = new(id: 27, type: BotChatType.Private);

    private static readonly AgentMessageCommand MessageCommand = new(null!, null!, null!);

    [Fact]
    public static void WelcomeParse_StartCommand_ExpectWelcome()
    {
        var update = Update(Message("/start", new BotMessageEntity(BotMessageEntityType.BotCommand, 0, 6)));

        Assert.True(new WelcomeCommand(new("https://example/image.png")).Parse(update).IsPresent);
        Assert.True(MessageCommand.Parse(update).IsAbsent);
    }

    [Fact]
    public static void WelcomeParse_PhotoOrEditedMessage_ExpectNoWelcome()
    {
        var welcome = new WelcomeCommand(new("https://example/image.png"));

        Assert.True(welcome.Parse(Update(PhotoMessage("спиши по скриншоту"))).IsAbsent);
        Assert.True(welcome.Parse(new ChatUpdate(updateId: 1, user: User, chat: Chat) { EditedMessage = Message("исправил") }).IsAbsent);
    }

    [Fact]
    public static void MessageParse_PhotoWithCaption_ExpectLargestSizeAndCaptionAsText()
    {
        var input = MessageCommand.Parse(Update(PhotoMessage("спиши по скриншоту"))).OrThrow();

        Assert.Equal("big", input.ImageFileId);
        Assert.Equal("image/jpeg", input.ImageMimeType);
        Assert.Equal(90_000, input.ImageFileSize);
        Assert.Equal("спиши по скриншоту", input.Text);
        Assert.Equal(string.Empty, input.VoiceFileId);
    }

    [Fact]
    public static void MessageParse_PhotoWithoutCaption_ExpectImageWithEmptyText()
    {
        var input = MessageCommand.Parse(Update(PhotoMessage(null))).OrThrow();

        Assert.Equal("big", input.ImageFileId);
        Assert.Equal(string.Empty, input.Text);
    }

    [Fact]
    public static void MessageParse_ImageDocument_ExpectImage()
    {
        var message = Message(null);
        message = message with
        {
            Document = new("doc", "doc-unique", 120_000) { MimeType = "image/PNG", FileName = "screen.png" },
            Caption = "что тут?"
        };

        var input = MessageCommand.Parse(Update(message)).OrThrow();

        Assert.Equal("doc", input.ImageFileId);
        Assert.Equal("image/png", input.ImageMimeType);
        Assert.Equal("что тут?", input.Text);
    }

    [Fact]
    public static void MessageParse_PdfDocument_ExpectUnsupportedMessage()
    {
        var update = Update(Message(null) with { Document = new("doc", "doc-unique", 120_000) { MimeType = "application/pdf" } });

        Assert.True(MessageCommand.Parse(update).IsAbsent);
        Assert.Equal(AgentUnsupportedMessageKind.Unsupported, new AgentUnsupportedMessageCommand().Parse(update).OrThrow().Kind);
    }

    [Fact]
    public static void UnsupportedParse_EditedMessage_ExpectEditedHintAndNoAgentMessage()
    {
        var update = new ChatUpdate(updateId: 1, user: User, chat: Chat) { EditedMessage = Message("спиши 3 часа") };

        Assert.True(MessageCommand.Parse(update).IsAbsent);
        Assert.Equal(AgentUnsupportedMessageKind.Edited, new AgentUnsupportedMessageCommand().Parse(update).OrThrow().Kind);
    }

    [Fact]
    public static void UnsupportedParse_UpdateWithoutMessage_ExpectNoHint()
        =>
        Assert.Equal(
            AgentUnsupportedMessageKind.None,
            new AgentUnsupportedMessageCommand().Parse(new ChatUpdate(updateId: 1, user: User, chat: Chat)).OrThrow().Kind);

    private static ChatUpdate Update(BotMessage message)
        =>
        new(updateId: 1, user: User, chat: Chat)
        {
            Message = message
        };

    private static BotMessage Message(string? text, params BotMessageEntity[] entities)
        =>
        new(messageId: 7, date: new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc), chat: Chat)
        {
            From = User,
            Text = text,
            Entities = entities
        };

    private static BotMessage PhotoMessage(string? caption)
        =>
        Message(null) with
        {
            Photo = [new("small", "small-unique", 90, 90, 2_000), new("big", "big-unique", 1280, 720, 90_000)],
            Caption = caption
        };
}
