using System.Text.Json.Nodes;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/protocol.test.ts。</summary>
public class ProtocolTests
{
    // ------------------------------------------------------------------ 默认值与清洗

    [Fact]
    public void CreatesAComplete3311DefaultProfile()
    {
        var state = TsgProtocol.CreateDefaultState();
        Assert.Equal(1, state.Version);
        Assert.Equal("main", state.Profile.Id);

        var config = state.Profile.Config;
        Assert.Equal(2, config.DpiIndex);
        Assert.Equal(new[] { 800, 1600, 2400, 3200, 5000, 12000 }, config.DpiLevels);
        Assert.Equal(3, config.ReportRateIndex);
        Assert.Equal(0, config.LightMode);
        Assert.False(config.ScrollReverse);
        Assert.Equal(1, config.LodValue);
        Assert.Equal(0x35, config.SensorFlags);
        Assert.Equal(8, config.KeyRespond);
        Assert.Equal(10, config.SleepMinutes);
        Assert.False(config.GameMode);
        Assert.Equal(1, config.WakeupMode);
        Assert.True(config.MoveLight);
        Assert.Null(config.RawHighspeedFlags);
        Assert.Null(config.RawWakeupFlags);

        Assert.Equal(9, state.Profile.Bindings.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, state.Profile.Bindings.Select(binding => binding.Index));

        var left = state.Profile.Bindings[0];
        Assert.Equal("mouse.left", left.ActionId);
        Assert.Equal(32, left.Type);
        Assert.Equal(1, left.Code1);

        var dpiCycle = state.Profile.Bindings[5];
        Assert.Equal("mouse.dpiCycle", dpiCycle.ActionId);
        Assert.Equal(33, dpiCycle.Type);
        Assert.Equal(85, dpiCycle.Code1);

        var scrollUp = state.Profile.Bindings[6];
        Assert.Equal("mouse.scrollUp", scrollUp.ActionId);
        Assert.Equal(33, scrollUp.Type);
        Assert.Equal(56, scrollUp.Code1);
        Assert.Equal(1, scrollUp.Code2);

        var scrollDown = state.Profile.Bindings[7];
        Assert.Equal("mouse.scrollDown", scrollDown.ActionId);
        Assert.Equal(33, scrollDown.Type);
        Assert.Equal(56, scrollDown.Code1);
        Assert.Equal(255, scrollDown.Code2);

        var light = state.Profile.Bindings[8];
        Assert.Equal("mouse.light", light.ActionId);
        Assert.Equal(33, light.Type);
        Assert.Equal(170, light.Code1);

        Assert.Empty(state.Profile.Macros);
    }

    [Fact]
    public void MarksSlot9AsUnreadableWhileOtherSlotsStayReliable()
    {
        Assert.Contains(8, TsgProtocol.UnreadableBindingIndexes);
        Assert.Single(TsgProtocol.UnreadableBindingIndexes);
        Assert.False(TsgProtocol.IsBindingReadbackReliable(8));
        Assert.True(TsgProtocol.IsBindingReadbackReliable(5));
        Assert.True(TsgProtocol.IsBindingReadbackReliable(7));
    }

    [Fact]
    public void EncodesTheOfficialDefaultBindingsForAllNineSlots()
    {
        var profile = TsgProtocol.CreateDefaultState().Profile;
        Assert.Empty(TsgProtocol.ValidateProfile(profile));
        var write = TsgProtocol.BuildBindingsWriteCommand(profile.Bindings);
        Assert.Equal(
            new byte[]
            {
                0x20, 0x01, 0x00, 0x00,
                0x20, 0x02, 0x00, 0x00,
                0x20, 0x04, 0x00, 0x00,
                0x20, 0x08, 0x00, 0x00,
                0x20, 0x10, 0x00, 0x00,
                0x21, 0x55, 0x00, 0x00,
                0x21, 0x38, 0x01, 0x00,
                0x21, 0x38, 0xff, 0x00,
                0x21, 0xaa, 0x00, 0x00,
            },
            write.Payload[8..44]);
    }

