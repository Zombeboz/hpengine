// The version this build reports: launcher/VERSION, the release tag without "v", which HPEngine.csproj writes into the
// assembly (and into a phone's CFBundleShortVersionString / versionName). Nothing else holds a version number.
using System.Reflection;

namespace HPEngine.Packaging
{
    public static class AppVersion
    {
        // Without the "+<commit>" the SDK appends.
        public static string Current { get; } =
            typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";
    }
}
