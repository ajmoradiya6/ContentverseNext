namespace Contentverse.Modules.Repository;

public enum AdvancedSearchOperator
{
    Equals,
    NotEquals,
    Contains,
    StartsWith,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    IsTrue,
    IsFalse,
    ContainsAny,
    IsEmpty,
    IsNotEmpty
}

public enum AdvancedSearchScope
{
    PropertiesAndIndexFields,
    DocumentContent,
    All
}

public sealed record AdvancedSearchField(
    Guid DocumentTypeId,
    string DocumentTypeName,
    string FieldKey,
    string Label,
    string FieldType,
    IReadOnlyList<string> Options,
    string Category = "Document",
    bool IsSystemManaged = false);

public sealed record AdvancedSearchFieldCriterion(
    string FieldKey,
    AdvancedSearchOperator Operator,
    string? Value);

public sealed record AdvancedSearchCriteria(
    Guid RoomId,
    Guid? DocumentTypeId,
    string? Name,
    string? Status,
    DateTimeOffset? CreatedFrom,
    DateTimeOffset? CreatedTo,
    IReadOnlyList<AdvancedSearchFieldCriterion> Fields,
    string? Keyword = null,
    AdvancedSearchScope Scope = AdvancedSearchScope.PropertiesAndIndexFields);

public sealed record AdvancedSearchRequest(
    AdvancedSearchCriteria Criteria,
    int Skip,
    int Take);

