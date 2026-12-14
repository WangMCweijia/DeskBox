using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskBox.Services;

/// <summary>
/// Dida365 (dida365.com) sync configuration.
///
/// The settings window edits this file directly; the main process re-reads it on
/// every poll, so a token entered in Settings takes effect without a restart and
/// without any IPC contract change.
/// </summary>
internal sealed class DidaSyncConfig
{
    internal const string FileName = "dida-sync.json";
    internal const string DefaultBaseUrl = "https://api.dida365.com/open/v1";

    public bool Enabled { get; set; }

    public string Token { get; set; } = string.Empty;

    public string BaseUrl { get; set; } = DefaultBaseUrl;

    /// <summary>
    /// Legacy single-project target. Kept so an older dida-sync.json keeps
    /// working; new writes use <see cref="ProjectIds"/>.
    /// </summary>
    public string ProjectId { get; set; } = string.Empty;

    public string ProjectName { get; set; } = string.Empty;

    /// <summary>
    /// Projects that feed the single Todo widget. The literal value "inbox"
    /// stands for the Dida365 Inbox, which is not returned by /project.
    /// </summary>
    public List<string> ProjectIds { get; } = new();

    /// <summary>
    /// Project id -> display name, as learned the last time the settings page
    /// called /project. The sync engine never fetches the project list on its
    /// own, so without this cache every restart would fall back to showing raw
    /// ids in the multi-select list.
    /// </summary>
    public Dictionary<string, string> ProjectNames { get; } = new(StringComparer.Ordinal);

    public int PollSeconds { get; set; } = 12;

    public int CompletedLookbackDays { get; set; } = 7;

    /// <summary>Effective sync scope: explicit list first, legacy field as fallback.</summary>
    internal IReadOnlyList<string> SyncProjectIds
    {
        get
        {
            if (ProjectIds.Count > 0)
            {
                return ProjectIds;
            }

            return string.IsNullOrWhiteSpace(ProjectId) ? Array.Empty<string>() : new[] { ProjectId };
        }
    }

    /// <summary>Where brand-new DeskBox items are created.</summary>
    internal string PrimaryProjectId
    {
        get
        {
            IReadOnlyList<string> ids = SyncProjectIds;
            return ids.Count > 0 ? ids[0] : string.Empty;
        }
    }

    public bool IsUsable =>
        Enabled &&
        !string.IsNullOrWhiteSpace(Token) &&
        SyncProjectIds.Count > 0;

    internal static string FilePath =>
        Path.Combine(DeskBoxDataPathService.Current.RootPath, FileName);

    internal static DidaSyncConfig Load()
    {
        var config = new DidaSyncConfig();
        try
        {
            if (!File.Exists(FilePath))
            {
                return config;
            }

            string json = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return config;
            }

            if (JsonNode.Parse(json) is not JsonObject root)
            {
                return config;
            }

            config.Enabled = ReadBool(root, "enabled");
            config.Token = ReadString(root, "token");
            string baseUrl = ReadString(root, "baseUrl");
            config.BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.TrimEnd('/');
            config.ProjectId = ReadString(root, "projectId");
            config.ProjectName = ReadString(root, "projectName");

            if (root["projectNames"] is JsonObject names)
            {
                foreach (KeyValuePair<string, JsonNode?> entry in names)
                {
                    string id = entry.Key?.Trim() ?? string.Empty;
                    if (id.Length == 0)
                    {
                        continue;
                    }

                    string name;
                    try
                    {
                        name = entry.Value?.GetValue<string>()?.Trim() ?? string.Empty;
                    }
                    catch
                    {
                        name = string.Empty;
                    }

                    if (name.Length > 0)
                    {
                        config.ProjectNames[id] = name;
                    }
                }
            }

            if (root["projectIds"] is JsonArray ids)
            {
                foreach (JsonNode? node in ids)
                {
                    string id = node?.GetValue<string>()?.Trim() ?? string.Empty;
                    if (id.Length > 0 && !config.ProjectIds.Contains(id, StringComparer.Ordinal))
                    {
                        config.ProjectIds.Add(id);
                    }
                }
            }

            config.PollSeconds = Math.Clamp(ReadInt(root, "pollSeconds", 12), 5, 600);
            config.CompletedLookbackDays = Math.Clamp(ReadInt(root, "completedLookbackDays", 7), 1, 365);
        }
        catch (Exception ex)
        {
            App.Log($"[DidaSync] Config unreadable, using defaults: {ex.Message}");
        }

        return config;
    }

    internal void Save()
    {
        // Utf8JsonWriter, not JsonObject: an AOT build has no reflection
        // serializer metadata, so `new JsonObject { ["token"] = Token }` throws
        // NotSupportedException and the settings page could never persist.
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("enabled", Enabled);
            writer.WriteString("token", Token ?? string.Empty);
            writer.WriteString("baseUrl", string.IsNullOrWhiteSpace(BaseUrl) ? DefaultBaseUrl : BaseUrl);
            writer.WriteString("projectId", PrimaryProjectId);
            writer.WriteString("projectName", ProjectName ?? string.Empty);
            writer.WriteStartObject("projectNames");
            foreach (KeyValuePair<string, string> entry in ProjectNames)
            {
                if (entry.Key.Length > 0 && !string.IsNullOrWhiteSpace(entry.Value))
                {
                    writer.WriteString(entry.Key, entry.Value);
                }
            }

            writer.WriteEndObject();
            writer.WriteStartArray("projectIds");
            foreach (string id in SyncProjectIds)
            {
                writer.WriteStringValue(id);
            }

            writer.WriteEndArray();
            writer.WriteNumber("pollSeconds", PollSeconds);
            writer.WriteNumber("completedLookbackDays", CompletedLookbackDays);
            writer.WriteEndObject();
        }

        string path = FilePath;
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, Encoding.UTF8.GetString(buffer.ToArray()));
        File.Move(temp, path, overwrite: true);
    }

    private static string ReadString(JsonObject root, string name)
    {
        try
        {
            return root[name]?.GetValue<string>()?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool ReadBool(JsonObject root, string name)
    {
        try
        {
            return root[name]?.GetValue<bool>() ?? false;
        }
        catch
        {
            return false;
        }
    }

    private static int ReadInt(JsonObject root, string name, int fallback)
    {
        try
        {
            return root[name]?.GetValue<int>() ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
