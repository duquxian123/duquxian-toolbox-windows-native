namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>配置编辑状态的纯函数（移植自 shared/profile-state.ts）。</summary>
public static class ProfileState
{
    private static bool ProfilesEqual(IEnumerable<MouseProfile> left, IEnumerable<MouseProfile> right)
        => Jzm7Json.Serialize(left.ToList()) == Jzm7Json.Serialize(right.ToList());

    public static MouseState UpdateProfileById(MouseState state, string profileId, Func<MouseProfile, MouseProfile> update)
    {
        var next = state.Clone();
        for (int index = 0; index < next.Profiles.Count; index++)
        {
            if (next.Profiles[index].Id == profileId)
            {
                next.Profiles[index] = update(next.Profiles[index]);
            }
        }

        return next;
    }

    public static MouseState AddMacroToProfile(MouseState state, string profileId, MouseMacro macro)
        => UpdateProfileById(state, profileId, profile =>
        {
            profile.Macros.Add(macro.Clone());
            return profile;
        });

    /// <summary>只有配置内容变化才算“未保存”；切换当前配置不影响。</summary>
    public static bool IsStateDirty(MouseState? state, MouseState? savedState)
    {
        if (state == null || savedState == null)
        {
            return false;
        }

        return !ProfilesEqual(state.Profiles, savedState.Profiles);
    }

    public static MouseState MarkProfileApplied(MouseState savedState, MouseProfile appliedProfile)
    {
        var next = savedState.Clone();
        next.ActiveProfileId = appliedProfile.Id;
        for (int index = 0; index < next.Profiles.Count; index++)
        {
            if (next.Profiles[index].Id == appliedProfile.Id)
            {
                next.Profiles[index] = appliedProfile.Clone();
            }
        }

        return next;
    }

    public static MouseState MarkActiveProfileSaved(MouseState savedState, string profileId)
    {
        var next = savedState.Clone();
        next.ActiveProfileId = profileId;
        return next;
    }

    public static MouseState CancelCurrentProfileChanges(MouseState state, MouseState savedState)
    {
        var savedProfile = savedState.FindProfile(state.ActiveProfileId);
        if (savedProfile == null)
        {
            return state;
        }

        return UpdateProfileById(state, savedProfile.Id, _ => savedProfile.Clone());
    }

    public static MouseState RestoreSavedProfileIfUnchanged(MouseState savedState, MouseProfile expected, MouseProfile previous)
    {
        var current = savedState.FindProfile(expected.Id);
        if (current == null || !ProfilesEqual(new[] { current }, new[] { expected }))
        {
            return savedState;
        }

        return UpdateProfileById(savedState, previous.Id, _ => previous.Clone());
    }
}
