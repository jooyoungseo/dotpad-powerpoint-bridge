using System.Runtime.InteropServices;

namespace DotPadBridge.Windows.PowerPoint;

/// <summary>COM helpers for an out-of-process Office automation client.</summary>
public static class ComInterop
{
    public const int RpcCallRejected = unchecked((int)0x80010001);
    public const int RpcServerCallRetryLater = unchecked((int)0x8001010A);
    public const int RpcDisconnected = unchecked((int)0x80010108);
    public const int RpcServerUnavailable = unchecked((int)0x800706BA);
    public const int RpcCallFailed = unchecked((int)0x800706BE);
    public const int MkUnavailable = unchecked((int)0x800401E3);

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int CLSIDFromProgID(string progId, out Guid clsid);

    [DllImport("oleaut32.dll")]
    private static extern int GetActiveObject(ref Guid clsid, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? unknown);

    /// <summary>
    /// The running PowerPoint from the Running Object Table, or null. Never starts PowerPoint
    /// (Activator.CreateInstance would launch it). ROT lookups fail across integrity levels,
    /// e.g. when PowerPoint runs as administrator and the bridge does not.
    /// </summary>
    public static object? TryGetRunningPowerPoint()
    {
        if (CLSIDFromProgID("PowerPoint.Application", out Guid clsid) != 0)
        {
            return null;
        }

        int hr = GetActiveObject(ref clsid, 0, out object? app);
        return hr == 0 ? app : null;
    }

    public static bool IsPowerPointInstalled() => CLSIDFromProgID("PowerPoint.Application", out _) == 0;

    public static bool IsBusy(Exception ex) => ex is COMException c && (c.HResult == RpcCallRejected || c.HResult == RpcServerCallRetryLater);

    public static bool IsGone(Exception ex) => ex is COMException c && (c.HResult == RpcDisconnected || c.HResult == RpcServerUnavailable || c.HResult == RpcCallFailed)
                                             || ex is InvalidComObjectException;

    public static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.ReleaseComObject(comObject);
            }
            catch
            {
                // ignore
            }
        }
    }

    public static void FinalRelease(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.FinalReleaseComObject(comObject);
            }
            catch
            {
                // ignore
            }
        }
    }

    /// <summary>MsoTriState: msoTrue = -1, msoCTrue = 1 (verified in MSO.DLL type library).</summary>
    public static bool IsTrue(object? triState)
    {
        try
        {
            int value = Convert.ToInt32(triState, System.Globalization.CultureInfo.InvariantCulture);
            return value == -1 || value == 1;
        }
        catch
        {
            return false;
        }
    }
}

[ComImport]
[Guid("00000016-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleMessageFilter
{
    [PreserveSig]
    int HandleInComingCall(int dwCallType, nint hTaskCaller, int dwTickCount, nint lpInterfaceInfo);

    [PreserveSig]
    int RetryRejectedCall(nint hTaskCallee, int dwTickCount, int dwRejectType);

    [PreserveSig]
    int MessagePending(nint hTaskCallee, int dwTickCount, int dwPendingType);
}

/// <summary>
/// OLE message filter for the PowerPoint STA. When PowerPoint is busy (modal dialog, slide
/// show transition) calls are retried every 100 ms for a bounded time, then fail with
/// RPC_E_CALL_REJECTED so the bridge can report it instead of hanging.
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class BoundedRetryMessageFilter : IOleMessageFilter
{
    private const int ServerCallIsHandled = 0;
    private const int ServerCallRetryLater = 2;
    private const int PendingMsgWaitDefProcess = 2;

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter? newFilter, out IOleMessageFilter? oldFilter);

    public int RetryWindowMs { get; init; } = 3000;

    public int RejectedCalls;

    public static BoundedRetryMessageFilter Register()
    {
        var filter = new BoundedRetryMessageFilter();
        CoRegisterMessageFilter(filter, out _);
        return filter;
    }

    public static void Revoke() => CoRegisterMessageFilter(null, out _);

    public int HandleInComingCall(int dwCallType, nint hTaskCaller, int dwTickCount, nint lpInterfaceInfo) => ServerCallIsHandled;

    public int RetryRejectedCall(nint hTaskCallee, int dwTickCount, int dwRejectType)
    {
        if (dwRejectType == ServerCallRetryLater && dwTickCount < RetryWindowMs)
        {
            return 100;
        }

        Interlocked.Increment(ref RejectedCalls);
        return -1;
    }

    public int MessagePending(nint hTaskCallee, int dwTickCount, int dwPendingType) => PendingMsgWaitDefProcess;
}
