using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DuquxianToolbox.App.Services;

/// <summary>保存在 %AppData%\DuquxianToolbox\settings.json 里的应用配置。</summary>
public sealed class AppSettings
{
    /// <summary>System | Light | Dark</summary>
    public string Theme { get; set; } = "System";

    /// <summary>各工具自己的键值设置：工具 Id → (键 → 值)。</summary>
    public Dictionary<string, Dictionary<string, string>> Tools { get; set; } = new();
}

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();

    public string DataRoot { get; }

    public string SettingsPath => Path.Combine(DataRoot, "settings.json");

    public string ToolsRoot => Path.Combine(DataRoot, "tools");

    public AppSettings Current { get; private set; } = new();

    public SettingsService()
    {
        DataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DuquxianToolbox");
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(ToolsRoot);
        Load();
    }

    public void Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var json = File.ReadAllText(SettingsPath);
                    Current = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                }
            }
            catch
            {
                // 配置文件损坏时回到默认值，不阻止程序启动
                Current = new AppSettings();
            }
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                // 原子写入：先写临时文件再替换，避免中途退出把配置写坏
                var temp = SettingsPath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(Current, JsonOptions));
                File.Move(temp, SettingsPath, overwrite: true);
            }
            catch
            {
                // 保存失败（例如磁盘只读）不应影响正在使用的功能
            }
        }
    }

    public string GetToolSetting(string toolId, string key, string defaultValue)
    {
        lock (_gate)
        {
            return Current.Tools.TryGetValue(toolId, out var map) && map.TryGetValue(key, out var value)
                ? value
                : defaultValue;
        }
    }

    public void SetToolSetting(string toolId, string key, string value)
    {
        lock (_gate)
        {
            if (!Current.Tools.TryGetValue(toolId, out var map))
            {
                map = new Dictionary<string, string>();
                Current.Tools[toolId] = map;
            }

            map[key] = value;
        }

        Save();
    }

    /// <summary>返回工具专属的数据目录（自动创建）。</summary>
    public string GetToolDataDirectory(string toolId)
    {
        var safe = SanitizeId(toolId);
        var dir = Path.Combine(ToolsRoot, safe);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string SanitizeId(string id)
    {
        var chars = id.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        var result = new string(chars);
        return string.IsNullOrWhiteSpace(result) ? "tool" : result;
    }
}
