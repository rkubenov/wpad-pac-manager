using System.Reflection;
using WpadManager.Core;

[assembly: AssemblyTitle("WPAD / PAC File Manager")]
[assembly: AssemblyProduct("WPAD / PAC File Manager")]
[assembly: AssemblyCopyright("Copyright (c) 2026 rkubenov. MIT License.")]
[assembly: AssemblyVersion(AppVersion.Number + ".0")]
[assembly: AssemblyFileVersion(AppVersion.Number + ".0")]
[assembly: AssemblyInformationalVersion(AppVersion.Number)]

namespace WpadManager.Core
{
    // The one place where the version is set. It is shown in the window title, by --version
    // and in the file's properties in Explorer.
    public static class AppVersion
    {
        public const string Number = "1.2.0";
    }
}
