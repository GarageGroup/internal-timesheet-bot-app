using System;
using System.Linq;

namespace GarageGroup.Internal.Timesheet;

// The buttons of a confirmation card send their text as a regular message, and the user may type the same word.
// The text is compared without the icon, the case and the punctuation: "✅ Подтвердить", "подтвердить", "Confirm."
internal static class AgentActionDecisionText
{
    private static readonly string[] ConfirmWords = ["подтвердить", "confirm"];

    private static readonly string[] CancelWords = ["отменить", "cancel"];

    // Returns true if the text is a decision about the prepared action
    internal static bool TryParse(string? text, out bool isConfirmed)
    {
        var word = new string([.. (text ?? string.Empty).Where(char.IsLetter)]).ToLowerInvariant();

        isConfirmed = ConfirmWords.Contains(word, StringComparer.Ordinal);
        return isConfirmed || CancelWords.Contains(word, StringComparer.Ordinal);
    }
}
