using KeylessHarness;
using Xunit;

namespace KeylessHarness.Tests;

public class ChildProcPathTests
{
    [Fact]
    public void AddLocalDotnetToPath_prepends_existing_directory_only_once()
    {
        var root = Directory.CreateTempSubdirectory("keyless-path-");
        try
        {
            var sdk = Path.Combine(root.FullName, "dotnet-keyless");
            Directory.CreateDirectory(sdk);
            var other = Path.Combine(root.FullName, "other");
            var path = string.Join(Path.PathSeparator, other, sdk);

            Assert.Equal(path, ChildProc.AddLocalDotnetToPath(path, sdk));

            var withoutSdk = other;
            Assert.Equal(sdk + Path.PathSeparator + withoutSdk, ChildProc.AddLocalDotnetToPath(withoutSdk, sdk));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void AddLocalDotnetToPath_leaves_missing_sdk_and_empty_sdk_path_unchanged()
    {
        var path = "existing-entry";
        Assert.Equal(path, ChildProc.AddLocalDotnetToPath(path, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
        Assert.Equal(path, ChildProc.AddLocalDotnetToPath(path, ""));
    }

    [Fact]
    public void AddLocalDotnetToPath_uses_windows_case_insensitive_matching()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("keyless-path-");
        try
        {
            var sdk = Path.Combine(root.FullName, "dotnet-keyless");
            Directory.CreateDirectory(sdk);
            var path = sdk.ToUpperInvariant() + Path.PathSeparator + "other";
            Assert.Equal(path, ChildProc.AddLocalDotnetToPath(path, sdk));
        }
        finally { root.Delete(true); }
    }
}
