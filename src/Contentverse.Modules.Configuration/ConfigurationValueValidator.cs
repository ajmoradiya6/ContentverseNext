using System.Text.Json;

namespace Contentverse.Modules.Configuration;

public static class ConfigurationValueValidator
{
    public static void Validate(ConfigurationValueType type, JsonElement value, JsonElement validation)
    {
        var typeIsValid = type switch
        {
            ConfigurationValueType.String => value.ValueKind == JsonValueKind.String,
            ConfigurationValueType.Integer => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            ConfigurationValueType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            ConfigurationValueType.Json => value.ValueKind is not JsonValueKind.Undefined,
            _ => false
        };

        if (!typeIsValid)
        {
            throw new ArgumentException($"Configuration value must be a {type}.");
        }

        if (type == ConfigurationValueType.Integer)
        {
            var number = value.GetInt64();
            if (validation.TryGetProperty("minimum", out var minimum) && number < minimum.GetInt64())
            {
                throw new ArgumentException($"Configuration value cannot be less than {minimum.GetInt64()}.");
            }
            if (validation.TryGetProperty("maximum", out var maximum) && number > maximum.GetInt64())
            {
                throw new ArgumentException($"Configuration value cannot be greater than {maximum.GetInt64()}.");
            }
            if (validation.TryGetProperty("enum", out var allowed) &&
                !allowed.EnumerateArray().Any(candidate => candidate.TryGetInt64(out var item) && item == number))
            {
                throw new ArgumentException("Configuration value is not in the allowed value set.");
            }
        }

        if (type == ConfigurationValueType.String)
        {
            var text = value.GetString()!;
            if (validation.TryGetProperty("maxLength", out var maxLength) && text.Length > maxLength.GetInt32())
            {
                throw new ArgumentException($"Configuration value cannot exceed {maxLength.GetInt32()} characters.");
            }
            if (validation.TryGetProperty("enum", out var allowed) &&
                !allowed.EnumerateArray().Any(candidate =>
                    string.Equals(candidate.GetString(), text, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Configuration value is not in the allowed value set.");
            }
            if (validation.TryGetProperty("format", out var format))
            {
                ValidateStringFormat(text, format.GetString());
            }
        }
    }

    private static void ValidateStringFormat(string value, string? format)
    {
        var allowEmpty = format is "uri-or-empty" or "email-or-empty";
        if (allowEmpty && string.IsNullOrEmpty(value))
        {
            return;
        }

        if (format is "uri" or "uri-or-empty")
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                throw new ArgumentException("Configuration value must be an absolute HTTP or HTTPS URI.");
            }
            return;
        }

        if (format is "email" or "email-or-empty")
        {
            try
            {
                var address = new System.Net.Mail.MailAddress(value);
                if (!string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase))
                {
                    throw new FormatException();
                }
            }
            catch (FormatException)
            {
                throw new ArgumentException("Configuration value must be a valid email address.");
            }
        }
    }
}