    [Fact]
    public void KeepsTheHardwareScrollLayoutWhenParsingTheCaptured36ByteFrame()
    {
        int[] hardwareBindings =
        [
            0x20, 0x01, 0x00, 0x00,
            0x20, 0x02, 0x00, 0x00,
            0x20, 0x04, 0x00, 0x00,
            0x20, 0x08, 0x00, 0x00,
            0x20, 0x10, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x21, 0x38, 0x01, 0x00,
            0x21, 0x38, 0xff, 0x00,
            0x00, 0x00, 0x00, 0x00,
        ];
        var frame = new int[64];
        frame[0] = 0xaa;
        frame[1] = 0x08;
        for (var index = 0; index < hardwareBindings.Length; index++)
        {
            frame[8 + index] = hardwareBindings[index];
        }

        var defaults = TsgProtocol.CreateDefaultState().Profile.Bindings;
        var parsed = TsgProtocol.ParseBindingsResponse(frame, defaults);
        Assert.NotNull(parsed);
        Assert.Equal(
            new[]
            {
                "mouse.left",
                "mouse.right",
                "mouse.middle",
                "mouse.backward",
                "mouse.forward",
                "mouse.dpiCycle",
                "mouse.scrollUp",
                "mouse.scrollDown",
                "mouse.light",
            },
            parsed!.Select(binding => binding.ActionId));

        Assert.Equal(
            new byte[]
            {
                0x20, 0x01, 0x00, 0x00,
                0x20, 0x02, 0x00, 0x00,
                0x20, 0x04, 0x00, 0x00,
                0x20, 0x08, 0x00, 0x00,
                0x20, 0x10, 0x00, 0x00,
                0x21, 0x55, 0x00, 0x00,
                0x21, 0x38, 0x01, 0x00,
                0x21, 0x38, 0xff, 0x00,
                0x21, 0xaa, 0x00, 0x00,
            },
            TsgProtocol.BuildBindingsWriteCommand(parsed).Payload[8..44]);
    }

    [Fact]
    public void ClampsInvalidConfigValuesAndRepairsMalformedBindings()
    {
        // 原测试直接传 JS 对象（可携带 NaN）；这里用 JsonNode 构造等价输入，
        // 第四档为 NaN（JsonValue.Create(double.NaN)），其余字段与原测试一致。
        var raw = TsgTestHelpers.Node(TsgTestHelpers.CloneDefaultProfile());
        raw["name"] = "  ";
        raw["config"] = new JsonObject
        {
            ["dpiIndex"] = 99,
            ["dpiLevels"] = new JsonArray(
                10,
                99999,
                1600,
                JsonValue.Create(double.NaN),
                3200,
                6400),
            ["reportRateIndex"] = -5,
            ["lightMode"] = 99,
            ["scrollReverse"] = true,
            ["lodValue"] = 999,
            ["sensorFlags"] = -1,
            ["keyRespond"] = 300,
            ["sleepMinutes"] = 999,
            ["gameMode"] = true,
            ["wakeupMode"] = 8,
            ["moveLight"] = true,
        };
        var bindings = raw["bindings"]!.AsArray();
        bindings[1] = new JsonObject
        {
            ["index"] = 1,
            ["actionId"] = "mouse.scrollUp",
            ["type"] = 1,
            ["code1"] = 1,
            ["code2"] = 1,
            ["code3"] = 1,
            ["label"] = "鼠标右键",
        };

        var sanitized = TsgProtocol.SanitizeProfile(raw);
        Assert.Equal("TSG809 默认配置", sanitized.Name);
        var config = sanitized.Config;
        Assert.Equal(5, config.DpiIndex);
        Assert.Equal(0, config.ReportRateIndex);
        Assert.Equal(6, config.LightMode);
        Assert.True(config.ScrollReverse);
        Assert.Equal(255, config.LodValue);
        Assert.Equal(0, config.SensorFlags);
        Assert.Equal(255, config.KeyRespond);
        Assert.Equal(255, config.SleepMinutes);
        Assert.True(config.GameMode);
        Assert.Equal(1, config.WakeupMode);
        Assert.True(config.MoveLight);
        Assert.Equal(new[] { 200, 26000, 1600, 3200, 3200, 6400 }, config.DpiLevels);

        var scrollUp = sanitized.Bindings[1];
        Assert.Equal("mouse.scrollUp", scrollUp.ActionId);
        Assert.Equal(33, scrollUp.Type);
        Assert.Equal(56, scrollUp.Code1);
        Assert.Equal(1, scrollUp.Code2);
        Assert.Equal(0, scrollUp.Code3);
    }

