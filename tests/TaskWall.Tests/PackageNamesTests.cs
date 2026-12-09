using TaskWall;
using Xunit;

namespace TaskWall.Tests;

public class PackageNamesTests
{
    const string Claude = @"C:\Program Files\WindowsApps\Claude_0.9.3.0_x64__pzs8sxrjxfjjc\app\Claude.exe";

    [Fact]
    public void AStoreProgramsFileIsSplitIntoItsPackageAndThePathInsideIt()
    {
        Assert.True(PackageNames.IsPackaged(Claude));
        Assert.Equal(("Claude_0.9.3.0_x64__pzs8sxrjxfjjc", @"app\Claude.exe"), PackageNames.Split(Claude));
        Assert.Equal(("OpenAI.ChatGPT-Desktop_1.2025.1.0_x64__2p2nqsd0c76g0", "ChatGPT.exe"),
            PackageNames.Split("c:/program files/windowsapps/OpenAI.ChatGPT-Desktop_1.2025.1.0_x64__2p2nqsd0c76g0/ChatGPT.exe"));
    }

    [Fact]
    public void AnOrdinaryProgramIsNoPackage()
    {
        Assert.False(PackageNames.IsPackaged(@"C:\Program Files\Mozilla Firefox\firefox.exe"));
        Assert.Null(PackageNames.Split(@"C:\Program Files\Mozilla Firefox\firefox.exe"));
        Assert.Null(PackageNames.Split(null));
        Assert.Null(PackageNames.Split(@"C:\Program Files\WindowsApps\"));
    }

    [Fact]
    public void TheFamilyIsTheNameAndThePublisherWithoutTheVersion()
    {
        Assert.Equal("Claude_pzs8sxrjxfjjc", PackageNames.Family("Claude_0.9.3.0_x64__pzs8sxrjxfjjc"));
        Assert.Equal("Claude_pzs8sxrjxfjjc", PackageNames.Family("Claude_1.0.0.0_x64__pzs8sxrjxfjjc"));
        Assert.Equal("Microsoft.WindowsTerminal_8wekyb3d8bbwe", PackageNames.Family("Microsoft.WindowsTerminal_1.21.3231.0_x64__8wekyb3d8bbwe"));
        Assert.Null(PackageNames.Family("Firefox"));
    }

    [Fact]
    public void OnlyAPackagesAppIdCanBeStartedFromTheAppsFolder()
    {
        Assert.True(PackageNames.IsPackageAppId("Claude_pzs8sxrjxfjjc!Claude"));
        Assert.False(PackageNames.IsPackageAppId("com.squirrel.AnthropicClaude.claude"));
        Assert.False(PackageNames.IsPackageAppId(null));
    }
}
