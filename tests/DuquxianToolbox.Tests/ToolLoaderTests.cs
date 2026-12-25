using System.IO;
using DuquxianToolbox.App.Services;

namespace DuquxianToolbox.Tests;

public class ToolLoaderTests
{
    private const string OrganizerDll = "DuquxianToolbox.Plugin.Organizer.dll";
    private const string Jzm7Dll = "DuquxianToolbox.Plugin.MouseJzm7.dll";
    private const string Tsg809Dll = "DuquxianToolbox.Plugin.MouseTsg809.dll";

    [Fact]
    public void Load_LoadsThreeBundledPlugins_WhenPluginsFolderDoesNotExist()
    {
        var root = CreateTempDirectory();
        try
        {
            var missingDir = Path.Combine(root, "missing");

            var result = new ToolLoader(missingDir).Load();

            Assert.Empty(result.Errors);
            AssertBundledPlugins(result);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Load_LoadsThreeBundledPlugins_WhenPluginsFolderIsEmpty()
    {
        var pluginsDir = CreateTempDirectory();
        try
        {
            var result = new ToolLoader(pluginsDir).Load();

            Assert.Empty(result.Errors);
            AssertBundledPlugins(result);
        }
        finally
        {
            TryDelete(pluginsDir);
        }
    }

    [Fact]
    public void Load_BundledPluginsStillLoad_WhenExternalPluginsFolderHasBrokenDll()
    {
        var pluginsDir = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(pluginsDir, "broken.dll"), "this is not a managed assembly");

            var result = new ToolLoader(pluginsDir).Load();

            AssertBundledPlugins(result);
            var error = Assert.Single(result.Errors);
            Assert.Contains("broken.dll", error);
            Assert.Contains("加载失败", error);
        }
        finally
        {
            TryDelete(pluginsDir);
        }
    }

    [Fact]
    public void Load_LoadsExternalPluginsFromFolder_WhenBundledPluginsDisabled()
    {
        var pluginsDir = CreateTempDirectory();
        try
        {
            CopyTestPlugin(pluginsDir, Tsg809Dll);
            CopyTestPlugin(pluginsDir, Jzm7Dll);
            CopyTestPlugin(pluginsDir, OrganizerDll);

            var result = new ToolLoader(pluginsDir, includeBundledPlugins: false).Load();

            Assert.Empty(result.Errors);
            Assert.Equal(3, result.Tools.Count);
            Assert.All(result.Tools, t =>
            {
                Assert.True(t.IsPlugin);
                Assert.NotNull(t.SourcePath);
                Assert.True(File.Exists(t.SourcePath));
            });

            AssertPluginOrderAndTypes(result);
        }
        finally
        {
            TryDelete(pluginsDir);
        }
    }

    [Fact]
    public void Load_ReportsBrokenExternalPlugin_WithoutBlockingOthers()
    {
        var pluginsDir = CreateTempDirectory();
        try
        {
            // 一个不是 .NET 程序集的假 DLL + 一个真正的媒体整理插件
            File.WriteAllText(Path.Combine(pluginsDir, "broken.dll"), "this is not a managed assembly");
            CopyTestPlugin(pluginsDir, OrganizerDll);

            var result = new ToolLoader(pluginsDir, includeBundledPlugins: false).Load();

            var plugin = Assert.Single(result.Tools);
            Assert.True(plugin.IsPlugin);
            Assert.Equal("media-organizer", plugin.Module.Id);
            Assert.Equal("DuquxianToolbox.Plugin.Organizer.OrganizerModule", plugin.Module.GetType().FullName);

            var error = Assert.Single(result.Errors);
            Assert.Contains("broken.dll", error);
            Assert.Contains("加载失败", error);
        }
        finally
        {
            TryDelete(pluginsDir);
        }
    }

    [Fact]
    public void Load_BundledPluginsTakePrecedenceOverExternalDuplicates()
    {
        var pluginsDir = CreateTempDirectory();
        try
        {
            CopyTestPlugin(pluginsDir, OrganizerDll);

            var result = new ToolLoader(pluginsDir).Load();

            Assert.Empty(result.Errors);
            AssertBundledPlugins(result);
            Assert.All(result.Tools, t => Assert.Null(t.SourcePath));
        }
        finally
        {
            TryDelete(pluginsDir);
        }
    }

    private static void AssertBundledPlugins(ToolLoadResult result)
    {
        Assert.Equal(3, result.Tools.Count);
        Assert.All(result.Tools, t =>
        {
            Assert.True(t.IsPlugin);
            Assert.Null(t.SourcePath);
        });
        AssertPluginOrderAndTypes(result);
    }

    private static void AssertPluginOrderAndTypes(ToolLoadResult result)
    {
        // 全局排序权重：TSG809(10) → JZM7(20) → 媒体整理(30)
        Assert.Equal(
            new[] { "mouse-tsg809", "mouse-jzm7", "media-organizer" },
            result.Tools.Select(t => t.Module.Id).ToArray());
        Assert.Equal(new[] { 10, 20, 30 }, result.Tools.Select(t => t.Module.Order).ToArray());
        Assert.Equal(
            new[] { "TSG809鼠标驱动", "JZM7鼠标驱动", "媒体整理" },
            result.Tools.Select(t => t.Module.Title).ToArray());

        // 插件在独立的加载上下文里，类型标识用全名判断（与主程序静态引用的同名类型不是同一个 Type 对象）
        Assert.Equal(
            new[]
            {
                "DuquxianToolbox.Plugin.MouseTsg809.MouseTsg809Module",
                "DuquxianToolbox.Plugin.MouseJzm7.MouseJzm7Module",
                "DuquxianToolbox.Plugin.Organizer.OrganizerModule",
            },
            result.Tools.Select(t => t.Module.GetType().FullName).ToArray());
    }

    private static void CopyTestPlugin(string pluginsDir, string dllName)
    {
        var source = Path.Combine(AppContext.BaseDirectory, "TestPlugins", dllName);
        Assert.True(File.Exists(source), $"找不到测试插件：{source}");
        File.Copy(source, Path.Combine(pluginsDir, dllName));
    }

    private static void TryDelete(string dir)
    {
        // 插件 DLL 是从该目录加载进当前进程的，Windows 会锁定文件，删不掉就留到系统清理临时目录时处理
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "duquxian-loader-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
