using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Reads and writes the state file of ADR 0009: the feature states of the last synchronization with the Node.
/// </summary>
internal static class FeatureStateFile
{
    internal const int CurrentFormatVersion = 1;

    internal sealed class Content
    {
        [JsonPropertyName("formatVersion")]
        public int FormatVersion { get; set; }

        [JsonPropertyName("applicationName")]
        public string? ApplicationName { get; set; }

        [JsonPropertyName("environmentName")]
        public string? EnvironmentName { get; set; }

        [JsonPropertyName("synchronizedAt")]
        public DateTimeOffset SynchronizedAt { get; set; }

        [JsonPropertyName("states")]
        public Dictionary<string, bool>? States { get; set; }
    }

    /// <summary>Outcome of reading the file at startup; <see cref="States"/> is set only when it can be used.</summary>
    internal sealed class ReadResult
    {
        public Dictionary<string, bool>? States { get; set; }

        public DateTimeOffset? SynchronizedAt { get; set; }

        /// <summary>Why the file is not used; <c>null</c> when it is.</summary>
        public string? Problem { get; set; }

        /// <summary>The file does not exist, e.g. before the first synchronization.</summary>
        public bool Missing { get; set; }
    }

    internal static ReadResult Read(string path, string applicationName, string environmentName, TimeSpan? maxAge, DateTimeOffset now)
    {
        if (!File.Exists(path))
        {
            return new ReadResult { Missing = true, Problem = "the file does not exist yet" };
        }

        Content? content;
        try
        {
            content = JsonSerializer.Deserialize<Content>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ReadResult { Problem = $"it cannot be read ({ex.Message})" };
        }

        if (content?.States is null || content.FormatVersion != CurrentFormatVersion)
        {
            return new ReadResult { Problem = $"its format is not supported (format version {content?.FormatVersion.ToString() ?? "missing"})" };
        }

        if (!string.Equals(content.ApplicationName, applicationName, StringComparison.Ordinal) ||
            !string.Equals(content.EnvironmentName, environmentName, StringComparison.Ordinal))
        {
            return new ReadResult
            {
                SynchronizedAt = content.SynchronizedAt,
                Problem = $"it belongs to application '{content.ApplicationName}' in environment '{content.EnvironmentName}'",
            };
        }

        if (maxAge is { } limit && now - content.SynchronizedAt > limit)
        {
            return new ReadResult
            {
                SynchronizedAt = content.SynchronizedAt,
                Problem = $"it is older than the allowed {limit} (maxStateFileAge)",
            };
        }

        return new ReadResult { States = content.States, SynchronizedAt = content.SynchronizedAt };
    }

    /// <summary>
    /// Writes the file atomically: a temporary file in the same directory replaces the old one, so a failed
    /// write never leaves a half-written file behind.
    /// </summary>
    internal static void Write(string path, Content content)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(content, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(fullPath))
            {
                File.Replace(temporaryPath, fullPath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temporaryPath, fullPath);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Leftover temporary file; the write itself already succeeded or reported its own error.
            }
        }
    }
}