    [Fact]
    public void MapsMacroBindingsToCurrentMacroSlotsAndIgnoresStaleIndexes()
    {
        var macros = new List<MouseMacro>
        {
            TsgTestHelpers.Macro("first", "一"),
            TsgTestHelpers.Macro("second", "二"),
            TsgTestHelpers.Macro("third", "三"),
        };
        var binding = TsgProtocol.ResolveBinding(
            new KeyBinding
            {
                Index = 3,
                ActionId = "macro:third",
                Type = 32,
                Code1 = 1,
                Code2 = 9,
                Code3 = 77,
                Label = "",
            },
            macros);
        Assert.Equal(3, binding.Index);
        Assert.Equal("macro:third", binding.ActionId);
        Assert.Equal(112, binding.Type);
        Assert.Equal(2, binding.Code1);
        Assert.Equal(0, binding.Code2);
        Assert.Equal(0, binding.Code3);
        Assert.Equal("third", binding.MacroId);
        Assert.Equal("宏：三", binding.Label);

        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Macros = macros;
        profile.Bindings[2] = new KeyBinding
        {
            Index = 2,
            ActionId = "macro:third",
            Type = 33,
            Code1 = 99,
            Code2 = 42,
            Code3 = 255,
            Label = "旧标签",
            MacroId = "third",
        };
        var sanitized = TsgProtocol.SanitizeProfile(profile);
        var slot = sanitized.Bindings[2];
        Assert.Equal(112, slot.Type);
        Assert.Equal(2, slot.Code1);
        Assert.Equal(0, slot.Code2);
        Assert.Equal(0, slot.Code3);
        Assert.Equal("third", slot.MacroId);
        Assert.Empty(TsgProtocol.ValidateProfile(sanitized));
    }

    [Fact]
    public void RejectsMissingMacrosLeftButtonRemapTooManyMacrosAndOver4096Bytes()
    {
        var missing = TsgTestHelpers.CloneDefaultProfile();
        missing.Bindings[3] = new KeyBinding
        {
            Index = 3,
            ActionId = "macro:missing",
            Type = 112,
            Code1 = 0,
            Code2 = 0,
            Code3 = 0,
            Label = "缺失宏",
            MacroId = "missing",
        };
        Assert.Contains(TsgProtocol.ValidateProfile(missing), item => item == "左侧键 1 绑定的宏不存在");

        var left = TsgTestHelpers.CloneDefaultProfile();
        left.Bindings[0] = new KeyBinding
        {
            Index = 0,
            ActionId = "mouse.right",
            Type = 32,
            Code1 = 2,
            Code2 = 0,
            Code3 = 0,
            Label = left.Bindings[0].Label,
            MacroId = left.Bindings[0].MacroId,
        };
        Assert.Contains("禁止修改鼠标左键绑定", TsgProtocol.ValidateProfile(left));

        var tooMany = TsgTestHelpers.CloneDefaultProfile();
        tooMany.Macros = Enumerable.Range(0, 33)
            .Select(index => TsgTestHelpers.Macro($"m{index}", $"宏{index}"))
            .ToList();
        Assert.Contains(TsgProtocol.ValidateProfile(tooMany), item => item.Contains("不能超过 32"));

        var huge = TsgTestHelpers.CloneDefaultProfile();
        huge.Macros = Enumerable.Range(0, 3)
            .Select(macroIndex => new MouseMacro
            {
                Id = $"huge-{macroIndex}",
                Title = $"超长宏{macroIndex}",
                Steps = Enumerable.Range(0, 400)
                    .Select(stepIndex => new MacroStep
                    {
                        Id = $"s-{macroIndex}-{stepIndex}",
                        Kind = MacroStepKind.Mouse,
                        Code = stepIndex % 2 == 0 ? 1 : 2,
                        Down = stepIndex % 2 == 0,
                        DelayMs = 2,
                        Label = "鼠标",
                    })
                    .ToList(),
            })
            .ToList();
        Assert.Contains(TsgProtocol.ValidateProfile(huge), item => item.Contains("存储上限"));
        var error = Assert.Throws<Tsg809Exception>(() => TsgProtocol.SerializeMacroStorage(huge.Macros));
        Assert.Contains("存储上限", error.Message);
    }

    // ------------------------------------------------------------------ 命令构造与响应解析