public sealed record SavedAdvancedSearch(
    Guid SavedSearchId,
    string Name,
    AdvancedSearchCriteria Criteria,
    long RowVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveAdvancedSearchCommand(
    Guid? SavedSearchId,
    string TenantId,
    string UserId,
    string Name,
    AdvancedSearchCriteria Criteria,
    long? ExpectedRowVersion);

public sealed class AdvancedSearchValidationException(string message) : ArgumentException(message);
public sealed class SavedSearchConcurrencyException(string message) : InvalidOperationException(message);

public static class AdvancedSearchValidator
{
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<AdvancedSearchOperator>> Operators =
        new Dictionary<string, IReadOnlySet<AdvancedSearchOperator>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Text"] = Set(AdvancedSearchOperator.Equals, AdvancedSearchOperator.NotEquals,
                AdvancedSearchOperator.Contains, AdvancedSearchOperator.StartsWith,
                AdvancedSearchOperator.IsEmpty, AdvancedSearchOperator.IsNotEmpty),
            ["MultilineText"] = Set(AdvancedSearchOperator.Equals, AdvancedSearchOperator.NotEquals,
                AdvancedSearchOperator.Contains, AdvancedSearchOperator.StartsWith,
                AdvancedSearchOperator.IsEmpty, AdvancedSearchOperator.IsNotEmpty),
            ["Email"] = Set(AdvancedSearchOperator.Equals, AdvancedSearchOperator.NotEquals,
                AdvancedSearchOperator.Contains, AdvancedSearchOperator.StartsWith,
                AdvancedSearchOperator.IsEmpty, AdvancedSearchOperator.IsNotEmpty),
            ["User"] = Set(AdvancedSearchOperator.Equals, AdvancedSearchOperator.NotEquals,
                AdvancedSearchOperator.Contains, AdvancedSearchOperator.StartsWith,
                AdvancedSearchOperator.IsEmpty, AdvancedSearchOperator.IsNotEmpty),
            ["Select"] = Set(AdvancedSearchOperator.Equals, AdvancedSearchOperator.NotEquals,
                AdvancedSearchOperator.IsEmpty, AdvancedSearchOperator.IsNotEmpty),
            ["MultiSelect"] = Set(AdvancedSearchOperator.ContainsAny,
                AdvancedSearchOperator.IsEmpty, AdvancedSearchOperator.IsNotEmpty),
            ["Number"] = Comparable(),
            ["Currency"] = Comparable(),
            ["AutoSequence"] = Comparable(),
            ["Date"] = Comparable(),
            ["DateTime"] = Comparable(),
            ["Checkbox"] = Set(AdvancedSearchOperator.IsTrue, AdvancedSearchOperator.IsFalse,
                AdvancedSearchOperator.IsEmpty, AdvancedSearchOperator.IsNotEmpty)
        };

    public static void EnsureValid(
        AdvancedSearchRequest request,
        IReadOnlyList<AdvancedSearchField> availableFields)
    {
        if (request.Criteria.RoomId == Guid.Empty)
            throw new AdvancedSearchValidationException("Select a room.");
        if (request.Skip < 0 || request.Take is < 1 or > 200)
            throw new AdvancedSearchValidationException("Search paging is invalid.");
        if (request.Criteria.Name?.Trim().Length > 200)
            throw new AdvancedSearchValidationException("Document name search cannot exceed 200 characters.");
        if (request.Criteria.Keyword?.Trim().Length > 500)
            throw new AdvancedSearchValidationException("Keyword search cannot exceed 500 characters.");
        if (!string.IsNullOrWhiteSpace(request.Criteria.Status)
            && request.Criteria.Status is not ("Active" or "Archived"))
            throw new AdvancedSearchValidationException("Document status must be Active or Archived.");
        if (request.Criteria.CreatedFrom > request.Criteria.CreatedTo)
            throw new AdvancedSearchValidationException("Created-from date cannot be after created-to date.");
        if (request.Criteria.Fields.Count > 20)
            throw new AdvancedSearchValidationException("A search can contain at most 20 metadata criteria.");
        if (request.Criteria.Fields.GroupBy(field => field.FieldKey, StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Count() > 1))
            throw new AdvancedSearchValidationException("Each metadata field can appear only once.");
        var fields = availableFields.ToDictionary(field => field.FieldKey, StringComparer.OrdinalIgnoreCase);
        if (request.Criteria.DocumentTypeId is null
            && request.Criteria.Fields.Any(criterion =>
                fields.TryGetValue(criterion.FieldKey, out var field)
                && field.DocumentTypeId != Guid.Empty))
            throw new AdvancedSearchValidationException(
                "Select a Document Type before adding customer-defined index-field criteria.");
        foreach (var criterion in request.Criteria.Fields)
        {
            if (!fields.TryGetValue(criterion.FieldKey, out var field))
                throw new AdvancedSearchValidationException(
                    $"Metadata field '{criterion.FieldKey}' is unavailable or not searchable.");
            if (!Operators.TryGetValue(field.FieldType, out var allowed)
                || !allowed.Contains(criterion.Operator))
                throw new AdvancedSearchValidationException(
                    $"Operator '{criterion.Operator}' is not valid for {field.Label}.");
            ValidateValue(field, criterion);
        }
    }

    public static IReadOnlySet<AdvancedSearchOperator> OperatorsFor(string fieldType)
        => Operators.GetValueOrDefault(fieldType) ?? new HashSet<AdvancedSearchOperator>();

    private static void ValidateValue(
        AdvancedSearchField field,
        AdvancedSearchFieldCriterion criterion)
    {
        if (criterion.Operator is AdvancedSearchOperator.IsEmpty
            or AdvancedSearchOperator.IsNotEmpty
            or AdvancedSearchOperator.IsTrue
            or AdvancedSearchOperator.IsFalse)
            return;
        if (string.IsNullOrWhiteSpace(criterion.Value))
            throw new AdvancedSearchValidationException($"Enter a value for {field.Label}.");
        var value = criterion.Value.Trim();
        if (value.Length > 500)
            throw new AdvancedSearchValidationException($"Search value for {field.Label} is too long.");
        if (field.FieldType is "Number" or "Currency" or "AutoSequence"
            && !decimal.TryParse(value, System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out _))
            throw new AdvancedSearchValidationException($"{field.Label} requires a number.");
        if (field.FieldType == "Date"
            && !DateOnly.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            throw new AdvancedSearchValidationException($"{field.Label} requires a date.");
        if (field.FieldType == "DateTime"
            && !DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out _))
            throw new AdvancedSearchValidationException($"{field.Label} requires a date and time.");
        if (field.FieldType == "Select"
            && field.Options.Count > 0
            && !field.Options.Contains(value, StringComparer.OrdinalIgnoreCase))
            throw new AdvancedSearchValidationException($"{field.Label} contains an unavailable option.");
        if (field.FieldType == "MultiSelect")
        {
            var selected = value.Split(
                ',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (selected.Length == 0)
                throw new AdvancedSearchValidationException($"Select at least one value for {field.Label}.");
            if (field.Options.Count > 0
                && selected.Any(item => !field.Options.Contains(item, StringComparer.OrdinalIgnoreCase)))
                throw new AdvancedSearchValidationException($"{field.Label} contains an unavailable option.");
        }
    }

    private static IReadOnlySet<AdvancedSearchOperator> Comparable()
        => Set(AdvancedSearchOperator.Equals, AdvancedSearchOperator.NotEquals,
            AdvancedSearchOperator.GreaterThan, AdvancedSearchOperator.GreaterThanOrEqual,
            AdvancedSearchOperator.LessThan, AdvancedSearchOperator.LessThanOrEqual,
            AdvancedSearchOperator.IsEmpty, AdvancedSearchOperator.IsNotEmpty);

    private static IReadOnlySet<AdvancedSearchOperator> Set(params AdvancedSearchOperator[] values)
        => values.ToHashSet();
}
