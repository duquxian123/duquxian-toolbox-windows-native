using System.IO;
using System.Text.Json.Nodes;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/main-store.test.ts。</summary>
public class MainStoreTests : IDisposable
{
    private readonly List<string> _roots = [];

    private string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "tsg809-store-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task StoresExactlyOneMainProfileAndSanitizesSavedInput()
    {
        var root = TempRoot();
        var store = await MouseTsg809Store.CreateAsync(root);
        var defaults = TsgProtocol.CreateDefaultState().Profile;
        var input = defaults.Clone();
        input.Name = "  我的配置  ";
        input.Config.DpiIndex = 99;
        input.Config.DpiLevels = [100, 800, 1600, 2400, 3200, 6400];

        var state = await store.SaveProfileAsync(input);

        Assert.Equal("main", state.Profile.Id);
        Assert.Equal("我的配置", state.Profile.Name);
        Assert.Equal(5, state.Profile.Config.DpiIndex);
        Assert.Equal(200, state.Profile.Config.DpiLevels[0]);
        await store.FlushAsync();

        var reloaded = await MouseTsg809Store.CreateAsync(root);
        Assert.Equal("我的配置", reloaded.GetState().Profile.Name);
        Assert.Equal(200, reloaded.GetState().Profile.Config.DpiLevels[0]);
    }

    [Fact]
    public async Task KeepsFieldsOmittedByAPartialSave()
    {
        var root = TempRoot();
        var store = await MouseTsg809Store.CreateAsync(root);
        var original = store.GetProfile();
        var changedRate = original.Config.ReportRateIndex == 3 ? 2 : original.Config.ReportRateIndex + 1;
        var patch = new JsonObject { ["config"] = TsgJson.ToNode(original.Config) };
        patch["config"]!["reportRateIndex"] = changedRate;

        var state = await store.SaveProfileAsync(patch);

        Assert.Equal(original.Name, state.Profile.Name);
        Assert.Equal(changedRate, state.Profile.Config.ReportRateIndex);
        Assert.Equal(TsgJson.Serialize(original.Bindings), TsgJson.Serialize(state.Profile.Bindings));
    }

    [Fact]
    public async Task BackupsAndReplacesMalformedJsonWithoutCrashing()
    {
        var root = TempRoot();
        await File.WriteAllTextAsync(Path.Combine(root, "tsg809.json"), "{not-json");

        var store = await MouseTsg809Store.CreateAsync(root);

        Assert.Equal("main", store.GetProfile().Id);
        var files = Directory.GetFiles(root);
        Assert.True(files.Length > 1);
    }

    [Fact]
    public async Task CommitsAHardwareVerifiedProfileOnlyWhenExplicitlyCalled()
    {
        var root = TempRoot();
        var store = await MouseTsg809Store.CreateAsync(root);
        var before = store.GetProfile();
        var applied = before.Clone();
        applied.Name = "已读回确认";

        Assert.Equal(before.Name, store.GetProfile().Name);
        await store.CommitAppliedProfileAsync(applied);
        Assert.Equal("已读回确认", store.GetProfile().Name);
    }
}
