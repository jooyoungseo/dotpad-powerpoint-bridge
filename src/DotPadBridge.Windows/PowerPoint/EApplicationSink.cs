using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace DotPadBridge.Windows.PowerPoint;

/// <summary>
/// PowerPoint's EApplication event dispinterface. IID and DISPIDs were read from the
/// installed MSPPT.OLB (docs/reference/powerpoint-typelib.txt); no interop assembly is used.
/// </summary>
[ComImport]
[Guid("914934C2-5A91-11CF-8700-00AA0060263B")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
internal interface EApplication
{
    [DispId(2001)] void WindowSelectionChange([MarshalAs(UnmanagedType.IDispatch)] object sel);
    [DispId(2002)] void WindowBeforeRightClick([MarshalAs(UnmanagedType.IDispatch)] object sel, ref bool cancel);
    [DispId(2003)] void WindowBeforeDoubleClick([MarshalAs(UnmanagedType.IDispatch)] object sel, ref bool cancel);
    [DispId(2004)] void PresentationClose([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2005)] void PresentationSave([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2006)] void PresentationOpen([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2007)] void NewPresentation([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2008)] void PresentationNewSlide([MarshalAs(UnmanagedType.IDispatch)] object sld);
    [DispId(2009)] void WindowActivate([MarshalAs(UnmanagedType.IDispatch)] object pres, [MarshalAs(UnmanagedType.IDispatch)] object wn);
    [DispId(2010)] void WindowDeactivate([MarshalAs(UnmanagedType.IDispatch)] object pres, [MarshalAs(UnmanagedType.IDispatch)] object wn);
    [DispId(2011)] void SlideShowBegin([MarshalAs(UnmanagedType.IDispatch)] object wn);
    [DispId(2012)] void SlideShowNextBuild([MarshalAs(UnmanagedType.IDispatch)] object wn);
    [DispId(2013)] void SlideShowNextSlide([MarshalAs(UnmanagedType.IDispatch)] object wn);
    [DispId(2014)] void SlideShowEnd([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2015)] void PresentationPrint([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2016)] void SlideSelectionChanged([MarshalAs(UnmanagedType.IDispatch)] object sldRange);
    [DispId(2017)] void ColorSchemeChanged([MarshalAs(UnmanagedType.IDispatch)] object sldRange);
    [DispId(2018)] void PresentationBeforeSave([MarshalAs(UnmanagedType.IDispatch)] object pres, ref bool cancel);
    [DispId(2019)] void SlideShowNextClick([MarshalAs(UnmanagedType.IDispatch)] object wn, [MarshalAs(UnmanagedType.IDispatch)] object nEffect);
    [DispId(2020)] void AfterNewPresentation([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2021)] void AfterPresentationOpen([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2022)] void PresentationSync([MarshalAs(UnmanagedType.IDispatch)] object pres, int syncEventType);
    [DispId(2023)] void SlideShowOnNext([MarshalAs(UnmanagedType.IDispatch)] object wn);
    [DispId(2024)] void SlideShowOnPrevious([MarshalAs(UnmanagedType.IDispatch)] object wn);
    [DispId(2025)] void PresentationBeforeClose([MarshalAs(UnmanagedType.IDispatch)] object pres, ref bool cancel);
    [DispId(2026)] void ProtectedViewWindowOpen([MarshalAs(UnmanagedType.IDispatch)] object protViewWindow);
    [DispId(2027)] void ProtectedViewWindowBeforeEdit([MarshalAs(UnmanagedType.IDispatch)] object protViewWindow, ref bool cancel);
    [DispId(2028)] void ProtectedViewWindowBeforeClose([MarshalAs(UnmanagedType.IDispatch)] object protViewWindow, int reason, ref bool cancel);
    [DispId(2029)] void ProtectedViewWindowActivate([MarshalAs(UnmanagedType.IDispatch)] object protViewWindow);
    [DispId(2030)] void ProtectedViewWindowDeactivate([MarshalAs(UnmanagedType.IDispatch)] object protViewWindow);
    [DispId(2031)] void PresentationCloseFinal([MarshalAs(UnmanagedType.IDispatch)] object pres);
    [DispId(2032)] void AfterDragDropOnSlide([MarshalAs(UnmanagedType.IDispatch)] object sld, float x, float y);
    [DispId(2033)] void AfterShapeSizeChange([MarshalAs(UnmanagedType.IDispatch)] object shp);
}

public enum PowerPointEvent
{
    WindowSelectionChange,
    PresentationClose,
    PresentationOpen,
    NewPresentation,
    WindowActivate,
    SlideShowBegin,
    SlideShowNextBuild,
    SlideShowNextSlide,
    SlideShowEnd,
    SlideSelectionChanged,
    SlideShowNextClick,
    SlideShowOnNext,
    SlideShowOnPrevious,
    PresentationCloseFinal,
    ContentChanged,
}

/// <summary>
/// Event sink. Each event only records its name and releases the arguments' RCWs at once;
/// the adapter reads state afterwards (an event does not mean the screen already changed).
/// Exceptions never propagate back into PowerPoint.
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class EApplicationSink : EApplication, ICustomQueryInterface
{
    private static readonly Guid IidIDispatch = new("00020400-0000-0000-C000-000000000046");
    private readonly Action<PowerPointEvent> _onEvent;
    private IConnectionPoint? _point;
    private int _cookie;

    public EApplicationSink(Action<PowerPointEvent> onEvent) => _onEvent = onEvent;

    /// <summary>
    /// PowerPoint queries event sinks for IDispatch. A ClassInterface.None CCW does not expose
    /// IDispatch by itself (QI returned E_NOINTERFACE and no event ever arrived), so IDispatch
    /// is answered with the EApplication dispatch interface: same vtable, DISPIDs as declared.
    /// </summary>
    public CustomQueryInterfaceResult GetInterface(ref Guid iid, out nint ppv)
    {
        if (iid == IidIDispatch)
        {
            ppv = Marshal.GetComInterfaceForObject(this, typeof(EApplication), CustomQueryInterfaceMode.Ignore);
            return CustomQueryInterfaceResult.Handled;
        }

        ppv = 0;
        return CustomQueryInterfaceResult.NotHandled;
    }

    public void Advise(object application)
    {
        var container = (IConnectionPointContainer)application;
        Guid iid = typeof(EApplication).GUID;
        container.FindConnectionPoint(ref iid, out IConnectionPoint? point);
        ArgumentNullException.ThrowIfNull(point);
        point.Advise(this, out _cookie);
        _point = point;
    }

    public void Unadvise()
    {
        try
        {
            _point?.Unadvise(_cookie);
        }
        catch
        {
            // PowerPoint may already be gone.
        }

        ComInterop.Release(_point);
        _point = null;
    }

    private void Raise(PowerPointEvent e, params object?[] args)
    {
        foreach (object? arg in args)
        {
            ComInterop.Release(arg);
        }

        try
        {
            _onEvent(e);
        }
        catch
        {
            // never fail back into PowerPoint
        }
    }

    public void WindowSelectionChange(object sel) => Raise(PowerPointEvent.WindowSelectionChange, sel);
    public void WindowBeforeRightClick(object sel, ref bool cancel) => Raise(PowerPointEvent.ContentChanged, sel);
    public void WindowBeforeDoubleClick(object sel, ref bool cancel) => Raise(PowerPointEvent.ContentChanged, sel);
    public void PresentationClose(object pres) => Raise(PowerPointEvent.PresentationClose, pres);
    public void PresentationSave(object pres) => Raise(PowerPointEvent.ContentChanged, pres);
    public void PresentationOpen(object pres) => Raise(PowerPointEvent.PresentationOpen, pres);
    public void NewPresentation(object pres) => Raise(PowerPointEvent.NewPresentation, pres);
    public void PresentationNewSlide(object sld) => Raise(PowerPointEvent.ContentChanged, sld);
    public void WindowActivate(object pres, object wn) => Raise(PowerPointEvent.WindowActivate, pres, wn);
    public void WindowDeactivate(object pres, object wn) => Raise(PowerPointEvent.ContentChanged, pres, wn);
    public void SlideShowBegin(object wn) => Raise(PowerPointEvent.SlideShowBegin, wn);
    public void SlideShowNextBuild(object wn) => Raise(PowerPointEvent.SlideShowNextBuild, wn);
    public void SlideShowNextSlide(object wn) => Raise(PowerPointEvent.SlideShowNextSlide, wn);
    public void SlideShowEnd(object pres) => Raise(PowerPointEvent.SlideShowEnd, pres);
    public void PresentationPrint(object pres) => Raise(PowerPointEvent.ContentChanged, pres);
    public void SlideSelectionChanged(object sldRange) => Raise(PowerPointEvent.SlideSelectionChanged, sldRange);
    public void ColorSchemeChanged(object sldRange) => Raise(PowerPointEvent.ContentChanged, sldRange);
    public void PresentationBeforeSave(object pres, ref bool cancel) => Raise(PowerPointEvent.ContentChanged, pres);
    public void SlideShowNextClick(object wn, object nEffect) => Raise(PowerPointEvent.SlideShowNextClick, wn, nEffect);
    public void AfterNewPresentation(object pres) => Raise(PowerPointEvent.NewPresentation, pres);
    public void AfterPresentationOpen(object pres) => Raise(PowerPointEvent.PresentationOpen, pres);
    public void PresentationSync(object pres, int syncEventType) => Raise(PowerPointEvent.ContentChanged, pres);
    public void SlideShowOnNext(object wn) => Raise(PowerPointEvent.SlideShowOnNext, wn);
    public void SlideShowOnPrevious(object wn) => Raise(PowerPointEvent.SlideShowOnPrevious, wn);
    public void PresentationBeforeClose(object pres, ref bool cancel) => Raise(PowerPointEvent.PresentationClose, pres);
    public void ProtectedViewWindowOpen(object protViewWindow) => Raise(PowerPointEvent.ContentChanged, protViewWindow);
    public void ProtectedViewWindowBeforeEdit(object protViewWindow, ref bool cancel) => Raise(PowerPointEvent.ContentChanged, protViewWindow);
    public void ProtectedViewWindowBeforeClose(object protViewWindow, int reason, ref bool cancel) => Raise(PowerPointEvent.ContentChanged, protViewWindow);
    public void ProtectedViewWindowActivate(object protViewWindow) => Raise(PowerPointEvent.ContentChanged, protViewWindow);
    public void ProtectedViewWindowDeactivate(object protViewWindow) => Raise(PowerPointEvent.ContentChanged, protViewWindow);
    public void PresentationCloseFinal(object pres) => Raise(PowerPointEvent.PresentationCloseFinal, pres);
    public void AfterDragDropOnSlide(object sld, float x, float y) => Raise(PowerPointEvent.ContentChanged, sld);
    public void AfterShapeSizeChange(object shp) => Raise(PowerPointEvent.ContentChanged, shp);
}
