using System.Runtime.InteropServices;
using DotPadBridge.Windows.PowerPoint;

namespace DotPadBridge.DevTools;

/// <summary>Checks that the managed EApplication sink answers QueryInterface and IDispatch::Invoke.</summary>
internal static unsafe class SinkDiagnostics
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DispParams
    {
        public nint Args;
        public nint NamedArgs;
        public int ArgCount;
        public int NamedArgCount;
    }

    public static int Run()
    {
        int received = 0;
        var sink = new EApplicationSink(e => { received++; Console.WriteLine($"  handler ran: {e}"); });
        nint unknown = Marshal.GetIUnknownForObject(sink);
        Guid iid = new("914934C2-5A91-11CF-8700-00AA0060263B");
        int hr = Marshal.QueryInterface(unknown, in iid, out nint eapp);
        Console.WriteLine($"QI(EApplication) hr=0x{hr:X8} ptr={eapp}");
        Guid dispIid = new("00020400-0000-0000-C000-000000000046");
        hr = Marshal.QueryInterface(unknown, in dispIid, out nint disp);
        Console.WriteLine($"QI(IDispatch) hr=0x{hr:X8} same={disp == eapp}");
        if (eapp != 0)
        {
            // IDispatch vtable: QI, AddRef, Release, GetTypeInfoCount, GetTypeInfo, GetIDsOfNames, Invoke
            var vtable = *(nint**)eapp;
            var invoke = (delegate* unmanaged[Stdcall]<nint, int, Guid*, int, ushort, DispParams*, nint, nint, uint*, int>)vtable[6];
            // One VT_DISPATCH (null) argument, as SlideShowNextSlide(Wn).
            nint variant = Marshal.AllocHGlobal(24);
            new Span<byte>((void*)variant, 24).Clear();
            *(ushort*)variant = 9; // VT_DISPATCH
            var parameters = new DispParams { Args = variant, ArgCount = 1 };
            Guid empty = Guid.Empty;
            uint argErr = 0;
            hr = invoke(eapp, 2013, &empty, 0, 1 /* DISPATCH_METHOD */, &parameters, 0, 0, &argErr);
            Console.WriteLine($"Invoke(2013 SlideShowNextSlide) hr=0x{hr:X8} handlerCalls={received} argErr={argErr}");
            Marshal.FreeHGlobal(variant);
            Marshal.Release(eapp);
        }

        if (disp != 0)
        {
            Marshal.Release(disp);
        }

        Marshal.Release(unknown);
        return received > 0 ? 0 : 1;
    }
}
