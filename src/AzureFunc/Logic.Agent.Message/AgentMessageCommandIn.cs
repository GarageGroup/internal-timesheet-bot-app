using System;
using GarageGroup.Infra.Telegram.Bot;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class AgentMessageCommandIn(
    int TelegramUpdateId,
    long TelegramUserId,
    long TelegramChatId,
    string Text,
    string VoiceFileId,
    string VoiceMimeType,
    long VoiceFileSize,
    string Locale) : IChatCommandIn<Unit>
{
    public static string Type { get; } = "AgentMessage";

    // A photo or an image file; Text is its caption then
    public string ImageFileId { get; init; } = string.Empty;

    public string ImageMimeType { get; init; } = string.Empty;

    public long ImageFileSize { get; init; }
}
