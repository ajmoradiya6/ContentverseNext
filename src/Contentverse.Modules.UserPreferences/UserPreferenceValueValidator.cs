using System.Text.Json;
using Contentverse.Modules.Configuration;

namespace Contentverse.Modules.UserPreferences;

public static class UserPreferenceValueValidator
{
    public static void Validate(UserPreferenceValueType type, JsonElement value, JsonElement validation)
    {
        ConfigurationValueValidator.Validate(
            Enum.Parse<ConfigurationValueType>(type.ToString(), true), value, validation);
    }
}
