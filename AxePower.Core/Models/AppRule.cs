using System.Text.Json.Serialization;

namespace AxePower.Core.Models;

public class AppRule
{
    [JsonPropertyName("executableName")]
    public string ExecutableName { get; set; } = string.Empty;

    [JsonPropertyName("targetMode")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PowerMode TargetMode { get; set; } = PowerMode.Beast;

    /// <summary>Optional display-only title on the Game Mode card; never changes ExecutableName.</summary>
    [JsonPropertyName("customDisplayName")]
    public string? CustomDisplayName { get; set; }

    /// <summary>Optional custom thumbnail image path for the Game Mode card.</summary>
    [JsonPropertyName("customThumbnailPath")]
    public string? CustomThumbnailPath { get; set; }
}
