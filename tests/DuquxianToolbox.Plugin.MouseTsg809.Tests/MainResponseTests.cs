using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/main-response.test.ts。</summary>
public class MainResponseTests
{
    [Fact]
    public void AcceptsAaPrefixedResponseFramesWithOrWithoutAWindowsReportId()
    {
        int[] frame = [0xaa, 0x0e, 0x01, 0x02];
        Assert.Equal(frame, TsgResponse.NormalizeResponseFrame(frame));
        Assert.Equal(frame, TsgResponse.NormalizeResponseFrame([0x00, .. frame]));
        Assert.Equal(frame, TsgResponse.NormalizeResponseFrame([0x05, .. frame]));
    }

    [Fact]
    public void DoesNotHideAMalformedFrameThatLacksTheAaHeader()
    {
        Assert.Equal(new[] { 0x00, 0x55, 0x01 }, TsgResponse.NormalizeResponseFrame([0x00, 0x55, 0x01]));
    }

    [Fact]
    public void MatchesWriteAcknowledgementsByCommandByte()
    {
        Assert.True(TsgResponse.IsCommandResponse([0xaa, 0x0f, 0x00], 0x0f));
        Assert.True(TsgResponse.IsCommandResponse([0x00, 0xaa, 0x09, 0x00], 0x09));
        Assert.False(TsgResponse.IsCommandResponse([0xaa, 0x0e, 0x00], 0x0f));
        Assert.False(TsgResponse.IsCommandResponse([0x00, 0x55, 0x0f], 0x0f));
    }

    [Fact]
    public void StripsAWindowsReportIdAndTheFixed8ByteMacroHeader()
    {
        var data = Enumerable.Range(1, 56).ToArray();
        int[] withoutReportId = [1, 2, 3, 0x0c, 56, 0, 0, 0, .. data];
        int[] withReportId = [0x06, .. withoutReportId];

        Assert.Equal(data, TsgResponse.ExtractMacroChunk(withoutReportId, 56)!);
        Assert.Equal(data, TsgResponse.ExtractMacroChunk(withReportId, 56)!);
    }

    [Fact]
    public void RejectsShortMacroResponses()
    {
        int[] shortFrame = [0x06, .. new int[20]];
        Assert.Null(TsgResponse.ExtractMacroChunk(shortFrame, 56));
    }

    [Fact]
    public void PutsTheReportIdFirstWhenEncodingACommand()
    {
        Assert.Equal(
            new byte[] { 6, 0x0c, 0x38 },
            TsgResponse.EncodeReportBytes(new EncodedCommand(6, [0x0c, 0x38], "macro read")));
    }
}
