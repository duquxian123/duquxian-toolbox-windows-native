using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.App.Services;

/// <summary>一个已发现的工具模块。</summary>
public sealed record ToolRegistration(IToolModule Module, bool IsPlugin, string? SourcePath);

public sealed class ToolLoadResult
{
    public required IReadOnlyList<ToolRegistration> Tools { get; init; }
    public required IReadOnlyList<string> Errors { get; init; }
}

/// <summary>
/// 发现并加载工具模块：
/// 1) 扫描工具箱本体程序集中所有实现 <see cref="IToolModule"/> 的类型（内置工具）；
/// 2) 加载嵌在主程序资源里的自带插件 DLL（不依赖 Plugins 文件夹，单个 exe 即可运行）；
/// 3) 扫描程序目录下 Plugins 文件夹里的每个 DLL（可选的外部插件），为每个插件建立独立的加载上下文。
/// 单个插件出错只会被记录到 Errors，不影响其它工具加载。
/// </summary>
public sealed class ToolLoader
{
    internal const string BundledResourcePrefix = "DuquxianToolbox.BundledPlugins.";

    private readonly string _pluginsDirectory;
    private readonly bool _includeBundledPlugins;

    public ToolLoader(string pluginsDirectory, bool includeBundledPlugins = true)
    {
        _pluginsDirectory = pluginsDirectory;
        _includeBundledPlugins = includeBundledPlugins;
    }

    public ToolLoadResult Load()
    {
        var registrations = new List<ToolRegistration>();
        var errors = new List<string>();

        // 1) 内置工具
        CollectFromAssembly(typeof(ToolLoader).Assembly, isPlugin: false, sourcePath: null, registrations, errors);

        // 2) 内嵌插件（自带插件 DLL 以资源形式编进主程序，直接从内存流加载）
        if (_includeBundledPlugins)
        {
            LoadBundledPlugins(registrations, errors);
        }

        // 3) 外部插件（可选的 Plugins 文件夹）
        if (Directory.Exists(_pluginsDirectory))
        {
            foreach (var dll in Directory.EnumerateFiles(_pluginsDirectory, "*.dll").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(dll);
                try
                {
                    var context = new PluginLoadContext(fileName, Path.GetDirectoryName(Path.GetFullPath(dll))!);
                    var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(dll));
                    var before = registrations.Count;
                    CollectFromAssembly(assembly, isPlugin: true, sourcePath: dll, registrations, errors);
                    if (registrations.Count == before)
                    {
                        errors.Add($"插件 {fileName} 中没有找到 IToolModule 实现（需要公共类、实现 IToolModule 并提供无参构造函数）。");
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"插件 {fileName} 加载失败：{ex.Message}");
                }
            }
        }

        // 按 Id 去重（先出现者生效：内置优先，其次内嵌插件，最后外部插件），再按全局排序权重排列（不再分组）
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = registrations
            .Where(r => seen.Add(r.Module.Id))
            .OrderBy(r => r.Module.Order)
            .ThenBy(r => r.Module.Title, StringComparer.CurrentCulture)
            .ToList();

        return new ToolLoadResult { Tools = ordered, Errors = errors };
    }

    private static void LoadBundledPlugins(List<ToolRegistration> registrations, List<string> errors)
    {
        var host = typeof(ToolLoader).Assembly;
        var resources = host.GetManifestResourceNames()
            .Where(name => name.StartsWith(BundledResourcePrefix, StringComparison.Ordinal)
                           && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);

        foreach (var resourceName in resources)
        {
            var displayName = resourceName[BundledResourcePrefix.Length..];
            try
            {
                using var stream = host.GetManifestResourceStream(resourceName);
                if (stream is null)
                {
                    errors.Add($"内嵌插件 {displayName} 读取失败：资源不存在。");
                    continue;
                }

                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                buffer.Position = 0;

                var context = new PluginLoadContext(displayName, pluginDirectory: null);
                var assembly = context.LoadFromStream(buffer);
                var before = registrations.Count;
                CollectFromAssembly(assembly, isPlugin: true, sourcePath: null, registrations, errors);
                if (registrations.Count == before)
                {
                    errors.Add($"内嵌插件 {displayName} 中没有找到 IToolModule 实现（需要公共类、实现 IToolModule 并提供无参构造函数）。");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"内嵌插件 {displayName} 加载失败：{ex.Message}");
            }
        }
    }

    private static void CollectFromAssembly(
        Assembly assembly,
        bool isPlugin,
        string? sourcePath,
        List<ToolRegistration> registrations,
        List<string> errors)
    {
        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
            var first = ex.LoaderExceptions.FirstOrDefault(e => e is not null)?.Message;
            if (first is not null)
            {
                errors.Add($"程序集 {assembly.GetName().Name} 部分类型无法读取：{first}");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"程序集 {assembly.GetName().Name} 读取失败：{ex.Message}");
            return;
        }

        foreach (var type in types)
        {
            if (type is null || type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition)
            {
                continue;
            }

            if (!typeof(IToolModule).IsAssignableFrom(type))
            {
                continue;
            }

            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                errors.Add($"模块 {type.FullName} 缺少公共无参构造函数，已跳过。");
                continue;
            }

            try
            {
                var module = (IToolModule)Activator.CreateInstance(type)!;
                Validate(module, type);
                registrations.Add(new ToolRegistration(module, isPlugin, sourcePath));
            }
            catch (Exception ex)
            {
                errors.Add($"模块 {type.FullName} 初始化失败：{ex.Message}");
            }
        }
    }

    private static void Validate(IToolModule module, Type type)
    {
        if (string.IsNullOrWhiteSpace(module.Id))
        {
            throw new InvalidOperationException($"{type.Name}.Id 不能为空。");
        }

        if (string.IsNullOrWhiteSpace(module.Title))
        {
            throw new InvalidOperationException($"{type.Name}.Title 不能为空。");
        }
    }

    /// <summary>
    /// 每个插件一个加载上下文：契约程序集与 WPF 等共享程序集交回默认上下文解析，
    /// 保证插件里的 IToolModule 与主程序的 IToolModule 是同一个类型；外部插件自带的依赖 DLL 从插件目录加载，
    /// 内嵌插件（从资源流加载）没有插件目录，依赖只有运行时与 Core。
    /// </summary>
    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private static readonly string ContractAssemblyName = typeof(IToolModule).Assembly.GetName().Name!;
        private readonly string? _pluginDirectory;

        public PluginLoadContext(string fileName, string? pluginDirectory)
            : base(name: Path.GetFileNameWithoutExtension(fileName), isCollectible: false)
        {
            _pluginDirectory = pluginDirectory;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (string.Equals(assemblyName.Name, ContractAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return null; // 回退到默认上下文：共享同一份契约类型
            }

            if (_pluginDirectory is null)
            {
                return null;
            }

            var candidate = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
            return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
        }
    }
}
