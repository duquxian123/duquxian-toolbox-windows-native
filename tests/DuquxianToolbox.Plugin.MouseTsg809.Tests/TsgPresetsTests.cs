using System.IO;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>覆盖按键预设（固定 3 个槽位）：默认值、归一化、从配置抓取、套用到配置、存储与过滤已删除宏。</summary>
public class TsgPresetsTests : IDisposable
{
    private readonly List<string> _roots = [];

    private string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "tsg809-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            TsgTestHelpers.DeleteTempDirectory(root);
        }
    }

    private static KeyBinding MacroBinding(int index, string macroId, int slot) => new()
    {
        Index = index,
        ActionId = $"macro:{macroId}",
        Type = 112,
        Code1 = slot,
        Code2 = 0,
        Code3 = 0,
        Label = $"宏：{macroId}",
        MacroId = macroId,
    };

    private static int[] ConfigurableIndexes() => [1, 2, 3, 4, 5, 6, 7, 8];

    // ------------------------------------------------------------------ 默认值与归一化

    [Fact]
    public void CreateDefaultsBuildsThreeIndependentFactoryDefaultPresets()
    {
        var presets = TsgPresets.CreateDefaults();

        Assert.Equal(3, presets.Count);
        Assert.Equal(new[] { "预设 1", "预设 2", "预设 3" }, presets.Select(preset => preset.Name).ToArray());
        var defaults = TsgProtocol.CreateDefaultState().Profile.Bindings;
        foreach (var preset in presets)
        {
            Assert.Equal(ConfigurableIndexes(), preset.Bindings.Select(binding => binding.Index).ToArray());
            for (var index = TsgPresets.FirstConfigurableIndex; index <= TsgPresets.LastConfigurableIndex; index++)
            {
                Assert.Equal(TsgJson.Serialize(defaults[index]), TsgJson.Serialize(preset.Bindings[index - 1]));
            }

            Assert.DoesNotContain(preset.Bindings, binding => binding.Index == 0);
        }

        // 三个预设彼此独立（深拷贝），改一个不影响另一个。
        presets[0].Bindings[0].ActionId = "key.a";
        presets[0].Bindings[0].Type = 16;
        Assert.Equal("mouse.right", presets[1].Bindings[0].ActionId);
    }

    [Fact]
    public void NormalizeAlwaysReturnsThreePresetsFillingMissingAndDroppingExtra()
    {
        var none = TsgPresets.Normalize(null);
        Assert.Equal(3, none.Count);
        Assert.Equal(new[] { "预设 1", "预设 2", "预设 3" }, none.Select(preset => preset.Name).ToArray());
        Assert.All(none, preset => Assert.Equal(ConfigurableIndexes(), preset.Bindings.Select(binding => binding.Index).ToArray()));

        // 不足 3 个：缺的槽位用默认预设补（包括 null 条目）。
        var partial = new List<MousePreset>
        {
            new() { Name = "  办公  ", Bindings = [TsgTestHelpers.KeyboardABinding(2)] },
            null!,
        };
        var filled = TsgPresets.Normalize(partial);
        Assert.Equal(3, filled.Count);
        Assert.Equal("办公", filled[0].Name);
        Assert.Equal("预设 2", filled[1].Name);
        Assert.Equal("预设 3", filled[2].Name);
        var defaults = TsgProtocol.CreateDefaultState().Profile.Bindings;
        Assert.Equal("key.a", filled[0].Bindings[1].ActionId); // index 2 → 位置 1
        Assert.Equal(TsgJson.Serialize(defaults[1]), TsgJson.Serialize(filled[0].Bindings[0]));
        Assert.Equal(ConfigurableIndexes(), filled[1].Bindings.Select(binding => binding.Index).ToArray());

        // 超过 3 个：只保留前 3 个，名称按槽位归一化。
        var five = Enumerable.Range(0, 5).Select(index => new MousePreset { Name = $"P{index}" }).ToList();
        var truncated = TsgPresets.Normalize(five);
        Assert.Equal(3, truncated.Count);
        Assert.Equal(new[] { "P0", "P1", "P2" }, truncated.Select(preset => preset.Name).ToArray());
        Assert.All(truncated, preset => Assert.Equal(8, preset.Bindings.Count));
    }

    [Fact]
    public void NormalizeNameTrimsFallsBackAndTruncatesSafely()
    {
        Assert.Equal("预设 1", TsgPresets.NormalizeName(null, 0));
        Assert.Equal("预设 2", TsgPresets.NormalizeName("   ", 1));
        Assert.Equal("预设 3", TsgPresets.NormalizeName("", 2));
        Assert.Equal("预设 1", TsgPresets.NormalizeName("", 99));
        Assert.Equal("预设 1", TsgPresets.DefaultName(-1));
        Assert.Equal("预设 3", TsgPresets.DefaultName(2));
        Assert.Equal("预设 1", TsgPresets.DefaultName(3));
        Assert.Equal("办公", TsgPresets.NormalizeName("  办公 ", 0));
        Assert.Equal("一二三四五六七八九十甲乙", TsgPresets.NormalizeName("一二三四五六七八九十甲乙丙丁", 0));

        // 代理对（emoji）按字素截断，不会留下半个字符。
        var emojis = string.Concat(Enumerable.Repeat("😀", 13));
        var normalized = TsgPresets.NormalizeName(emojis, 0);
        Assert.Equal(string.Concat(Enumerable.Repeat("😀", 12)), normalized);
        Assert.Equal(24, normalized.Length);
    }

    [Fact]
    public void NormalizeRebuildsBindingsAsIndexOneToEight()
    {
        var preset = new MousePreset
        {
            Name = "乱七八糟",
            Bindings =
            [
                TsgTestHelpers.KeyboardABinding(0), // 鼠标左键不在预设里，剔除
                TsgTestHelpers.KeyboardABinding(3),
                TsgTestHelpers.Binding(3, "key.b", 16, 0, 5, 0, "B"), // 重复 Index 3：保留先出现的
                null!,
                TsgTestHelpers.KeyboardABinding(9), // 越界
                TsgTestHelpers.KeyboardABinding(-1),
            ],
        };

        var normalized = TsgPresets.Normalize([preset]);
        var bindings = normalized[0].Bindings;

        Assert.Equal(ConfigurableIndexes(), bindings.Select(binding => binding.Index).ToArray());
        Assert.Equal("key.a", bindings[2].ActionId);
        var defaults = TsgProtocol.CreateDefaultState().Profile.Bindings;
        for (var index = TsgPresets.FirstConfigurableIndex; index <= TsgPresets.LastConfigurableIndex; index++)
        {
            if (index == 3)
            {
                continue;
            }

            Assert.Equal(TsgJson.Serialize(defaults[index]), TsgJson.Serialize(bindings[index - 1]));
        }

        // 归一化结果是克隆，不回写也不引用原输入。
        bindings[2].ActionId = "key.z";
        Assert.Equal("key.a", preset.Bindings[1].ActionId);
    }

    // ------------------------------------------------------------------ 抓取与套用

    [Fact]
    public void CaptureFromProfileSnapshotsOnlyConfigurableKeysAsDeepCopies()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Macros = [TsgTestHelpers.Macro("macro-1", "复制", TsgTestHelpers.KeyboardStep("s1", 4, true, 0))];
        profile.Bindings[1] = TsgTestHelpers.KeyboardABinding(1);
        profile.Bindings[3] = MacroBinding(3, "macro-1", 0);
        profile.Bindings[3].Label = "复制";

        var snapshot = TsgPresets.CaptureFromProfile(profile, "我的预设");

        Assert.Equal("我的预设", snapshot.Name);
        Assert.Equal(ConfigurableIndexes(), snapshot.Bindings.Select(binding => binding.Index).ToArray());
        Assert.Equal("key.a", snapshot.Bindings[0].ActionId); // Index 1 → 位置 0
        var macroBinding = snapshot.Bindings[2]; // Index 3 → 位置 2
        Assert.Equal("macro:macro-1", macroBinding.ActionId);
        Assert.Equal(112, macroBinding.Type);
        Assert.Equal(0, macroBinding.Code1);
        Assert.Equal("macro-1", macroBinding.MacroId);
        Assert.Equal("复制", macroBinding.Label);

        // 改原配置不影响快照，改快照也不影响原配置。
        profile.Bindings[1].ActionId = "key.b";
        profile.Bindings[3].Code1 = 5;
        Assert.Equal("key.a", snapshot.Bindings[0].ActionId);
        Assert.Equal(0, snapshot.Bindings[2].Code1);
        snapshot.Bindings[0].ActionId = "key.c";
        Assert.Equal("key.b", profile.Bindings[1].ActionId);
    }

    [Fact]
    public void ApplyToProfileReplacesConfigurableKeysAndLeavesLeftClickAndUnknownIndexesUntouched()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Bindings.Add(TsgTestHelpers.Binding(12, "key.f", 16, 0, 9, 0, "F"));
        var preset = TsgPresets.CreateDefaults()[0];
        for (var index = TsgPresets.FirstConfigurableIndex; index <= TsgPresets.LastConfigurableIndex; index++)
        {
            preset.Bindings[index - 1] = TsgTestHelpers.KeyboardABinding(index);
        }

        var result = TsgPresets.ApplyToProfile(profile, preset);

        Assert.Equal(8, result.AppliedCount);
        Assert.Empty(result.SkippedIndices);
        Assert.Equal("mouse.left", profile.Bindings[0].ActionId);
        Assert.Equal(32, profile.Bindings[0].Type);
        Assert.Equal(1, profile.Bindings[0].Code1);
        for (var index = TsgPresets.FirstConfigurableIndex; index <= TsgPresets.LastConfigurableIndex; index++)
        {
            var binding = profile.Bindings[index];
            Assert.Equal(index, binding.Index);
            Assert.Equal("key.a", binding.ActionId);
            Assert.Equal(16, binding.Type);
            Assert.Equal(4, binding.Code2);
        }

        Assert.Contains(profile.Bindings, binding => binding.Index == 12 && binding.ActionId == "key.f");

        // 套用的是预设的克隆：改配置不会改到预设。
        profile.Bindings[1].ActionId = "key.z";
        Assert.Equal("key.a", preset.Bindings[0].ActionId);
    }

    [Fact]
    public void ApplyToProfileBindsExistingMacrosToTheirCurrentSlots()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Macros =
        [
            TsgTestHelpers.Macro("macro-a", "宏A", TsgTestHelpers.KeyboardStep("a1", 4, true, 0)),
            TsgTestHelpers.Macro("macro-b", "宏B", TsgTestHelpers.KeyboardStep("b1", 5, true, 0)),
        ];
        var preset = TsgPresets.CreateDefaults()[0];
        // 预设记录时 macro-b 在槽位 1。
        preset.Bindings[2] = MacroBinding(3, "macro-b", 1);

        var first = TsgPresets.ApplyToProfile(profile, preset);

        Assert.Equal(8, first.AppliedCount);
        Assert.Empty(first.SkippedIndices);
        var bound = profile.Bindings[3];
        Assert.Equal("macro:macro-b", bound.ActionId);
        Assert.Equal(112, bound.Type);
        Assert.Equal(1, bound.Code1);
        Assert.Equal("macro-b", bound.MacroId);

        // 宏顺序变化后再次套用：Code1 跟着新下标走（macro-b 变成槽位 0）。
        profile.Macros = [profile.Macros[1], profile.Macros[0]];
        var second = TsgPresets.ApplyToProfile(profile, preset);
        Assert.Equal(8, second.AppliedCount);
        var rebound = profile.Bindings[3];
        Assert.Equal("macro:macro-b", rebound.ActionId);
        Assert.Equal(112, rebound.Type);
        Assert.Equal(0, rebound.Code1);
        Assert.Equal("macro-b", rebound.MacroId);
        Assert.Empty(TsgMacroUtils.ValidateProfile(profile, Tsg809Model.M3395));

        // 只有 ActionId 前缀、没有 MacroId 的旧宏绑定：同样按当前宏下标对齐。
        preset.Bindings[3] = TsgTestHelpers.Binding(4, "macro:macro-a", 112, 5, 0, 0, "宏：宏A");
        var third = TsgPresets.ApplyToProfile(profile, preset);

        Assert.Equal(8, third.AppliedCount);
        var fromPrefix = profile.Bindings[4];
        Assert.Equal("macro:macro-a", fromPrefix.ActionId);
        Assert.Equal(112, fromPrefix.Type);
        Assert.Equal(1, fromPrefix.Code1);
        Assert.Equal("macro-a", fromPrefix.MacroId);
        Assert.Empty(TsgMacroUtils.ValidateProfile(profile, Tsg809Model.M3395));
    }

    [Fact]
    public void ApplyToProfileSkipsKeysWhoseMacroNoLongerExists()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Macros = [TsgTestHelpers.Macro("macro-a", "宏A", TsgTestHelpers.KeyboardStep("a1", 4, true, 0))];
        profile.Bindings[2] = TsgTestHelpers.KeyboardABinding(2);
        profile.Bindings[5] = TsgTestHelpers.KeyboardABinding(5);
        var originalTwo = profile.Bindings[2].Clone();
        var originalFive = profile.Bindings[5].Clone();

        var preset = TsgPresets.CreateDefaults()[0];
        preset.Bindings[0] = TsgTestHelpers.KeyboardABinding(1); // 正常替换
        preset.Bindings[1] = MacroBinding(2, "deleted", 0); // 引用的宏已删除 → 跳过
        preset.Bindings[3] = TsgTestHelpers.KeyboardABinding(4);
        preset.Bindings[4] = TsgTestHelpers.Binding(5, "raw:112:9:0:0", 112, 9, 0, 0, "坏宏"); // Type=112、Code1 越界 → 跳过
        preset.Bindings[5] = MacroBinding(6, "macro-a", 0); // 存在的宏 → 替换
        preset.Bindings[6] = TsgTestHelpers.KeyboardABinding(7);
        preset.Bindings[7] = TsgTestHelpers.KeyboardABinding(8);

        var result = TsgPresets.ApplyToProfile(profile, preset);

        Assert.Equal(6, result.AppliedCount);
        Assert.Equal(new[] { 2, 5 }, result.SkippedIndices.ToArray());
        Assert.Equal(TsgJson.Serialize(originalTwo), TsgJson.Serialize(profile.Bindings[2]));
        Assert.Equal(TsgJson.Serialize(originalFive), TsgJson.Serialize(profile.Bindings[5]));
        Assert.Equal("key.a", profile.Bindings[1].ActionId);
        Assert.Equal("key.a", profile.Bindings[4].ActionId);
        Assert.Equal("key.a", profile.Bindings[7].ActionId);
        var macroBinding = profile.Bindings[6];
        Assert.Equal(112, macroBinding.Type);
        Assert.Equal(0, macroBinding.Code1);
        Assert.Equal("macro-a", macroBinding.MacroId);
    }

    [Fact]
    public void ApplyToProfileHandlesNullInputsSafely()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        var untouched = TsgJson.Serialize(profile);

        var resultNullPreset = TsgPresets.ApplyToProfile(profile, null!);
        Assert.Equal(0, resultNullPreset.AppliedCount);
        Assert.Empty(resultNullPreset.SkippedIndices);
        Assert.Equal(untouched, TsgJson.Serialize(profile));

        var resultNullProfile = TsgPresets.ApplyToProfile(null!, TsgPresets.CreateDefaults()[0]);
        Assert.Equal(0, resultNullProfile.AppliedCount);
        Assert.Empty(resultNullProfile.SkippedIndices);
    }

    // ------------------------------------------------------------------ 存储与 Service

    [Fact]
    public async Task StoreStartsWithDefaultsAndRoundTripsSavedPresets()
    {
        var root = TempRoot();
        var store = await MouseTsg809Store.CreateAsync(root);

        Assert.Equal(Path.Combine(root, "tsg809-presets.json"), store.PresetsFilePath);
        var initial = store.GetPresets();
        Assert.Equal(3, initial.Count);
        Assert.Equal(new[] { "预设 1", "预设 2", "预设 3" }, initial.Select(preset => preset.Name).ToArray());
        Assert.Equal(TsgJson.Serialize(TsgPresets.CreateDefaults()), TsgJson.Serialize(initial));

        initial[0].Name = "办公";
        initial[0].Bindings[0] = TsgTestHelpers.KeyboardABinding(1);
        initial[1].Name = "游戏";
        initial[1].Bindings[7] = MacroBinding(8, "macro-1", 0);
        initial[2].Name = "  超长名字一二三四五六七八九十  ";
        var saved = await store.SavePresetsAsync(initial);

        Assert.Equal("办公", saved[0].Name);
        Assert.Equal("游戏", saved[1].Name);
        Assert.Equal("超长名字一二三四五六七八", saved[2].Name);
        Assert.True(File.Exists(store.PresetsFilePath));

        var reloaded = await MouseTsg809Store.CreateAsync(root);
        var loaded = reloaded.GetPresets();
        Assert.Equal(TsgJson.Serialize(saved), TsgJson.Serialize(loaded));
        Assert.Equal("key.a", loaded[0].Bindings[0].ActionId);
        Assert.Equal("macro:macro-1", loaded[1].Bindings[7].ActionId);
        Assert.Equal("macro-1", loaded[1].Bindings[7].MacroId);
    }

    [Fact]
    public async Task StoreGetPresetsReturnsClonesSoCallersCannotMutateMemory()
    {
        var root = TempRoot();
        var store = await MouseTsg809Store.CreateAsync(root);
        var copy = store.GetPresets();
        copy[0].Name = "外部乱改";
        copy[0].Bindings.Clear();

        var actual = store.GetPresets();
        Assert.Equal("预设 1", actual[0].Name);
        Assert.Equal(8, actual[0].Bindings.Count);
    }

    [Fact]
    public async Task StoreQuarantinesCorruptPresetsFileAndFallsBackToDefaults()
    {
        var root = TempRoot();
        var presetsPath = Path.Combine(root, "tsg809-presets.json");
        await File.WriteAllTextAsync(presetsPath, "{not-json");
        var logs = new List<string>();
        var store = await MouseTsg809Store.CreateAsync(root, (message, _) => logs.Add(message));

        var presets = store.GetPresets();
        Assert.Equal(3, presets.Count);
        Assert.Equal(new[] { "预设 1", "预设 2", "预设 3" }, presets.Select(preset => preset.Name).ToArray());
        Assert.Contains(logs, message => message.Contains("预设文件损坏"));
        Assert.False(File.Exists(presetsPath));
        Assert.Single(Directory.GetFiles(root, "tsg809-presets-invalid-*.json"));
    }

    [Fact]
    public async Task StoreTreatsWrongPresetsFormatAsInvalidAndQuarantinesIt()
    {
        var root = TempRoot();
        var presetsPath = Path.Combine(root, "tsg809-presets.json");
        await File.WriteAllTextAsync(presetsPath, "{\"version\": 2, \"presets\": []}");
        var logs = new List<string>();
        var store = await MouseTsg809Store.CreateAsync(root, (message, _) => logs.Add(message));

        Assert.Equal(3, store.GetPresets().Count);
        Assert.Contains(logs, message => message.Contains("预设文件损坏"));
        Assert.False(File.Exists(presetsPath));
        Assert.Single(Directory.GetFiles(root, "tsg809-presets-invalid-*.json"));
    }

    [Fact]
    public async Task StorePresetsAndProfileDraftDoNotAffectEachOther()
    {
        var root = TempRoot();
        var store = await MouseTsg809Store.CreateAsync(root);
        var draft = store.GetProfile();
        draft.Name = "改过的草稿";
        draft.Bindings[1] = TsgTestHelpers.KeyboardABinding(1);
        await store.SaveProfileAsync(draft);
        var beforeProfile = store.GetProfile();

        var presets = store.GetPresets();
        presets[0].Name = "新预设";
        presets[0].Bindings[0] = TsgTestHelpers.KeyboardABinding(1);
        await store.SavePresetsAsync(presets);

        // 保存预设不影响配置草稿。
        Assert.Equal(TsgJson.Serialize(beforeProfile), TsgJson.Serialize(store.GetProfile()));
        Assert.Equal("新预设", store.GetPresets()[0].Name);

        // 保存配置草稿也不影响预设。
        var draftAgain = store.GetProfile();
        draftAgain.Name = "再改一次";
        await store.SaveProfileAsync(draftAgain);
        Assert.Equal("新预设", store.GetPresets()[0].Name);
        Assert.Equal("key.a", store.GetPresets()[0].Bindings[0].ActionId);
    }

    [Fact]
    public async Task StoreKeepsPreviousPresetsInMemoryWhenSavingFails()
    {
        var root = TempRoot();
        var store = await MouseTsg809Store.CreateAsync(root);
        Directory.CreateDirectory(store.PresetsFilePath); // 用同名目录占位，让写盘失败
        var changed = store.GetPresets();
        changed[0].Name = "不会保存";

        await Assert.ThrowsAnyAsync<Exception>(() => store.SavePresetsAsync(changed));

        Assert.Equal("预设 1", store.GetPresets()[0].Name);
    }

    [Fact]
    public async Task ServiceDelegatesPresetReadAndSave()
    {
        var root = TempRoot();
        var fake = new FakeTsg809Device(product: "USB Receiver", serialNumber: "SN-1");
        var service = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());

        var presets = service.GetPresets();
        Assert.Equal(3, presets.Count);
        Assert.Equal("预设 1", presets[0].Name);
        presets[1].Name = "打游戏";
        presets[1].Bindings[0] = TsgTestHelpers.KeyboardABinding(1);

        var saved = await service.SavePresetsAsync(presets);

        Assert.Equal("打游戏", saved[1].Name);
        Assert.Equal("key.a", service.GetPresets()[1].Bindings[0].ActionId);
        var reloaded = await Tsg809Service.CreateAsync(root, fake, TsgTestOptions.Session());
        Assert.Equal("打游戏", reloaded.GetPresets()[1].Name);
        Assert.Equal("预设 3", reloaded.GetPresets()[2].Name);
    }
}
