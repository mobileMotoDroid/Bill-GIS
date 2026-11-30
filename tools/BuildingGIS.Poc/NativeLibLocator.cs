static class NativeLibLocator
{
    // Locate the directory containing <library>.dll for a NuGet runtime-asset package.
    // Checks: app output runtimes/<rid>/native, NuGet global cache, then legacy layouts.
    public static string? FindPackageNativeDir(string packageName, string library = "mod_spatialite")
    {
        var rid = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)
            ? (Environment.Is64BitProcess ? "win-x64" : "win-x86")
            : "any";
        var fileName = library + ".dll";

        var candidates = new List<string>();
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", fileName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, fileName));

        var cacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".nuget", "packages", packageName);
        if (Directory.Exists(cacheRoot))
        {
            foreach (var ver in Directory.GetDirectories(cacheRoot))
            {
                candidates.Add(Path.Combine(ver, "runtimes", rid, "native", fileName));
                candidates.Add(Path.Combine(ver, "native", fileName));
                candidates.Add(Path.Combine(ver, "build", "native", "bin", fileName));
            }
        }

        foreach (var c in candidates)
        {
            if (File.Exists(c)) return Path.GetDirectoryName(c);
        }
        return null;
    }
}
