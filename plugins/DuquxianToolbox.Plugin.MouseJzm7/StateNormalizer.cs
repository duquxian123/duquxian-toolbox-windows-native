using System.Text.Json;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>
/// 把磁盘上的任意 JSON 规整成固定 3 个槽位（id 1/2/3）的配置状态（移植自 main/normalize.ts）。
/// 多余档案会被重映射到空槽位，activeProfileId 随档案 ID 一起重映射。
/// </summary>
public static class StateNormalizer
{
    public static MouseState? NormalizeState(JsonElement? input)
    {
        if (input is not { ValueKind: JsonValueKind.Object } source)
        {
            return null;
        }

        if (JsValue.Get(source, "profiles") is not { ValueKind: JsonValueKind.Array } profilesArray)
        {
            return null;
        }

        var rawProfiles = JsValue.ArrayItems(profilesArray);
        var defaults = Jzm7Protocol.CreateDefaultState();
        var sourceProfiles = rawProfiles
            .Where(item => item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            .ToList();
        var used = new HashSet<int>();
        var ids = defaults.Profiles.Select(profile => profile.Id).ToList();
        var slots = new MouseProfile?[3];
        var remappedActiveIds = new Dictionary<string, string>(StringComparer.Ordinal);

        for (int slotIndex = 0; slotIndex < ids.Count; slotIndex++)
        {
            string id = ids[slotIndex];
            int sourceIndex = -1;
            for (int index = 0; index < sourceProfiles.Count; index++)
            {
                if (!used.Contains(index) && JsValue.ToJsString(JsValue.Get(sourceProfiles[index], "id")) == id)
                {
                    sourceIndex = index;
                    break;
                }
            }

            if (sourceIndex < 0)
            {
                continue;
            }

            used.Add(sourceIndex);
            var sourceProfile = sourceProfiles[sourceIndex];
            slots[slotIndex] = Jzm7Protocol.SanitizeProfile(sourceProfile, defaults.Profiles[slotIndex]);
            var stringId = JsValue.AsString(JsValue.Get(sourceProfile, "id"));
            if (stringId != null)
            {
                remappedActiveIds[stringId] = id;
            }
        }

        for (int sourceIndex = 0; sourceIndex < sourceProfiles.Count; sourceIndex++)
        {
            if (used.Contains(sourceIndex))
            {
                continue;
            }

            int slotIndex = Array.IndexOf(slots, null);
            if (slotIndex < 0)
            {
                break;
            }

            used.Add(sourceIndex);
            var sourceProfile = sourceProfiles[sourceIndex];
            slots[slotIndex] = Jzm7Protocol.SanitizeProfile(sourceProfile, defaults.Profiles[slotIndex]);
            var stringId = JsValue.AsString(JsValue.Get(sourceProfile, "id"));
            if (stringId != null)
            {
                remappedActiveIds[stringId] = ids[slotIndex];
            }
        }

        var profiles = new List<MouseProfile>(3);
        for (int index = 0; index < 3; index++)
        {
            profiles.Add(slots[index] ?? defaults.Profiles[index].Clone());
        }

        var activeInput = JsValue.Get(source, "activeProfileId");
        var activeString = JsValue.AsString(activeInput);
        string activeProfileId;
        if (activeString != null && remappedActiveIds.TryGetValue(activeString, out var remapped))
        {
            activeProfileId = remapped;
        }
        else if (activeString != null && profiles.Any(profile => profile.Id == activeString))
        {
            activeProfileId = activeString;
        }
        else
        {
            activeProfileId = profiles[0].Id;
        }

        return new MouseState
        {
            Version = 1,
            ActiveProfileId = activeProfileId,
            Profiles = profiles,
            LegacyImported = JsValue.Get(source, "legacyImported") is { ValueKind: JsonValueKind.True },
        };
    }

    public static int ProfileCount(JsonElement? input)
    {
        if (input is not { ValueKind: JsonValueKind.Object } source)
        {
            return 0;
        }

        return JsValue.Get(source, "profiles") is { ValueKind: JsonValueKind.Array } profiles
            ? profiles.GetArrayLength()
            : 0;
    }
}
