using ChipGuide.Plugin.Runtime;

namespace ChipGuide.Plugin.Game;

internal static class PveGate
{
    private static readonly Dictionary<int, bool> PveModes = new();
    private static IntPtr _modeHelper;
    private static IntPtr _configure;

    // 방이 해제돼도 MatchMode는 이전 값이 남으므로 TeamId를 먼저 본다.
    internal static bool Open()
    {
        var logic = GameState.Logic();
        var match = logic?.Get("match")?.Field("matchData");
        var controller = logic?.Get("room")?.Field("roomController");
        if (logic == null || match == null || controller == null) return false;
        if (match.Get<long>("TeamId") != 0 && !IsPve(match.Get("MatchMode")!.Value<int>())) return false;
        if (controller.Field("roomStateType")!.Value<int>() == 0) return false;
        var map = controller.Get("localRoom")?.Field("info")?.Get<int>("MapType") ?? 0;
        if (!IsPve(map)) return false;
        if (logic.Get("watch")?.Call("PlayerIsWatcher")?.Value<bool>() != false) return false;
        return logic.Get("replay")?.Get("Session")?.Get<bool>("CanSendC2S") == true;
    }

    // 게임 모드 표의 그룹이 1이면 PvE다. 번호를 고정해 두면 12-08에 생긴 캐릭터 체험(13)처럼 새 PvE 모드를 놓친다.
    // 표를 아직 못 읽었거나 모르는 모드면 닫고, 그 결과는 캐시하지 않는다.
    private static bool IsPve(int mode)
    {
        if (PveModes.TryGetValue(mode, out var known)) return known;
        if (_modeHelper == IntPtr.Zero) _modeHelper = RuntimeObject.FindClass("UI", "UIHelper");
        if (_configure == IntPtr.Zero) _configure = RuntimeObject.FindClass("", "StaticConfigure");
        if (_modeHelper == IntPtr.Zero || _configure == IntPtr.Zero
            || RuntimeObject.StaticCall(_configure, "get_GameMode")?.Get("InfoDict") == null) return false;

        var config = RuntimeObject.StaticCall(_modeHelper, "GetGameModeInfoConfigure", mode);
        if (config == null) return false;
        return PveModes[mode] = config.Get<int>("MapModeType") == mode && config.Get<int>("MapModeGroup") == 1;
    }
}
