namespace DotPadBridge.Core.Engine;

/// <summary>Short device messages, written in the language of the selected braille table.</summary>
public enum DeviceMessage
{
    NoPowerPoint,
    SelectPresentation,
    TargetClosed,
    ShowEnded,
    NextUnknown,
    AnimationsNotTracked,
    RenderFailed,
}

public static class BridgeMessages
{
    public static string Get(DeviceMessage message, string languageTag) => (message, languageTag) switch
    {
        (DeviceMessage.NoPowerPoint, "ko") => "PowerPoint가 실행 중이 아닙니다",
        (DeviceMessage.NoPowerPoint, _) => "PowerPoint is not running",
        (DeviceMessage.SelectPresentation, "ko") => "설정에서 발표를 선택하세요",
        (DeviceMessage.SelectPresentation, _) => "Select a presentation in settings",
        (DeviceMessage.TargetClosed, "ko") => "선택한 발표가 닫혔습니다",
        (DeviceMessage.TargetClosed, _) => "The selected presentation was closed",
        (DeviceMessage.ShowEnded, "ko") => "슬라이드 쇼가 끝났습니다",
        (DeviceMessage.ShowEnded, _) => "End of slide show",
        (DeviceMessage.NextUnknown, "ko") => "다음 슬라이드를 확정할 수 없음",
        (DeviceMessage.NextUnknown, _) => "Next slide cannot be determined",
        (DeviceMessage.AnimationsNotTracked, "ko") => "일부 애니메이션은 반영되지 않음",
        (DeviceMessage.AnimationsNotTracked, _) => "Some animations are not tracked",
        (DeviceMessage.RenderFailed, "ko") => "출력 오류. 설정 창을 확인하세요",
        (DeviceMessage.RenderFailed, _) => "Output error. Check settings",
        _ => message.ToString(),
    };
}
