using System;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GarageGroup.Internal.Timesheet;

// The model offers projects to choose from as data, and this class turns the block into a numbered list:
//
// <choices>
//   <choice id="839bb7ea-6e1f-4ba0-a5fb-a63769a20e65" type="Incident">Dataflow has an error</choice>
// </choices>
//
// The user does not see the identifiers, but the block stays in the history with them. So when the user answers
// with a number, the model takes the item from its own message and does not search again,
// even if several items have the same name
internal static partial class AgentChoiceHtml
{
    // Returns the answer with every block replaced by a numbered list
    internal static string Expand(string text)
        =>
        BlockRegex().Replace(text, static match => Render(match.Groups["body"].Value));

    private static string Render(string body)
    {
        var builder = new StringBuilder();

        foreach (Match match in ChoiceRegex().Matches(body))
        {
            var name = Decode(match.Groups["value"].Value);
            if (name.Length is 0)
            {
                continue;
            }

            _ = builder.Append("<li>");

            if (AgentProjectTypeIcon.Find(ReadAttribute(match.Groups["attributes"].Value, "type")) is string icon)
            {
                _ = builder.Append(AgentRichHtml.Encode(icon)).Append(' ');
            }

            _ = builder.Append("<b>").Append(AgentRichHtml.Encode(name)).Append("</b></li>");
        }

        return builder.Length is 0 ? string.Empty : "<ol>" + builder + "</ol>";
    }

    private static string ReadAttribute(string attributes, string name)
    {
        foreach (Match attribute in AttributeRegex().Matches(attributes))
        {
            if (string.Equals(attribute.Groups["name"].Value, name, StringComparison.OrdinalIgnoreCase))
            {
                return WebUtility.HtmlDecode(attribute.Groups["value"].Value).Trim();
            }
        }

        return string.Empty;
    }

    private static string Decode(string value)
        =>
        WebUtility.HtmlDecode(InnerTagRegex().Replace(value, string.Empty)).Trim();

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline;

    [GeneratedRegex(@"<choices[^>]*>(?<body>.*?)</choices>", Options)]
    private static partial Regex BlockRegex();

    [GeneratedRegex(@"<choice(?!s)(?<attributes>[^>]*)>(?<value>.*?)</choice>", Options)]
    private static partial Regex ChoiceRegex();

    [GeneratedRegex("""\s*\b(?<name>[A-Za-z-]+)="(?<value>[^"]*)" """, Options | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"</?[A-Za-z][^<>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex InnerTagRegex();
}
