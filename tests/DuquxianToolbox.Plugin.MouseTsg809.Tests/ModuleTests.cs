using DuquxianToolbox.Core;
using DuquxianToolbox.Plugin.MouseTsg809;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

public class ModuleTests
{
    [Fact]
    public void ExposesTheExpectedModuleMetadata()
    {
        var module = new MouseTsg809Module();

        Assert.IsAssignableFrom<IToolModule>(module);
        Assert.Equal("mouse-tsg809", module.Id);
        Assert.Equal("TSG809鼠标驱动", module.Title);
        Assert.Equal("\uE962", module.Glyph);
        Assert.Equal(10, module.Order);
    }
}