    [Fact]
    public void BuildsPaddedReadCommandsForTheCorrectReportIds()
    {
        (EncodedCommand Built, int[] Prefix)[] cases =
        [
            (TsgProtocol.BuildVersionReadCommand(), [0x55, 0x03]),
            (TsgProtocol.BuildBatteryReadCommand(), [0x55, 0x30, 0xa5, 0x0b, 0x2e, 1, 1, 1]),
            (TsgProtocol.BuildConfigReadCommand(), [0x55, 0x0e, 0xa5, 0x0b, 0x30, 1, 1, 1]),
            (TsgProtocol.BuildBindingsReadCommand(), [0x55, 0x08, 0xa5, 0x0b, 0x2c, 0, 0, 0]),
        ];
        foreach (var (built, prefix) in cases)
        {
            Assert.Equal(0, built.ReportId);
            Assert.Equal(64, built.Payload.Length);
            Assert.Equal(prefix.Select(value => (byte)value), built.Payload.Take(prefix.Length));
            Assert.All(built.Payload.Skip(prefix.Length), value => Assert.Equal(0, value));
        }
    }

    [Fact]
    public void EncodesConfigWritesAndParses3311And3395DpiValuesLosslessly()
    {
        foreach (var maxDpi in new[] { 24000, 26000 })
        {
            var config = new Tsg809Config
            {
                DpiIndex = 4,
                DpiLevels = [400, 800, 1600, 3200, 6400, maxDpi],
                ReportRateIndex = 2,
                LightMode = 5,
                ScrollReverse = true,
                LodValue = 2,
                SensorFlags = 0x31,
                KeyRespond = 12,
                SleepMinutes = 25,
                GameMode = true,
                WakeupMode = 1,
                MoveLight = true,
            };
            var write = TsgProtocol.BuildConfigWriteCommand(config);
            Assert.Equal(64, write.Payload.Length);
            Assert.Equal(
                new byte[] { 0x55, 0x0f, 0xae, 0x0a, 0x2f, 1, 1, 1, 0, 5, 3, 6, 5 },
                write.Payload[..13]);
            Assert.Equal(
                new byte[]
                {
                    0x90, 0x01, 0x20, 0x03, 0x40, 0x06, 0x80, 0x0c, 0x00, 0x19,
                    (byte)(maxDpi & 0xff),
                    (byte)(maxDpi >> 8),
                },
                write.Payload[13..25]);
            Assert.Equal(
                new byte[] { 1, 2, 0x31, 12, 25, 1, 0x11 },
                write.Payload[48..55]);

            var parsed = TsgProtocol.ParseConfigResponse(TsgTestHelpers.ConfigResponse(config), config);
            Assert.NotNull(parsed);
            Assert.Equal(TsgJson.Serialize(config), TsgJson.Serialize(parsed!));
        }
    }

    [Fact]
    public void UsesFallbackConfigForErasedReadsAndRejectsWrongResponses()
    {
        var fallback = TsgProtocol.CreateDefaultState().Profile.Config;
        var erased = new int[64];
        erased[0] = 0xaa;
        erased[1] = 0x0e;
        var fromErased = TsgProtocol.ParseConfigResponse(erased, fallback);
        Assert.NotNull(fromErased);
        Assert.Equal(TsgJson.Serialize(fallback), TsgJson.Serialize(fromErased!));
        Assert.Null(TsgProtocol.ParseConfigResponse(erased, fallback, allowBlankFallback: false));
        Assert.Null(TsgProtocol.ParseConfigResponse([0xaa, 0xfa], fallback));
        Assert.Null(TsgProtocol.ParseConfigResponse([0x00, 0x0e], fallback));
    }

    [Fact]
    public void ReadsTheWakeupFlagBitAndKeepsWakeupMoveLightParsingStable()
    {
        var config = TsgProtocol.CreateDefaultState().Profile.Config;
        Assert.Equal(1, config.WakeupMode);
        Assert.True(config.MoveLight);

        var capturedBefore = TsgTestHelpers.ConfigResponse(config);
        capturedBefore[54] = 0x55;
        var parsedBefore = TsgProtocol.ParseConfigResponse(capturedBefore, config);
        Assert.NotNull(parsedBefore);
        Assert.Equal(1, parsedBefore!.WakeupMode);
        Assert.True(parsedBefore.MoveLight);
        Assert.Equal(0x55, parsedBefore.RawWakeupFlags);

        var capturedAfterWrite = TsgTestHelpers.ConfigResponse(config);
        capturedAfterWrite[54] = 0x54;
        var parsedAfter = TsgProtocol.ParseConfigResponse(capturedAfterWrite, config);
        Assert.NotNull(parsedAfter);
        Assert.Equal(1, parsedAfter!.WakeupMode);
        Assert.True(parsedAfter.MoveLight);
        Assert.Equal(0x54, parsedAfter.RawWakeupFlags);

        Tsg809Config WithFlags(int value)
        {
            var bytes = TsgTestHelpers.ConfigResponse(config);
            bytes[54] = value;
            var parsed = TsgProtocol.ParseConfigResponse(bytes, config);
            Assert.NotNull(parsed);
            return parsed!;
        }

        var flags00 = WithFlags(0x00);
        Assert.Equal(0, flags00.WakeupMode);
        Assert.False(flags00.MoveLight);
        Assert.Null(flags00.RawWakeupFlags);

        var flags04 = WithFlags(0x04);
        Assert.Equal(0, flags04.WakeupMode);
        Assert.True(flags04.MoveLight);

        var flags10 = WithFlags(0x10);
        Assert.Equal(1, flags10.WakeupMode);
        Assert.False(flags10.MoveLight);

        var flags15 = WithFlags(0x15);
        Assert.Equal(1, flags15.WakeupMode);
        Assert.True(flags15.MoveLight);
    }

