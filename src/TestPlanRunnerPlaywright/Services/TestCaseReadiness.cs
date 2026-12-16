using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TestPlanRunner.Services;

internal static class TestCaseReadiness
{
    public static IReadOnlyList<string> Issues(JsonElement item)
    {
        var issues = new List<string>();
        if (!item.TryGetProperty("fields", out var fields) ||
            !fields.TryGetProperty("Microsoft.VSTS.TCM.Steps", out var steps) ||
            steps.ValueKind != JsonValueKind.String || !HasActionStep(steps.GetString()!))
            issues.Add("No nonblank Test Case action step was found.");

        var formats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        if (item.TryGetProperty("relations", out var relations) && relations.ValueKind == JsonValueKind.Array)
        {
            foreach (var relation in relations.EnumerateArray())
            {
                if (!relation.TryGetProperty("rel", out var rel) || rel.GetString() != "AttachedFile" ||
                    !relation.TryGetProperty("attributes", out var attributes) ||
                    !attributes.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
                    continue;
                var name = nameElement.GetString()!;
                var match = Regex.Match(name, @"^(.*)\.(xlsx|json)$", RegexOptions.IgnoreCase);
                if (!match.Success || match.Groups[1].Length == 0) continue;
                count++;
                if (!formats.Add(name))
                    issues.Add($"Multiple attachments share the workbook filename '{name}'.");
                if (!relation.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String ||
                    !Regex.IsMatch(url.GetString()!,
                        @"/_apis/wit/attachments/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}(?:\?|$)",
                        RegexOptions.IgnoreCase))
                    issues.Add($"Workbook attachment '{name}' has an invalid attachment ID.");
            }
        }
        if (count == 0) issues.Add("No .xlsx or .json file is attached directly to this Test Case.");
        return issues;
    }

    private static bool HasActionStep(string value)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(value), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 2_000_000
            });
            var document = XDocument.Load(reader);
            return document.Root?.Name == "steps" && document.Root.Elements("step").Any(step =>
            {
                var action = step.Elements("parameterizedString").FirstOrDefault()?.Value ?? "";
                return !string.IsNullOrWhiteSpace(WebUtility.HtmlDecode(Regex.Replace(action, "<[^>]*>", "")));
            });
        }
        catch (XmlException)
        {
            return false;
        }
    }
}
