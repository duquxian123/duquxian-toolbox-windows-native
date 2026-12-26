namespace DuquxianToolbox.Core;

/// <summary>日志级别。</summary>
public enum ToolLogLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// 插件与主程序共用的日志入口。实现必须保证写日志失败不会影响正常功能。
/// </summary>
public interface IToolLogger
{
    /// <summary>写入一条日志；<paramref name="data"/> 会被序列化成 JSON 作为附加数据，<paramref name="error"/> 会记录类型、消息与调用栈。</summary>
    void Log(ToolLogLevel level, string message, object? data = null, Exception? error = null);

    /// <summary>创建一个带作用域前缀的子日志器（例如工具 Id），共享同一日志文件。</summary>
    IToolLogger ForScope(string scope);
}

/// <summary>调用日志器的便捷扩展方法。</summary>
public static class ToolLoggerExtensions
{
    public static void Info(this IToolLogger logger, string message, object? data = null)
        => logger.Log(ToolLogLevel.Info, message, data);

    public static void Warn(this IToolLogger logger, string message, object? data = null, Exception? error = null)
        => logger.Log(ToolLogLevel.Warning, message, data, error);

    public static void Error(this IToolLogger logger, string message, Exception? error = null, object? data = null)
        => logger.Log(ToolLogLevel.Error, message, data, error);
}

/// <summary>不做任何事的日志器，用于测试或无日志环境。</summary>
public sealed class NullToolLogger : IToolLogger
{
    public static NullToolLogger Instance { get; } = new();

    private NullToolLogger()
    {
    }

    public void Log(ToolLogLevel level, string message, object? data = null, Exception? error = null)
    {
    }

    public IToolLogger ForScope(string scope) => this;
}

/// <summary>
/// 可选接口：工具模块如果实现它，主程序会在后台启动一个随程序运行的任务（直到程序退出）。
/// 用于定时记录设备状态等轻量采样。实现应尊重传入的取消令牌，并且只读、不修改设备或用户配置。
/// </summary>
public interface IToolBackgroundProbe
{
    Task RunAsync(IToolContext context, CancellationToken cancellationToken);
}