    [Fact]
    public void AcceptsTheObserved3311ReadbackAfterWritingTheDefaultConfig()
    {
        var config = TsgProtocol.CreateDefaultState().Profile.Config.Clone();
        config.GameMode = true;
        var write = TsgProtocol.BuildConfigWriteCommand(config);
        var readback = new int[64];
        readback[0] = 0xaa;
        readback[1] = 0x0e;
        readback[2] = 0xa5;
        readback[3] = 0xf4;
        for (var index = 9; index <= 54; index++)
        {
            readback[index] = write.Payload[index];
        }

        readback[53] = 0x01;
        readback[54] = 0x54;
        var parsed = TsgProtocol.ParseConfigResponse(readback, config);
        Assert.NotNull(parsed);

        var expected = config.Clone();
        expected.RawWakeupFlags = 0x54;
        Assert.Equal(TsgJson.Serialize(expected), TsgJson.Serialize(parsed!));
    }

    [Fact]
    public void PreservesExtraRawHighspeedAndWakeupFlagBitsWhenRoundTripping()
    {
        var config = TsgProtocol.CreateDefaultState().Profile.Config;
        foreach (var rawByte in new[] { 0x00, 0x01, 0x04, 0x05, 0x10, 0x11, 0x14, 0x15, 0x40, 0x50, 0x51, 0x54, 0x55 })
        {
            var frame = TsgTestHelpers.ConfigResponse(config);
            frame[54] = rawByte;
            var parsed = TsgProtocol.ParseConfigResponse(frame, config);
            Assert.NotNull(parsed);
            var write = TsgProtocol.BuildConfigWriteCommand(parsed!);
            Assert.Equal((byte)rawByte, write.Payload[54]);
        }

        var frame51 = TsgTestHelpers.ConfigResponse(config);
        frame51[54] = 0x51;
        var parsed51 = TsgProtocol.ParseConfigResponse(frame51, config);
        Assert.NotNull(parsed51);
        Assert.Equal(1, parsed51!.WakeupMode);
        Assert.True(parsed51.MoveLight);
        Assert.Equal(0x51, parsed51.RawWakeupFlags);

        var moveOff = parsed51.Clone();
        moveOff.MoveLight = false;
        Assert.Equal(0x50, TsgProtocol.BuildConfigWriteCommand(moveOff).Payload[54]);

        var wakeupOff = parsed51.Clone();
        wakeupOff.WakeupMode = 0;
        Assert.Equal(0x01, TsgProtocol.BuildConfigWriteCommand(wakeupOff).Payload[54]);

        var bothOff = parsed51.Clone();
        bothOff.WakeupMode = 0;
        bothOff.MoveLight = false;
        Assert.Equal(0x00, TsgProtocol.BuildConfigWriteCommand(bothOff).Payload[54]);

        var frameWithGameBits = TsgTestHelpers.ConfigResponse(config);
        frameWithGameBits[53] = 0x03;
        var parsedGame = TsgProtocol.ParseConfigResponse(frameWithGameBits, config);
        Assert.NotNull(parsedGame);
        Assert.True(parsedGame!.GameMode);
        Assert.Equal(0x03, parsedGame.RawHighspeedFlags);

        var gameOff = parsedGame.Clone();
        gameOff.GameMode = false;
        Assert.Equal(0x02, TsgProtocol.BuildConfigWriteCommand(gameOff).Payload[53]);

        var withParsed51 = TsgJson.ToNode(TsgProtocol.CreateDefaultState().Profile)!.AsObject();
        withParsed51["config"] = TsgJson.ToNode(parsed51);
        Assert.Equal(0x51, TsgProtocol.SanitizeProfile(withParsed51).Config.RawWakeupFlags);

        var oversized = config.Clone();
        oversized.RawWakeupFlags = 999;
        var withOversized = TsgJson.ToNode(TsgProtocol.CreateDefaultState().Profile)!.AsObject();
        withOversized["config"] = TsgJson.ToNode(oversized);
        Assert.Null(TsgProtocol.SanitizeProfile(withOversized).Config.RawWakeupFlags);
    }

