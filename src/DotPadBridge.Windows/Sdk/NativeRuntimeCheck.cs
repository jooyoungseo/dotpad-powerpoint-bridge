using System.Runtime.InteropServices;
using DotPadBridge.Core.Localization;

namespace DotPadBridge.Windows.Sdk;

/// <summary>
/// Explains native load failures. DotPadSDK-3.0.2.dll and MeCab.dll import the
/// Microsoft Visual C++ 2015–2022 runtime (MSVCP140, VCRUNTIME140, VCRUNTIME140_1),
/// which is not part of .NET and is not bundled by this portable package.
/// </summary>
public static class NativeRuntimeCheck
{
    public const string VcRedistUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    private static readonly string[] s_vcRuntime = ["msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll"];

    /// <summary>Returns the names of Visual C++ runtime DLLs that cannot be loaded.</summary>
    public static IReadOnlyList<string> MissingVisualCppRuntime()
    {
        var missing = new List<string>();
        foreach (string name in s_vcRuntime)
        {
            if (NativeLibrary.TryLoad(name, out nint handle))
            {
                NativeLibrary.Free(handle);
            }
            else
            {
                missing.Add(name);
            }
        }

        return missing;
    }

    public static UiMessage DescribeLoadFailure(string library, Exception ex)
    {
        if (ex is BadImageFormatException)
        {
            return new UiMessage(TextId.NativeWrongArchitecture, library);
        }

        IReadOnlyList<string> missing = MissingVisualCppRuntime();
        if (missing.Count > 0)
        {
            return new UiMessage(TextId.NativeVcRuntimeMissing, library, string.Join(", ", missing), VcRedistUrl);
        }

        return new UiMessage(TextId.NativeLoadFailed, library, UiMessage.FromException(ex));
    }
}
