using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace DotPadBridge.DevTools;

/// <summary>
/// Reads the installed PowerPoint (MSPPT.OLB) and Office (MSO.DLL) type libraries and
/// prints the EApplication event DISPIDs and enum values the bridge relies on, so
/// constants are taken from the installed product rather than from memory.
/// </summary>
internal static class TypeLibDump
{
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern ITypeLib LoadTypeLibEx(string file, int regKind);

    private static readonly string[] s_enums =
    [
        "PpPlaceholderType", "PpSlideShowState", "PpSlideShowRangeType", "PpSlideShowType",
        "PpSlideShowAdvanceMode", "PpBulletType", "PpParagraphAlignment", "PpViewType",
        "MsoAnimTriggerType", "MsoAnimAfterEffect", "MsoAnimEffectRestart", "MsoAnimateByLevel",
        "MsoShapeType", "MsoTriState", "MsoBulletType", "MsoParagraphAlignment", "MsoNumberedBulletStyle",
        "PpNumberedBulletStyle", "MsoAnimType", "PpWindowState", "MsoAnimTextUnitEffect",
        "MsoAnimEffect", "MsoAnimProperty", "PpSlideLayout",
    ];

    public static int Run(string[] args)
    {
        var output = new StringBuilder();
        string[] libraries =
        [
            @"C:\Program Files\Microsoft Office\root\Office16\MSPPT.OLB",
            File.Exists(@"C:\Program Files\Common Files\Microsoft Shared\OFFICE16\MSO.DLL")
                ? @"C:\Program Files\Common Files\Microsoft Shared\OFFICE16\MSO.DLL"
                : @"C:\Program Files\Microsoft Office\root\vfs\ProgramFilesCommonX64\Microsoft Shared\Office16\MSO.DLL",
        ];
        foreach (string path in libraries)
        {
            if (!File.Exists(path))
            {
                output.AppendLine($"# missing {path}");
                continue;
            }

            ITypeLib lib = LoadTypeLibEx(path, 2 /* REGKIND_NONE */);
            lib.GetDocumentation(-1, out string libName, out _, out _, out _);
            output.AppendLine($"# {libName} ({path})");
            int count = lib.GetTypeInfoCount();
            for (int i = 0; i < count; i++)
            {
                lib.GetDocumentation(i, out string name, out _, out _, out _);
                lib.GetTypeInfo(i, out ITypeInfo info);
                if (name == "EApplication")
                {
                    DumpDispatch(info, name, output);
                }
                else if (s_enums.Contains(name))
                {
                    DumpEnum(info, name, output);
                }
                else if (name == "Application")
                {
                    DumpCoClass(info, name, output);
                }
            }
        }

        string text = output.ToString();
        Console.Write(text);
        if (args.Length > 0)
        {
            File.WriteAllText(args[0], text, new UTF8Encoding(false));
            Console.WriteLine($"Written to {args[0]}");
        }

        return 0;
    }

    private static void DumpCoClass(ITypeInfo info, string name, StringBuilder output)
    {
        info.GetTypeAttr(out nint attrPtr);
        var attr = Marshal.PtrToStructure<TYPEATTR>(attrPtr);
        try
        {
            if (attr.typekind != TYPEKIND.TKIND_COCLASS)
            {
                return;
            }

            output.AppendLine($"## coclass {name} {{{attr.guid}}}");
            for (int i = 0; i < attr.cImplTypes; i++)
            {
                info.GetRefTypeOfImplType(i, out int href);
                info.GetRefTypeInfo(href, out ITypeInfo impl);
                impl.GetDocumentation(-1, out string implName, out _, out _, out _);
                info.GetImplTypeFlags(i, out IMPLTYPEFLAGS flags);
                impl.GetTypeAttr(out nint implAttrPtr);
                var implAttr = Marshal.PtrToStructure<TYPEATTR>(implAttrPtr);
                impl.ReleaseTypeAttr(implAttrPtr);
                output.AppendLine($"  implements {implName} {{{implAttr.guid}}} flags={flags}");
            }
        }
        finally
        {
            info.ReleaseTypeAttr(attrPtr);
        }
    }

    private static void DumpDispatch(ITypeInfo info, string name, StringBuilder output)
    {
        info.GetTypeAttr(out nint attrPtr);
        var attr = Marshal.PtrToStructure<TYPEATTR>(attrPtr);
        output.AppendLine($"## dispinterface {name} {{{attr.guid}}} functions={attr.cFuncs}");
        for (int f = 0; f < attr.cFuncs; f++)
        {
            info.GetFuncDesc(f, out nint descPtr);
            var desc = Marshal.PtrToStructure<FUNCDESC>(descPtr);
            var names = new string[desc.cParams + 1];
            info.GetNames(desc.memid, names, names.Length, out int got);
            var parameters = new List<string>();
            for (int p = 0; p < desc.cParams; p++)
            {
                var elem = Marshal.PtrToStructure<ELEMDESC>(desc.lprgelemdescParam + p * Marshal.SizeOf<ELEMDESC>());
                string pname = p + 1 < got ? names[p + 1] : $"p{p}";
                parameters.Add($"{VarType(elem.tdesc, info)} {pname}");
            }

            output.AppendLine($"  [DispId({desc.memid})] {names[0]}({string.Join(", ", parameters)})");
            info.ReleaseFuncDesc(descPtr);
        }

        info.ReleaseTypeAttr(attrPtr);
    }

    private static string VarType(TYPEDESC desc, ITypeInfo context)
    {
        var vt = (VarEnum)desc.vt;
        if (vt == VarEnum.VT_PTR)
        {
            var inner = Marshal.PtrToStructure<TYPEDESC>(desc.lpValue);
            return VarType(inner, context) + "*";
        }

        if (vt == VarEnum.VT_USERDEFINED)
        {
            context.GetRefTypeInfo((int)desc.lpValue, out ITypeInfo refInfo);
            refInfo.GetDocumentation(-1, out string refName, out _, out _, out _);
            return refName;
        }

        return vt.ToString();
    }

    private static void DumpEnum(ITypeInfo info, string name, StringBuilder output)
    {
        info.GetTypeAttr(out nint attrPtr);
        var attr = Marshal.PtrToStructure<TYPEATTR>(attrPtr);
        if (attr.typekind != TYPEKIND.TKIND_ENUM)
        {
            info.ReleaseTypeAttr(attrPtr);
            return;
        }

        output.AppendLine($"## enum {name}");
        for (int v = 0; v < attr.cVars; v++)
        {
            info.GetVarDesc(v, out nint varPtr);
            var desc = Marshal.PtrToStructure<VARDESC>(varPtr);
            var names = new string[1];
            info.GetNames(desc.memid, names, 1, out _);
            object? value = Marshal.GetObjectForNativeVariant(desc.desc.lpvarValue);
            output.AppendLine($"  {names[0]} = {value}");
            info.ReleaseVarDesc(varPtr);
        }

        info.ReleaseTypeAttr(attrPtr);
    }
}
