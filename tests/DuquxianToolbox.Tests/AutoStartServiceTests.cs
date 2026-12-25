using System.IO;
using DuquxianToolbox.App.Services;

namespace DuquxianToolbox.Tests;

public class AutoStartServiceTests
{
    [Fact]
    public void BuildCommand_QuotesTheFullExecutablePath()
    {
        Assert.Equal("\"C:\\Tools\\DuquxianToolbox.exe\"", AutoStartService.BuildCommand("C:\\Tools\\DuquxianToolbox.exe"));
    }

    [Theory]
    [InlineData("\"C:\\Tools\\DuquxianToolbox.exe\"", "C:\\Tools\\DuquxianToolbox.exe", true)]
    [InlineData("C:\\Tools\\DuquxianToolbox.exe", "C:\\Tools\\DuquxianToolbox.exe", true)]
    [InlineData("\"c:\\tools\\duquxianTOOLBOX.exe\"", "C:\\Tools\\DuquxianToolbox.exe", true)]
    [InlineData("\"D:\\Moved\\DuquxianToolbox.exe\"", "C:\\Tools\\DuquxianToolbox.exe", false)]
    [InlineData("", "C:\\Tools\\DuquxianToolbox.exe", false)]
    [InlineData("\"C:\\Tools\\DuquxianToolbox.exe\"", "", false)]
    public void MatchesExecutable_ComparesPathIgnoringQuotesAndCase(string registered, string current, bool expected)
    {
        Assert.Equal(expected, AutoStartService.MatchesExecutable(registered, current));
    }

    [Fact]
    public void MatchesExecutable_TreatsRelativeRegisteredPathAsDifferentFromCurrentFile()
    {
        string current = Path.Combine(Path.GetTempPath(), "DuquxianToolbox.exe");

        Assert.False(AutoStartService.MatchesExecutable("DuquxianToolbox.exe", current));
    }
}
