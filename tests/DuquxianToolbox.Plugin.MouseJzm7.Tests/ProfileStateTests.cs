namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>移植自 tests/profile-state.test.ts。</summary>
public class ProfileStateTests
{
    [Fact]
    public void IgnoresActiveProfileSelectionWhenDeterminingDirtyState()
    {
        var saved = Jzm7Protocol.CreateDefaultState();
        var switched = saved.Clone();
        switched.ActiveProfileId = "2";

        Assert.False(ProfileState.IsStateDirty(switched, saved));

        var edited = ProfileState.UpdateProfileById(switched, "2", profile =>
        {
            profile.Name = "第二配置已修改";
            return profile;
        });
        Assert.True(ProfileState.IsStateDirty(edited, saved));
    }

    [Fact]
    public void MarksOnlyTheAppliedProfileAsSaved()
    {
        var saved = Jzm7Protocol.CreateDefaultState();
        saved.Profiles[1].Name = "第二配置基线";
        var state = saved.Clone();
        state = ProfileState.UpdateProfileById(state, "1", profile =>
        {
            profile.Name = "第一配置已修改";
            return profile;
        });
        state = ProfileState.UpdateProfileById(state, "2", profile =>
        {
            profile.Name = "第二配置未保存修改";
            return profile;
        });

        var nextSaved = ProfileState.MarkProfileApplied(saved, state.Profiles[0]);

        Assert.Equal("第一配置已修改", nextSaved.Profiles[0].Name);
        Assert.Equal("第二配置基线", nextSaved.Profiles[1].Name);
        Assert.Equal("1", nextSaved.ActiveProfileId);
        Assert.True(ProfileState.IsStateDirty(state, nextSaved));
    }

    [Fact]
    public void UpdatesOnlyActiveProfileIdWhenSwitchingProfiles()
    {
        var saved = Jzm7Protocol.CreateDefaultState();
        saved.Profiles[0].Name = "未保存修改";

        var nextSaved = ProfileState.MarkActiveProfileSaved(saved, "3");

        Assert.Equal("3", nextSaved.ActiveProfileId);
        Assert.Equal("未保存修改", nextSaved.Profiles[0].Name);
    }

    [Fact]
    public void CancelsOnlyTheCurrentProfileAndPreservesOtherUnsavedEdits()
    {
        var saved = Jzm7Protocol.CreateDefaultState();
        var state = ProfileState.UpdateProfileById(saved.Clone(), "1", profile =>
        {
            profile.Name = "第一配置修改";
            return profile;
        });
        state = ProfileState.UpdateProfileById(state, "2", profile =>
        {
            profile.Name = "第二配置修改";
            return profile;
        });

        var cancelled = ProfileState.CancelCurrentProfileChanges(state, saved);

        Assert.Equal("配置 1", cancelled.Profiles[0].Name);
        Assert.Equal("第二配置修改", cancelled.Profiles[1].Name);
        Assert.True(ProfileState.IsStateDirty(cancelled, saved));

        var switched = cancelled.Clone();
        switched.ActiveProfileId = "2";
        var allCancelled = ProfileState.CancelCurrentProfileChanges(switched, saved);
        Assert.Equal("配置 2", allCancelled.Profiles[1].Name);
        Assert.False(ProfileState.IsStateDirty(allCancelled, saved));
    }

    [Fact]
    public void AddsAMacroToOneProfileBaselineAndCanRollItBack()
    {
        var saved = Jzm7Protocol.CreateDefaultState();
        saved.Profiles[1].Name = "另一配置修改";
        var macro = new MouseMacro
        {
            Id = "macro-new",
            Title = "新宏",
            Steps = new List<MacroStep>(),
            LoopCount = 0,
        };
        var next = ProfileState.AddMacroToProfile(saved, "1", macro);
        var previous = saved.Profiles[0];
        var expected = next.Profiles[0];

        Assert.Single(expected.Macros);
        Assert.Equal("另一配置修改", next.Profiles[1].Name);

        var rolledBack = ProfileState.RestoreSavedProfileIfUnchanged(next, expected, previous);
        Assert.Empty(rolledBack.Profiles[0].Macros);
        Assert.Equal("另一配置修改", rolledBack.Profiles[1].Name);
    }
}
