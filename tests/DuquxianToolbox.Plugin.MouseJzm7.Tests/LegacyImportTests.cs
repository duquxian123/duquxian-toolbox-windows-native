using System.IO;
using System.Text;

namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>旧版 JZM7 驱动配置目录导入（main/legacy.ts）的夹具测试。</summary>
public sealed class LegacyImportTests : IDisposable
{
    private readonly string _root;

    public LegacyImportTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "jzm7-legacy-" + Guid.NewGuid().ToString("N"));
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

    private void WriteProfile(string dirName, string userJson)
    {
        string dir = Path.Combine(_root, dirName);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "user.json"), userJson, new UTF8Encoding(false));
    }

    private void WriteModule(string json)
        => File.WriteAllText(Path.Combine(_root, "module.json"), json, new UTF8Encoding(false));

    [Fact]
    public void ImportsLegacyProfilesBindingsMacrosAndPresetTexts()
    {
        const string user1 = """
        {
          "rateIndex": 1,
          "dpiIndex": 1,
          "levelIndex": 2,
          "lodIndex": 1,
          "debounceIndex": 0,
          "batteryLed": 0,
          "wakeUp": 1,
          "mousesensitys": "[{\"value\":800,\"color\":\"#112233\"},{\"value\":1600,\"color\":\"#445566\"}]",
          "key_5": { "title": "button_forward", "code": "041000" },
          "key_4": { "title": "button_copy", "code": "040101", "macro_id": "", "macro_loop_count": "0" },
          "mousemacro": "[{\"id\":\"macro-1\",\"title\":\"连招\",\"MacroInfos\":[\"63931738628514 57ms  ↓ G 71\",\"63931738628514 20ms  ↑ G 71\"]},{\"id\":\"empty\",\"title\":\"空\",\"MacroInfos\":[]}]",
          "mousepresettext": "[{\"id\":\"text-1\",\"title\":\"签名\",\"content\":\"hello\"}]"
        }
        """;
        WriteProfile("Profile1", user1);
        WriteProfile("Profile2", """{ "rateIndex": 2 }""");
        WriteModule("""{ "module": 2 }""");

        var state = LegacyImport.ReadLegacyState(_root);

        Assert.NotNull(state);
        Assert.True(state!.LegacyImported);
        Assert.Equal(1, state.Version);
        Assert.Equal("2", state.ActiveProfileId);
        Assert.Equal(new[] { "1", "2" }, state.Profiles.Select(profile => profile.Id).ToArray());

        var first = state.Profiles[0];
        Assert.Equal("配置 1", first.Name);
        Assert.Equal(1, first.RateIndex);
        Assert.Equal(1, first.DpiIndex);
        Assert.Equal(2, first.LevelIndex);
        Assert.Equal(1, first.LodIndex);
        Assert.Equal(0, first.DebounceIndex);
        Assert.False(first.BatteryLed);
        Assert.True(first.WakeUp);

        Assert.Equal(800, first.Sensitivities[0].Value);
        Assert.Equal("#112233", first.Sensitivities[0].Color);
        Assert.Equal(1600, first.Sensitivities[1].Value);
        Assert.Equal("#445566", first.Sensitivities[1].Color);
        Assert.Equal("#0000FF", first.Sensitivities[2].Color);

        Assert.Equal("前进", first.Bindings[MouseButtonIds.Key5].Title);
        Assert.Equal("041000", first.Bindings[MouseButtonIds.Key5].Code);
        Assert.Equal("复制", first.Bindings[MouseButtonIds.Key4].Title);
        Assert.Equal("040101", first.Bindings[MouseButtonIds.Key4].Code);
        // 旧配置里没写的按键沿用默认档案（左键 040100），而不是 ffffff。
        Assert.Equal("040100", first.Bindings[MouseButtonIds.Left].Code);
        Assert.Equal("鼠标左键", first.Bindings[MouseButtonIds.Left].Title);

        var macro = Assert.Single(first.Macros);
        Assert.Equal("macro-1", macro.Id);
        Assert.Equal("连招", macro.Title);
        Assert.Equal(0, macro.LoopCount);
        Assert.Equal(2, macro.Steps.Count);
        Assert.Equal(57, macro.Steps[0].DelayMs);
        Assert.True(macro.Steps[0].Down);
        Assert.Equal("G", macro.Steps[0].Label);
        Assert.Equal(71, macro.Steps[0].WindowsKeyCode);
        Assert.Equal(20, macro.Steps[1].DelayMs);
        Assert.False(macro.Steps[1].Down);

        var preset = Assert.Single(first.PresetTexts);
        Assert.Equal("text-1", preset.Id);
        Assert.Equal("签名", preset.Title);
        Assert.Equal("hello", preset.Content);

        var second = state.Profiles[1];
        Assert.Equal("配置 2", second.Name);
        Assert.Equal(2, second.RateIndex);
        // 原实现用 Number(source.batteryLed) !== 0 判断，字段缺失（NaN）按 true 处理。
        Assert.True(second.BatteryLed);
        Assert.True(second.WakeUp);
    }

    [Fact]
    public void OrdersProfileDirectoriesNaturallyAndFallsBackToTheFirstProfileForUnknownModule()
    {
        WriteProfile("Profile10", "{}");
        WriteProfile("Profile2", "{}");
        WriteProfile("NotAProfile", "{}");
        WriteModule("""{ "module": "missing" }""");

        var state = LegacyImport.ReadLegacyState(_root);

        Assert.NotNull(state);
        Assert.Equal(new[] { "2", "10" }, state!.Profiles.Select(profile => profile.Id).ToArray());
        Assert.Equal("2", state.ActiveProfileId);
    }

    [Fact]
    public void ReturnsNullWhenTheLegacyDirectoryIsAbsentOrHasNoProfiles()
    {
        Assert.Null(LegacyImport.ReadLegacyState(Path.Combine(_root, "does-not-exist")));
        Assert.Null(LegacyImport.ReadLegacyState(_root));

        Directory.CreateDirectory(Path.Combine(_root, "Other"));
        Assert.Null(LegacyImport.ReadLegacyState(_root));
    }
}
