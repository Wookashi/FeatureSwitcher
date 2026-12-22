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

    /// <summary>
    /// The default location: <c>&lt;LocalApplicationData&gt;/FeatureSwitcher/&lt;application&gt;-&lt;environment&gt;.json</c>,
    /// a folder only the account running the application can write (ADR 0009). Not the temporary folder,
    /// which every account can write. <c>null</c> when the account has no such folder.
    /// </summary>
    internal static string? DefaultPath(string applicationName, string environmentName, string? localApplicationData = null)
    {
        // DoNotVerify: without it the path is empty when the folder does not exist yet, which is usual in a fresh
        // container (~/.local/share); the folder is created at the first write.
        var root = localApplicationData
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        return Path.Combine(root, "FeatureSwitcher", $"{SafeFileName(applicationName)}-{SafeFileName(environmentName)}.json");
    }

    // The same characters on every platform, so a name gives the same file name everywhere.
    private static string SafeFileName(string name) =>
        new(name.Select(c => c < 128 && (char.IsLetterOrDigit(c) || c is '_' or '-' or '.') ? c : '_').ToArray());

    // In IIS a loaded user profile is not enough on its own: with setProfileEnvironment=false (the default on
    // some servers) the profile's environment is not set and LocalApplicationData points to the system profile,
    // which the pool identity cannot write. Found on IIS 10 / Windows 11; both settings are needed.
    internal static string IisProfileFix(string appPoolId) =>
        "enable \"Load User Profile\" and set \"setProfileEnvironment\" to true for the pool " +
        $"(PowerShell: Set-ItemProperty 'IIS:\\AppPools\\{appPoolId}' -Name processModel.loadUserProfile -Value $true; " +
        "the same with processModel.setProfileEnvironment), then recycle the pool";

    /// <summary>
    /// How to make the state file writable when access is denied, for log messages. IIS sets APP_POOL_ID in its
    /// worker processes; there the usual cause is an application pool without its user profile.
    /// </summary>
    internal static string WriteFixHint(string? appPoolId = null)
    {
        appPoolId ??= Environment.GetEnvironmentVariable("APP_POOL_ID");
        return string.IsNullOrEmpty(appPoolId)
            ? "Make sure the account running the application can write this folder, or set stateFilePath to a folder it can write (in a container: a volume)."
            : $"The application runs in IIS (application pool '{appPoolId}'): {IisProfileFix(appPoolId)}, " +
              "or set stateFilePath to a folder the pool identity can write, outside the site folder.";
    }

    /// <summary>How to get a state file when the account has no local application data folder, for log messages.</summary>
    internal static string NoDefaultLocationHint(string? appPoolId = null)
    {
        appPoolId ??= Environment.GetEnvironmentVariable("APP_POOL_ID");
        return string.IsNullOrEmpty(appPoolId)
            ? "Set stateFilePath to a file the account can write (in a container: on a volume)."
            : $"The application runs in IIS (application pool '{appPoolId}'): {IisProfileFix(appPoolId)}, " +
              "or set stateFilePath to a file in a folder the pool identity can write, outside the site folder.";
    }

    /// <summary>
    /// What to check when writing failed with an I/O error even after the quick retries, for log messages. Not
    /// a permission problem, so the same on every platform and host.
    /// </summary>
    internal static string LockedFileHint() =>
        "Another process may be holding the file (an antivirus scanner, a backup or indexing tool), or the disk may be full or read-only. " +
        "If it keeps happening, exclude the file's folder from such tools or set stateFilePath to another folder the account can write.";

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
