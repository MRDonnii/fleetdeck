using System.Security.Cryptography;
using System.Text;
using Fleetdeck.Server.Services;
using Fleetdeck.Shared;
using Xunit;

namespace Fleetdeck.Tests;

public class DesktopDistributionTests
{
    private static string Repo(string rel) => File.ReadAllText(Path.Combine(MacPackTests.RepoRoot, rel));

    [Theory]
    [InlineData(null, null, "Fleetdeck.Desktop.exe", "Fleetdeck.Desktop.exe")]
    [InlineData("windows", null, "Fleetdeck.Desktop.exe", "Fleetdeck.Desktop.exe")]
    [InlineData("linux", "x64", "fleetdeck-desktop", "fleetdeck-desktop")]
    [InlineData("linux", "arm64", "fleetdeck-desktop-arm64", "fleetdeck-desktop")]
    [InlineData("linux", "aarch64", "fleetdeck-desktop-arm64", "fleetdeck-desktop")]
    [InlineData("linux", "arm", null, null)]
    [InlineData("mac", "arm64", null, null)]
    public void DesktopFileResolvesPerPlatformAndArch(string? platform, string? arch, string? file, string? download)
    {
        Assert.Equal((file, download), AgentBinary.DesktopFile(platform, arch));
    }

    [Fact]
    public void DesktopVersionAndPathReadFromAgentDir()
    {
        var dir = Directory.CreateTempSubdirectory("fd-desktop-bin-").FullName;
        try
        {
            var winPath = Path.Combine(dir, "Fleetdeck.Desktop.exe");
            var linPath = Path.Combine(dir, "fleetdeck-desktop");
            var winBytes = Encoding.UTF8.GetBytes("fake-win-desktop-3.48.0");
            var linBytes = Encoding.UTF8.GetBytes("fake-lin-desktop-3.48.0");
            File.WriteAllBytes(winPath, winBytes);
            File.WriteAllBytes(linPath, linBytes);

            var bin = new AgentBinary(new Paths(dir, dir, dir));
            Assert.Equal(winPath, bin.DesktopPathFor(Platforms.Windows, null));
            Assert.Equal(linPath, bin.DesktopPathFor(Platforms.Linux, "x64"));
            Assert.Null(bin.DesktopPathFor(Platforms.Linux, "arm64"));

            var expectedWin = Convert.ToHexStringLower(SHA256.HashData(winBytes))[..12];
            var expectedLin = Convert.ToHexStringLower(SHA256.HashData(linBytes))[..12];
            Assert.Equal(expectedWin, bin.DesktopVersionFor(Platforms.Windows, null));
            Assert.Equal(expectedLin, bin.DesktopVersionFor(Platforms.Linux, "x64"));
            Assert.Equal("", bin.DesktopVersionFor(Platforms.Linux, "arm64"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void DockerfilePackagesAvaloniaDesktopAsStandardMacExecutableName()
    {
        var df = Repo("Dockerfile");
        // MacAppUpdate.InstallScript og MacInstall.MenuBarAgentPlist forventer Contents/MacOS/Fleetdeck
        Assert.Contains("/out/macpack-arm64/Fleetdeck", df);
        Assert.Contains("/out/macpack-x64/Fleetdeck", df);
        Assert.DoesNotContain("--executable \"$OSX_ARM64_EXE\"", df);
    }

    [Fact]
    public void MacAppSyncRemovesLegacySwiftMenuWhenBundleHasNoNativeMenu()
    {
        var sync = Repo("src/Fleetdeck.Agent.Unix/MacAppSync.cs");
        Assert.Contains("var removeAll = !File.Exists(bundled);", sync);
        Assert.Contains("Directory.Delete(MacPaths.NativeMenuApp, true);", sync);
    }

    [Fact]
    public void WindowsTrayBridgeStartsDesktopWithTrayFlagAndAutoSyncs()
    {
        var bridge = Repo("src/Fleetdeck.Agent.Windows/TrayBridge.cs");
        Assert.Contains("{DesktopExePath}\\\" --tray", bridge);
        var worker = Repo("src/Fleetdeck.Agent.Windows/AgentWorker.cs");
        Assert.Contains("DesktopSync.Tick", worker);
        var unix = Repo("src/Fleetdeck.Agent.Unix/Program.cs");
        Assert.Contains("LinuxDesktopSync.Tick", unix);
        var endpoints = Repo("src/Fleetdeck.Server/Endpoints/AgentEndpoints.cs");
        Assert.Contains("kind == \"desktop\"", endpoints);
    }
}
