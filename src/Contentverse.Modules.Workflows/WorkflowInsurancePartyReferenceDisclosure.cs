using System.Text.Json;

namespace Contentverse.Modules.Workflows;

public static class WorkflowInsurancePartyReferenceDisclosure
{
    private static readonly IReadOnlySet<string> SupportedOperations = new HashSet<string>(
        ["insurance.claim.duplicates.find", "insurance.claim.create"], StringComparer.Ordinal);

    public static bool TryParse(
        IReadOnlyDictionary<string, string> configuration,
        string? operation,
        out IReadOnlyList<string> roleCodes,
        out string? error)
    {
        roleCodes = [];
        error = null;
        var json = configuration.GetValueOrDefault("partyReferenceRoleCodesJson")?.Trim();
        var confirmed = string.Equals(
            configuration.GetValueOrDefault("partyReferenceDisclosureConfirmed")?.Trim(),
            "true", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
        {
            if (confirmed)
            {
                error = "Select participant roles before authorizing external party-reference disclosure.";
                return false;
            }
            return true;
        }
        if (json.Length > 2_000)
        {
            error = "Party-reference role selection cannot exceed 2000 characters.";
            return false;
        }
        if (!SupportedOperations.Contains(operation ?? string.Empty))
        {
            error = "Structured party references are available only for duplicate-search and claim-create operations.";
            return false;
        }
        if (!confirmed)
        {
            error = "Explicitly authorize disclosure of the selected participant external references.";
            return false;
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                error = "Party-reference roles must be a JSON array.";
                return false;
            }
            var values = document.RootElement.EnumerateArray().Take(21).ToArray();
            if (values.Length is < 1 or > 20)
            {
                error = "Choose between 1 and 20 participant roles for party-reference disclosure.";
                return false;
            }
            var parsed = new List<string>(values.Length);
            foreach (var value in values)
            {
                var role = value.ValueKind == JsonValueKind.String
                    ? value.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(role) || role.Length > 80
                    || !char.IsAsciiLetterOrDigit(role[0])
                    || role.Any(character => !char.IsAsciiLetterOrDigit(character)
                        && character is not ('.' or '_' or '-')))
                {
                    error = "Party-reference role codes must use 1-80 letters, numbers, dots, underscores, or hyphens.";
                    return false;
                }
                parsed.Add(role);
            }
            if (parsed.Distinct(StringComparer.OrdinalIgnoreCase).Count() != parsed.Count)
            {
                error = "Party-reference role codes must be unique.";
                return false;
            }
            roleCodes = parsed;
            return true;
        }
        catch (JsonException)
        {
            error = "Party-reference roles must be valid JSON.";
            return false;
        }
    }
}
