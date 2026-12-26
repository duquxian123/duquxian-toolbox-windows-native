using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.App.Services;

/// <summary>
/// 通用日志文件写入器：按天写入 toolbox-yyyy-MM-dd.log（每行一条 JSON），只保留最近 14 天。
/// 所有写日志 / 建目录失败都会在内部吞掉，不会影响调用方；同一日志目录下的控制器共享同一把锁，保证线程安全。
/// </summary>
public sealed class ToolboxLogger : IToolLogger
{
    private const string DefaultScope = "app";
    private const string LogFilePrefix = "toolbox-";
    private const string LogFileExtension = ".log";
    private const string LogFilePattern = LogFilePrefix + "*" + LogFileExtension;
    private const int RetentionDays = 14;
    private const int MessageMaxLength = 4000;
    private const int DataMaxLength = 12000;
    private const int StackMaxLength = 8000;
    private const string TruncationSuffix = "…[truncated]";
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fffzzz";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly SharedState _state;
    private readonly string _scope;

    /// <summary>创建日志写入器。默认写到 %AppData%\DuquxianToolbox\logs。</summary>
    /// <param name="logDirectory">日志目录；为空时使用默认目录。</param>
    /// <param name="now">时间来源；为空时使用 <see cref="DateTimeOffset.Now"/>。测试可注入固定时间。</param>
    public ToolboxLogger(string? logDirectory = null, Func<DateTimeOffset>? now = null)
        : this(
            new SharedState(
                string.IsNullOrWhiteSpace(logDirectory) ? GetDefaultLogDirectory() : logDirectory,
                now ?? (() => DateTimeOffset.Now)),
            DefaultScope)
    {
        Initialize();
    }

    private ToolboxLogger(SharedState state, string scope)
    {
        _state = state;
        _scope = scope;
    }

    /// <summary>日志文件所在目录。</summary>
    public string LogDirectory => _state.LogDirectory;

    /// <summary>当前时间对应的日志文件完整路径（toolbox-yyyy-MM-dd.log，日期直接取 now() 的日期部分，不做时区换算）。</summary>
    public string CurrentLogFilePath
    {
        get
        {
            DateTime today;
            try
            {
                today = _state.Now().DateTime.Date;
            }
            catch
            {
                today = DateTime.Today;
            }

            return GetLogFilePathForDate(today);
        }
    }

    /// <summary>写入一条日志。任何失败都不会抛给调用方。</summary>
    public void Log(ToolLogLevel level, string message, object? data = null, Exception? error = null)
    {
        try
        {
            var timestamp = _state.Now();
            var line = BuildLine(timestamp, level, message, data, error);
            var today = timestamp.DateTime.Date;

            lock (_state.Gate)
            {
                if (!EnsureDirectoryCore())
                {
                    return;
                }

                CleanupOldLogsCore(today);
                File.AppendAllText(GetLogFilePathForDate(today), line + "\n", Utf8NoBom);
            }
        }
        catch
        {
            // 写日志失败不能影响正常功能
        }
    }

    /// <summary>创建一个带作用域前缀的子日志器，与当前实例共享同一个底层文件写入器和清理逻辑。</summary>
    public IToolLogger ForScope(string scope)
        => new ToolboxLogger(_state, string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope.Trim());

