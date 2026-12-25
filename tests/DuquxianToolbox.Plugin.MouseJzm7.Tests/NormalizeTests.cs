using System.Text.Json;

namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>移植自 tests/normalize.test.ts。</summary>
public class NormalizeTests
{
    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string RawState(string activeProfileId, string profilesJson)
        => $$"""{"version":1,"activeProfileId":"{{activeProfileId}}","legacyImported":false,"profiles":[{{profilesJson}}]}""";

    [Fact]
    public void FillsMissingProfilesWithoutDuplicatingARetainedProfile()
    {
        var profile = Jzm7Protocol.CreateDefaultState().Profiles[1];
        profile.Name = "保留配置";

        var normalized = StateNormalizer.NormalizeState(Parse(RawState("2", Jzm7Json.Serialize(profile))));

        Assert.NotNull(normalized);
        Assert.Equal(new[] { "1", "2", "3" }, normalized!.Profiles.Select(item => item.Id).ToArray());
        Assert.Equal("保留配置", normalized.Profiles[1].Name);
        Assert.Equal("2", normalized.ActiveProfileId);
    }

    [Fact]
    public void RemapsExtraLegacyProfilesToUniqueTargetSlots()
    {
        var defaults = Jzm7Protocol.CreateDefaultState();
        string Profile(int index, string id, string name)
        {
            var clone = defaults.Profiles[index].Clone();
            clone.Id = id;
            clone.Name = name;
            return Jzm7Json.Serialize(clone);
        }

        var profiles = string.Join(",", new[]
        {
            Profile(0, "0", "旧一"),
            Profile(1, "1", "旧二"),
            Profile(2, "2", "旧三"),
            Profile(0, "3", "旧四"),
        });

        var normalized = StateNormalizer.NormalizeState(Parse(RawState("0", profiles)));

        Assert.NotNull(normalized);
        Assert.Equal(new[] { "1", "2", "3" }, normalized!.Profiles.Select(item => item.Id).ToArray());
        Assert.Equal(3, normalized.Profiles.Select(item => item.Id).Distinct().Count());
        Assert.Equal("1", normalized.ActiveProfileId);
    }

    [Fact]
    public void KeepsTheActiveProfileMappedByIdWhenSourceOrderDiffers()
    {
        var defaults = Jzm7Protocol.CreateDefaultState();
        var second = defaults.Profiles[1].Clone();
        second.Name = "第二";
        var first = defaults.Profiles[0].Clone();
        first.Name = "第一";

        var profiles = Jzm7Json.Serialize(second) + "," + Jzm7Json.Serialize(first);
        var normalized = StateNormalizer.NormalizeState(Parse(RawState("1", profiles)));

        Assert.NotNull(normalized);
        Assert.Equal("1", normalized!.ActiveProfileId);
        Assert.Equal("第一", normalized.Profiles[0].Name);
        Assert.Equal("第二", normalized.Profiles[1].Name);
    }
}
