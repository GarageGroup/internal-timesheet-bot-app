using System;
using System.Collections.Generic;
using System.Linq;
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
// The block stays in the history with the identifiers, so when the user answers with a number, the model takes the item
// from its own message and does not search again. Items of the same name get a detail that tells them apart
internal static partial class AgentChoiceHtml
{
    private const string NumberAttribute = "number";

    private const string FinProjectAttribute = "fin";

    // Adds what the service knows about every item: the number of an incident and the project it is accounted for.
    // The values come from tool results, not from the model
    internal static string Enrich(string text, Func<string, AgentEntity?> findEntity)
        =>
        ChoiceRegex().Replace(
            text,
            match =>
            {
                var attributes = match.Groups["attributes"].Value;
                var entity = findEntity.Invoke(ReadAttribute(attributes, "id"));

                if (entity is null)
                {
                    return match.Value;
                }

                var builder = new StringBuilder("<choice").Append(RemoveAttributes(attributes).TrimEnd());
                AppendAttribute(builder, NumberAttribute, entity.Number);
                AppendAttribute(builder, FinProjectAttribute, entity.FinProject);

                return builder.Append('>').Append(match.Groups["value"].Value).Append("</choice>").ToString();
            });

    // Returns the answer with every block replaced by a numbered list
    internal static string Expand(string text)
        =>
        BlockRegex().Replace(text, static match => Render(match.Groups["body"].Value));

    private static string Render(string body)
    {
        var items = ChoiceRegex().Matches(body)
            .Select(
                static match => new Choice(
                    Type: ReadAttribute(match.Groups["attributes"].Value, "type"),
                    Name: Decode(match.Groups["value"].Value),
                    Number: ReadAttribute(match.Groups["attributes"].Value, NumberAttribute),
                    FinProject: ReadAttribute(match.Groups["attributes"].Value, FinProjectAttribute)))
            .Where(static item => item.Name.Length > 0)
            .ToArray();

        if (items.Length is 0)
        {
            return string.Empty;
        }

        // An item needs a detail only if another item of the list looks the same
        var repeated = items
            .GroupBy(static item => (item.Type.ToUpperInvariant(), item.Name.ToUpperInvariant()))
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .ToHashSet();

        var builder = new StringBuilder("<ol>");
        foreach (var item in items)
        {
            _ = builder.Append("<li>");

            if (AgentProjectTypeIcon.Find(item.Type) is string icon)
            {
                _ = builder.Append(AgentRichHtml.Encode(icon)).Append(' ');
            }

            _ = builder.Append("<b>").Append(AgentRichHtml.Encode(item.Name)).Append("</b>");

            var detail = item.Number.Length > 0 ? item.Number : item.FinProject;
            if (detail.Length > 0 && repeated.Contains((item.Type.ToUpperInvariant(), item.Name.ToUpperInvariant())))
            {
                _ = builder.Append(" (").Append(AgentRichHtml.Encode(detail)).Append(')');
            }

            _ = builder.Append("</li>");
        }

        return builder.Append("</ol>").ToString();
    }

    private static void AppendAttribute(StringBuilder builder, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) is false)
        {
            _ = builder.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(value.Trim())).Append('"');
        }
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

    // The details are always written by this class: a value the model may have put there is dropped
    private static string RemoveAttributes(string attributes)
        =>
        AttributeRegex().Replace(
            attributes,
            static attribute => attribute.Groups["name"].Value.ToLowerInvariant() is NumberAttribute or FinProjectAttribute
                ? string.Empty
                : attribute.Value);

    private static string Decode(string value)
        =>
        WebUtility.HtmlDecode(InnerTagRegex().Replace(value, string.Empty)).Trim();

    private sealed record class Choice(string Type, string Name, string Number, string FinProject);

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