    /// <summary>返回日志目录下的所有 toolbox-*.log 文件完整路径，按文件名排序。</summary>
    public IReadOnlyList<string> GetLogFiles()
    {
        try
        {
            lock (_state.Gate)
            {
                if (!EnsureDirectoryCore())
                {
                    return Array.Empty<string>();
                }

                return EnumerateLogFilesCore();
            }
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>所有日志文件的总字节数。</summary>
    public long GetTotalSizeBytes()
    {
        long total = 0;
        foreach (var file in GetLogFiles())
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch
            {
                // 文件刚好被删除或无法访问时忽略
            }
        }

        return total;
    }

    /// <summary>把日志目录下的全部日志文件打包成一个 zip，返回传入的目标路径。</summary>
    public string ExportBundle(string destinationZipPath)
    {
        if (string.IsNullOrWhiteSpace(destinationZipPath))
        {
            throw new ArgumentException("导出路径不能为空。", nameof(destinationZipPath));
        }

        // GetLogFiles 会顺带确保日志目录存在
        var logFiles = GetLogFiles();

        var fullDestination = Path.GetFullPath(destinationZipPath);
        var destinationDirectory = Path.GetDirectoryName(fullDestination);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        using (var zipStream = new FileStream(fullDestination, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create))
        {
            foreach (var file in logFiles)
            {
                try
                {
                    using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var entry = archive.CreateEntry(Path.GetFileName(file) ?? "toolbox.log", CompressionLevel.Optimal);
                    using var entryStream = entry.Open();
                    source.CopyTo(entryStream);
                }
                catch (IOException)
                {
                    // 单个文件读不到时跳过，不影响其它日志打包
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        return destinationZipPath;
    }

    private void Initialize()
    {
        try
        {
            lock (_state.Gate)
            {
                if (!EnsureDirectoryCore())
                {
                    return;
                }

                CleanupOldLogsCore(_state.Now().DateTime.Date);
            }
        }
        catch
        {
            // 初始化失败不影响构造成功
        }
    }

    private static string GetDefaultLogDirectory()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DuquxianToolbox",
            "logs");

    private string GetLogFilePathForDate(DateTime date)
        => Path.Combine(
            _state.LogDirectory,
            LogFilePrefix + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + LogFileExtension);

    /// <summary>确保日志目录存在；失败后记住标志位，避免每次写入都重复尝试并抛异常。</summary>
    private bool EnsureDirectoryCore()
    {
        if (_state.DirectoryFailed)
        {
            return false;
        }

        if (_state.DirectoryReady && Directory.Exists(_state.LogDirectory))
        {
            return true;
        }

        try
        {
            Directory.CreateDirectory(_state.LogDirectory);
            _state.DirectoryReady = true;
            return true;
        }
        catch
        {
            _state.DirectoryFailed = true;
            return false;
        }
    }

    private string[] EnumerateLogFilesCore()
    {
        try
        {
            return Directory
                .EnumerateFiles(_state.LogDirectory, LogFilePattern, SearchOption.TopDirectoryOnly)
                .Where(path => IsLogFileName(Path.GetFileName(path) ?? string.Empty))
                .OrderBy(path => Path.GetFileName(path) ?? string.Empty, StringComparer.Ordinal)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>删除日期早于“今天往前 13 天”的日志文件；只动 toolbox-*.log，日期无法解析的跳过。</summary>
    private void CleanupOldLogsCore(DateTime today)
    {
        var cutoff = today.Date.AddDays(-(RetentionDays - 1));

        string[] files;
        try
        {
            files = Directory.GetFiles(_state.LogDirectory, LogFilePattern, SearchOption.TopDirectoryOnly);
        }
        catch
        {
            return;
        }

        foreach (var file in files)
        {
            if (!TryParseLogFileDate(Path.GetFileName(file) ?? string.Empty, out var fileDate))
            {
                continue;
            }

            if (fileDate < cutoff)
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // 文件可能被其它程序占用，下次再清
                }
            }
        }
    }

    private static bool IsLogFileName(string fileName)
        => fileName.StartsWith(LogFilePrefix, StringComparison.OrdinalIgnoreCase)
           && fileName.EndsWith(LogFileExtension, StringComparison.OrdinalIgnoreCase);

    private static bool TryParseLogFileDate(string fileName, out DateTime date)
    {
        date = default;
        if (!IsLogFileName(fileName))
        {
            return false;
        }

        var dateText = fileName.Substring(LogFilePrefix.Length, fileName.Length - LogFilePrefix.Length - LogFileExtension.Length);
        if (dateText.Length != 10)
        {
            return false;
        }

        return DateTime.TryParseExact(
            dateText,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    private string BuildLine(DateTimeOffset timestamp, ToolLogLevel level, string message, object? data, Exception? error)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("time", timestamp.ToString(TimeFormat, CultureInfo.InvariantCulture));
            writer.WriteString("level", LevelToText(level));
            writer.WriteString("scope", _scope);
            writer.WriteString("message", Truncate(message, MessageMaxLength));

            if (data is not null)
            {
                writer.WritePropertyName("data");
                WriteDataValue(writer, data);
            }

            if (error is not null)
            {
                writer.WriteStartObject("error");
                writer.WriteString("type", error.GetType().FullName ?? error.GetType().Name);
                writer.WriteString("message", error.Message ?? string.Empty);
                writer.WriteString("stack", Truncate(error.StackTrace ?? string.Empty, StackMaxLength));
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static void WriteDataValue(Utf8JsonWriter writer, object data)
    {
        string text;
        bool isJson;
        try
        {
            text = JsonSerializer.Serialize(data, data.GetType(), SerializerOptions);
            isJson = true;
        }
        catch
        {
            try
            {
                text = data.ToString() ?? string.Empty;
            }
            catch
            {
                text = string.Empty;
            }

            isJson = false;
        }

        if (isJson && text.Length <= DataMaxLength)
        {
            writer.WriteRawValue(text, skipInputValidation: false);
            return;
        }

        // 数据超长被截断，或序列化失败退化成文本时，用字符串写入以保证整行仍是合法 JSON
        writer.WriteStringValue(Truncate(text, DataMaxLength));
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= maxLength
            ? value
            : string.Concat(value.AsSpan(0, maxLength), TruncationSuffix);
    }

    private static string LevelToText(ToolLogLevel level) => level switch
    {
        ToolLogLevel.Info => "info",
        ToolLogLevel.Warning => "warn",
        ToolLogLevel.Error => "error",
        _ => "info",
    };

    private sealed class SharedState
    {
        public SharedState(string logDirectory, Func<DateTimeOffset> now)
        {
            LogDirectory = logDirectory;
            Now = now;
        }

        public string LogDirectory { get; }

        public Func<DateTimeOffset> Now { get; }

        public object Gate { get; } = new();

        public bool DirectoryReady { get; set; }

        public bool DirectoryFailed { get; set; }
    }
}