    [Fact]
    public void BuildsTheOfficial3311LightModeCommand()
    {
        var write = TsgProtocol.BuildLightModeCommand(5);
        Assert.Equal(0, write.ReportId);
        Assert.Equal(64, write.Payload.Length);
        Assert.Equal(new byte[] { 0x55, 0x21, 0x00, 0x00, 0x03, 0, 0, 0, 0, 0, 5 }, write.Payload[..11]);
        Assert.All(write.Payload.Skip(11), value => Assert.Equal(0, value));
    }

    [Fact]
    public void EncodesTheNineBindingSlotsAndFixedTrailingVendorBytes()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Macros = [TsgTestHelpers.Macro("demo", "演示宏")];
        var macroBinding = profile.Bindings[3];
        macroBinding.ActionId = "macro:demo";
        macroBinding.Code3 = 9;
        profile.Bindings[3] = TsgProtocol.ResolveBinding(macroBinding, profile.Macros);

        var write = TsgProtocol.BuildBindingsWriteCommand(profile.Bindings);
        Assert.Equal(64, write.Payload.Length);
        Assert.Equal(new byte[] { 0x55, 0x09, 0xa5, 0x22, 0x2c, 0, 0, 0 }, write.Payload[..8]);
        Assert.Equal(new byte[] { 112, 0, 0, 0 }, write.Payload[(8 + 3 * 4)..(8 + 4 * 4)]);
        Assert.Equal(new byte[] { 0x21, 0x61, 0, 0 }, write.Payload[44..48]);
        Assert.All(write.Payload.Skip(48), value => Assert.Equal(0, value));

        var parsed = TsgProtocol.ParseBindingsResponse(TsgTestHelpers.BindingsResponse(profile.Bindings), profile.Bindings);
        Assert.NotNull(parsed);
        var slot3 = parsed![3];
        Assert.Equal("macro:demo", slot3.ActionId);
        Assert.Equal(112, slot3.Type);
        Assert.Equal(0, slot3.Code1);
        Assert.Equal(0, slot3.Code2);
        Assert.Equal(0, slot3.Code3);
        Assert.Equal("demo", slot3.MacroId);

        var slot5 = parsed[5];
        Assert.Equal("mouse.dpiCycle", slot5.ActionId);
        Assert.Equal(33, slot5.Type);
        Assert.Equal(85, slot5.Code1);

        var slot6 = parsed[6];
        Assert.Equal("mouse.scrollUp", slot6.ActionId);
        Assert.Equal(33, slot6.Type);
        Assert.Equal(56, slot6.Code1);
        Assert.Equal(1, slot6.Code2);

        var slot7 = parsed[7];
        Assert.Equal("mouse.scrollDown", slot7.ActionId);
        Assert.Equal(33, slot7.Type);
        Assert.Equal(56, slot7.Code1);
        Assert.Equal(255, slot7.Code2);

