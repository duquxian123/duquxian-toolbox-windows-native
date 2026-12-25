using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>设备读回内容与目标配置的比较（移植自 main/profile-compare.ts）。</summary>
public static class TsgProfileCompare
{
    public static bool SameConfig(Tsg809Config left, Tsg809Config right)
        => left.DpiIndex == right.DpiIndex
           && left.DpiLevels.SequenceEqual(right.DpiLevels)
           && left.ReportRateIndex == right.ReportRateIndex
           && left.LightMode == right.LightMode
           && left.ScrollReverse == right.ScrollReverse
           && left.LodValue == right.LodValue
           && left.SensorFlags == right.SensorFlags
           && left.KeyRespond == right.KeyRespond
           && left.SleepMinutes == right.SleepMinutes
           && left.GameMode == right.GameMode
           && left.WakeupMode == right.WakeupMode
           && left.MoveLight == right.MoveLight;

    /// <summary>
    /// 槽位 9（索引 8）写入后读回恒为 00 00 00 00，实际功能按写入值生效，
    /// 设备无法报告该槽位，比较时排除不可靠读回的槽位。
    /// </summary>
    private static List<KeyBinding> ReliableBindings(IEnumerable<KeyBinding> bindings)
        => bindings
            .Where(binding => TsgProtocol.IsBindingReadbackReliable(binding.Index))
            .OrderBy(binding => binding.Index)
            .ToList();

    public static bool SameBindings(IReadOnlyList<KeyBinding> left, IReadOnlyList<KeyBinding> right)
    {
        var reliableLeft = ReliableBindings(left);
        var reliableRight = ReliableBindings(right);
        if (reliableLeft.Count != reliableRight.Count)
        {
            return false;
        }

        for (var index = 0; index < reliableLeft.Count; index++)
        {
            var a = reliableLeft[index];
            var b = reliableRight[index];
            if (a.Index != b.Index
                || a.Type != b.Type
                || a.Code1 != b.Code1
                || a.Code2 != b.Code2
                || a.Code3 != b.Code3)
            {
                return false;
            }
        }

        return true;
    }

    private static List<MouseMacro> OrderedMacros(MouseProfile profile)
    {
        var byId = new Dictionary<string, MouseMacro>(StringComparer.Ordinal);
        foreach (var macro in profile.Macros)
        {
            byId[macro.Id] = macro;
        }

        var ordered = new List<MouseMacro>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in profile.Bindings.OrderBy(binding => binding.Index))
        {
            if (string.IsNullOrEmpty(binding.MacroId))
            {
                continue;
            }

            if (!byId.TryGetValue(binding.MacroId, out var macro) || !used.Add(macro.Id))
            {
                continue;
            }

            ordered.Add(macro);
        }

        foreach (var macro in profile.Macros)
        {
            if (used.Add(macro.Id))
            {
                ordered.Add(macro);
            }
        }

        return ordered;
    }

    private static bool SameSteps(IReadOnlyList<MacroStep> left, IReadOnlyList<MacroStep> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            var a = left[index];
            var b = right[index];
            if (a.Kind != b.Kind || a.Code != b.Code || a.Down != b.Down || a.DelayMs != b.DelayMs)
            {
                return false;
            }
        }

        return true;
    }

    public static bool SameMacros(MouseProfile left, MouseProfile right)
    {
        var leftMacros = OrderedMacros(left);
        var rightMacros = OrderedMacros(right);
        if (leftMacros.Count != rightMacros.Count)
        {
            return false;
        }

        for (var index = 0; index < leftMacros.Count; index++)
        {
            if (!SameSteps(leftMacros[index].Steps, rightMacros[index].Steps))
            {
                return false;
            }
        }

        return true;
    }

    public static bool ProfilesEqual(MouseProfile left, MouseProfile right)
        => SameConfig(left.Config, right.Config)
           && SameBindings(left.Bindings, right.Bindings);
}
