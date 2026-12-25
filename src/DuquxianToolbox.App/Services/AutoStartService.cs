using System.IO;
using Microsoft.Win32;

namespace DuquxianToolbox.App.Services;

/// <summary>
/// 开机自启动：只写当前用户的注册表启动项（HKCU\Software\Microsoft\Windows\CurrentVersion\Run），
/// 不需要管理员权限；程序被移动到新位置时，若自启动仍开着，会把启动项改指向当前 exe。
/// </summary>
public static class AutoStartService
{
    public const string ValueName = "DuquxianToolbox";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>当前正在运行的 exe 完整路径。</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? "";

    /// <summary>启动项里保存的命令：带引号的 exe 路径。</summary>
    public static string BuildCommand(string exePath) => $"\"{exePath}\"";

    /// <summary>启动项里登记的是否就是当前这个 exe（忽略引号与大小写差异）。</summary>
    public static bool MatchesExecutable(string? registeredCommand, string exePath)
    {
        if (string.IsNullOrWhiteSpace(registeredCommand) || string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        var registered = Unquote(registeredCommand.Trim());
        try
        {
            return string.Equals(Path.GetFullPath(registered), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(registered, exePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return !string.IsNullOrWhiteSpace(key?.GetValue(ValueName) as string);
        }
        catch
        {
            return false;
        }
    }

    public static bool TrySetEnabled(bool enabled, string exePath, out string? error)
    {
        error = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key is null)
            {
                error = "无法打开启动项";
                return false;
            }

            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    error = "找不到程序路径";
                    return false;
                }

                key.SetValue(ValueName, BuildCommand(exePath), RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>程序启动时调用：开机自启动已开启但登记的是旧路径时，改指向当前 exe。</summary>
    public static void RepairPathIfEnabled(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            var registered = key?.GetValue(ValueName) as string;
            if (key is null || string.IsNullOrWhiteSpace(registered) || string.IsNullOrWhiteSpace(exePath))
            {
                return;
            }

            if (!MatchesExecutable(registered, exePath))
            {
                key.SetValue(ValueName, BuildCommand(exePath), RegistryValueKind.String);
            }
        }
        catch
        {
            // 启动项不可写不影响程序正常运行
        }
    }

    private static string Unquote(string value)
        => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
}