        var slot8 = parsed[8];
        Assert.Equal("mouse.light", slot8.ActionId);
        Assert.Equal(33, slot8.Type);
        Assert.Equal(170, slot8.Code1);
    }

    [Fact]
    public void SubstitutesDefaultBindingsWhenTheDeviceReportsAnUnsetSlot()
    {
        var defaults = TsgProtocol.CreateDefaultState().Profile.Bindings;
        var bytes = new int[64];
        bytes[0] = 0xaa;
        bytes[1] = 0x08;
        bytes[8 + 5 * 4] = 0;
        bytes[8 + 6 * 4] = 0;
        bytes[8 + 8 * 4] = 255;
        var parsed = TsgProtocol.ParseBindingsResponse(bytes, defaults);
        Assert.NotNull(parsed);

        var slot5 = parsed![5];
        Assert.Equal("mouse.dpiCycle", slot5.ActionId);
        Assert.Equal(33, slot5.Type);
        Assert.Equal(85, slot5.Code1);

        var slot6 = parsed[6];
        Assert.Equal("mouse.scrollUp", slot6.ActionId);
        Assert.Equal(33, slot6.Type);
        Assert.Equal(56, slot6.Code1);
        Assert.Equal(1, slot6.Code2);

        var slot7 = parsed[7];
        Assert.Equal("mouse.scrollDown", slot7.ActionId);
        Assert.Equal(33, slot7.Type);
        Assert.Equal(56, slot7.Code1);
        Assert.Equal(255, slot7.Code2);

        var slot8 = parsed[8];
        Assert.Equal("mouse.light", slot8.ActionId);
        Assert.Equal(33, slot8.Type);
        Assert.Equal(170, slot8.Code1);
    }

    [Fact]
    public void KeepsTheDeviceNeverSleepByteValueWhenSanitizing()
    {
        var withNeverSleep = TsgTestHelpers.CloneDefaultProfile();
        withNeverSleep.Config.SleepMinutes = 255;
        var sanitized = TsgProtocol.SanitizeProfile(withNeverSleep);
        Assert.Equal(255, sanitized.Config.SleepMinutes);
        Assert.Empty(TsgProtocol.ValidateProfile(sanitized));
    }

    [Fact]
    public void ParsesVersionAndBatteryNotificationsStrictly()
    {
        var versionBytes = new int[64];
        versionBytes[0] = 0xaa;
        versionBytes[1] = 0x03;
        versionBytes[23] = 0x31;
        versionBytes[24] = 0x35;
        versionBytes[25] = 0x30;
        Assert.Equal("1.5.0", TsgProtocol.ParseVersionResponse(versionBytes));
        Assert.Null(TsgProtocol.ParseVersionResponse([0xaa, 0x08]));

        var batteryBytes = new int[64];
        batteryBytes[0] = 0xaa;
        batteryBytes[1] = 0x30;
        batteryBytes[8] = 87;
        batteryBytes[9] = 1;
        Assert.Equal(new BatteryInfo(87, true), TsgProtocol.ParseBatteryResponse(batteryBytes));
        batteryBytes[8] = 101;
        Assert.Null(TsgProtocol.ParseBatteryResponse(batteryBytes));
        Assert.Null(TsgProtocol.ParseBatteryResponse([0xaa, 0x31]));
    }

    // ------------------------------------------------------------------ 宏存储编码

    private static MouseMacro SampleMacro() => TsgTestHelpers.Macro(
        "demo",
        "演示宏",
        TsgTestHelpers.KeyboardStep("a", 4, true, 10, "A down"),
        TsgTestHelpers.KeyboardStep("b", 4, false, 0, "A up"),
        TsgTestHelpers.DelayStep("c", 5),
        TsgTestHelpers.MouseStep("d", 1, true, 0, "左键按下"),
        TsgTestHelpers.MouseStep("e", 1, false, 20, "左键抬起"));

    [Fact]
    public void EncodesTheOfficialDelayFlagsCodeRecordLayoutAndChecksum()
    {
        var sample = SampleMacro();
        var storage = TsgProtocol.SerializeMacroStorage([sample]);
        Assert.Equal(new[] { 68, 0 }, storage[..2]);
        Assert.All(storage[2..64], value => Assert.Equal(0, value));
        Assert.Equal(new[] { 0, 0, 0x80, 0 }, storage[64..68]);
        Assert.Equal(
            new[]
            {
                0x0a, 0x00, 0x42, 0x04,
                0x05, 0x00, 0x02, 0x04,
                0x02, 0x00, 0x43, 0x01,
                0x14, 0x00, 0x83, 0x01,
            },
            storage[68..]);

        var writes = TsgProtocol.BuildMacroWriteCommands([sample]);
        Assert.Equal(3, writes.Count);
        var chunk = storage[..56];
        var body = new List<int> { chunk.Length, 0, 0, 0 };
        body.AddRange(chunk);
        var checksum = body.Aggregate(0, (sum, value) => (sum + value) & 0xff);
        Assert.Equal(0, writes[0].ReportId);
        Assert.Equal(new byte[] { 0x55, 0x0d, 0x00, (byte)checksum }, writes[0].Payload[..4]);
        Assert.Equal(new byte[] { 56, 0, 0, 0 }, writes[0].Payload[4..8]);
        Assert.Equal(chunk.Select(value => (byte)value), writes[0].Payload[8..64]);
        Assert.Equal(new byte[] { 0x38, 0x00 }, writes[1].Payload[5..7]);
        Assert.Equal(
            new byte[] { 0x55, 0x10, 0xa5, 0x22, 0x00, 0x00, 0x00, 0x05 },
            writes[2].Payload[..8]);
        Assert.All(writes, item => Assert.Equal(64, item.Payload.Length));
    }

    [Fact]
    public void RoundTripsMacroActionsAndModifierBitEncoding()
    {
        var sample = SampleMacro();
        var modifier = TsgTestHelpers.Macro(
            "mod",
            "修饰键",
            TsgTestHelpers.KeyboardStep("m1", 224, true, 2, "Ctrl down"),
            TsgTestHelpers.KeyboardStep("m2", 224, false, 2, "Ctrl up"));
        var storage = TsgProtocol.SerializeMacroStorage([sample, modifier]);
        var parsed = TsgProtocol.ParseMacroStorage(
            storage,
            [
                new MouseMacro { Id = "demo", Title = "演示宏", Steps = [] },
                new MouseMacro { Id = "mod", Title = "修饰键", Steps = [] },
            ]);
        Assert.Equal(2, parsed.Count);
        Assert.Equal("演示宏", parsed[0].Title);
        Assert.Equal(
            new (string Kind, int Code, bool Down, int DelayMs)[]
            {
                ("keyboard", 4, true, 0),
                ("delay", 0, false, 10),
                ("keyboard", 4, false, 0),
                ("delay", 0, false, 5),
                ("mouse", 1, true, 0),
                ("mouse", 1, false, 0),
                ("delay", 0, false, 20),
            },
            parsed[0].Steps.Select(step => (step.Kind.ToWireString(), step.Code, step.Down, step.DelayMs)));
        Assert.Equal(
            new (string Kind, int Code, bool Down, int DelayMs)[]
            {
                ("keyboard", 224, true, 0),
                ("keyboard", 224, false, 0),
            },
            parsed[1].Steps.Select(step => (step.Kind.ToWireString(), step.Code, step.Down, step.DelayMs)));
        Assert.Equal(storage, TsgProtocol.SerializeMacroStorage(parsed));
    }

    [Fact]
    public void Builds74ReadCommandsCoveringAll4096Bytes()
    {
        var reads = TsgProtocol.BuildMacroReadCommands();
        Assert.Equal(74, reads.Count);
        Assert.Equal(6, reads[0].ReportId);
        Assert.Equal(new byte[] { 0x0c, 56, 0, 0 }, reads[0].Payload[..4]);
        Assert.Equal(6, reads[73].ReportId);
        Assert.Equal(new byte[] { 0x0c, 8, 0xf8, 0x0f }, reads[73].Payload[..4]);
        Assert.All(reads, item => Assert.Equal(64, item.Payload.Length));
    }

    [Fact]
    public void RejectsUnsupportedMouseKeyboardCodesAndLeadingDelays()
    {
        var mouseError = Assert.Throws<Tsg809Exception>(() => TsgProtocol.SerializeMacroStorage(
        [
            TsgTestHelpers.Macro("bad-mouse", "错误鼠标", new MacroStep
            {
                Id = "x",
                Kind = MacroStepKind.Mouse,
                Code = 3,
                Down = true,
                DelayMs = 0,
                Label = "bad",
            }),
        ]));
        Assert.Contains("鼠标宏动作码", mouseError.Message);

        var keyError = Assert.Throws<Tsg809Exception>(() => TsgProtocol.SerializeMacroStorage(
        [
            TsgTestHelpers.Macro("bad-key", "错误键盘", new MacroStep
            {
                Id = "x",
                Kind = MacroStepKind.Keyboard,
                Code = 232,
                Down = true,
                DelayMs = 0,
                Label = "bad",
            }),
        ]));
        Assert.Contains("修饰键", keyError.Message);

        var delayError = Assert.Throws<Tsg809Exception>(() => TsgProtocol.SerializeMacroStorage(
        [
            TsgTestHelpers.Macro("bad-delay", "错误延时", new MacroStep
            {
                Id = "x",
                Kind = MacroStepKind.Delay,
                Code = 0,
                Down = false,
                DelayMs = 10,
                Label = "bad",
            }),
        ]));
        Assert.Contains("延时步骤之前", delayError.Message);
    }

    [Fact]
    public void ExposesCommonActionGroupsForTheUi()
    {
        Assert.Contains(TsgActions.All, action => action.Id == "mouse.left");
        Assert.Contains(TsgActions.All, action => action.Group == "多媒体");
        Assert.Contains(
            TsgActions.All,
            action => action.Id == "key.a" && action.Type == 16 && action.Code2 == 4);
    }
}
