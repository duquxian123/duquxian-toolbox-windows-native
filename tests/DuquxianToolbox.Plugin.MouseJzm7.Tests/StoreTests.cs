using System.IO;
using System.Text;

namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>移植自 tests/store.test.ts（临时目录 + 真实文件读写）。</summary>
public sealed class StoreTests : IDisposable
{
    private readonly string _root;

    public StoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "jzm7-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // 清理失败不影响测试结果
        }
    }

    private static Task<MouseState?> NoLegacy() => Task.FromResult<MouseState?>(null);

    [Fact]
    public async Task LoadsAnExistingDocumentWithoutRewritingIt()
    {
        string filePath = Path.Combine(_root, "jzm7.json");
        var initial = Jzm7Protocol.CreateDefaultState();
        initial.Profiles[0].Name = "现有配置";
        string raw = Jzm7Json.Serialize(initial);
        await File.WriteAllTextAsync(filePath, raw, new UTF8Encoding(false));

        var store = await MouseJzm7Store.CreateAsync(_root, NoLegacy);

        Assert.Equal("现有配置", store.GetState().Profiles[0].Name);
        Assert.Equal(raw, await File.ReadAllTextAsync(filePath));
    }

    [Fact]
    public async Task KeepsInMemoryStateUnchangedWhenATransactionCannotBeWritten()
    {
        string filePath = Path.Combine(_root, "jzm7.json");
        var initial = Jzm7Protocol.CreateDefaultState();
        initial.Profiles[0].Name = "原配置";
        await File.WriteAllTextAsync(filePath, Jzm7Json.Serialize(initial), new UTF8Encoding(false));

        var store = await MouseJzm7Store.CreateAsync(_root, NoLegacy);
        File.Delete(filePath);
        Directory.CreateDirectory(filePath);

        var profile = store.GetProfile("1");
        Assert.NotNull(profile);
        profile!.Name = "不应保存";
        await Assert.ThrowsAnyAsync<Exception>(() => store.SaveProfileAsync(profile, "1"));

        Assert.Equal("原配置", store.GetState().Profiles[0].Name);
    }
}
