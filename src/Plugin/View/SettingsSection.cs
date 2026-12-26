using BepInEx.Configuration;
using ChipGuide.Plugin.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace ChipGuide.Plugin.View;

internal static class SettingsSection
{
    private const string WindowType = "SettingWindow", SectionType = "UISetting_Com_BindingList";
    private const float StartY = 100000f;
    private const float ScanSeconds = 0.2f;
    // 게임 키 설정 묶음의 실측 배치값(2026-11-12)
    private const float SectionGap = 10f, ContentTop = 37f, ItemHeight = 106f, ItemGap = 32f, ControlX = 759f;
    private const float BgTop = 18f, BgBottomPad = 17f, SectionBottomPad = 22f, SideDecorExtra = 4f;
    private static readonly BuildLayout[] Layouts = { BuildLayout.가로, BuildLayout.세로 };
    private static readonly string[] Switch = { "켜기", "끄기" };

    private static RuntimeObject? _view, _section, _recommendCombo, _layoutCombo, _reasonCombo;
    private static int _shownRecommend, _shownLayout, _shownReason;
    private static float _nextScan;

    internal static void Tick()
    {
        var root = GameUi.Root();
        if (root == null) return;
        if (UnityEngine.Time.unscaledTime >= _nextScan)
        {
            _nextScan = UnityEngine.Time.unscaledTime + ScanSeconds;
            Scan(root);
        }
        if (_section == null) return;
        if (!GameUi.Alive(_section))
        {
            Detach();
            return;
        }
        Sync();
    }

    internal static void Detach()
    {
        GameUi.Dispose(_section);
        _section = null;
        _view = null;
        _recommendCombo = null;
        _layoutCombo = null;
        _reasonCombo = null;
    }

    private static void Scan(RuntimeObject root)
    {
        var view = GameUi.FindWindow(root, WindowType)?.Get("contentPane")?.Field("com_Button")?.Field("bindingView");
        if (view == null)
        {
            if (_section != null) Detach();
            return;
        }
        if (_view?.Pointer != view.Pointer || !GameUi.Alive(_section))
        {
            Detach();
            Attach(view);
        }
        PlaceBelowGameSections();
    }

    private static void Attach(RuntimeObject view)
    {
        var section = Create(SectionType);
        _section = section;
        _view = view;
        section.Field("lable_title")?.Set("title", "칩 가이드");
        section.Field("binding_List")?.Set("visible", false);

        _shownRecommend = SwitchIndex(Plugin.Recommendation);
        _recommendCombo = AddCombo(AddRow(section, "칩 추천 표시", 0), Switch, _shownRecommend);
        _shownLayout = LayoutIndex();
        _layoutCombo = AddCombo(AddRow(section, "빌드 바리에이션 표시", 1), Layouts.Select(layout => layout.ToString()), _shownLayout);
        _shownReason = SwitchIndex(Plugin.ReasonTooltip);
        _reasonCombo = AddCombo(AddRow(section, "판정 이유 표시", 2), Switch, _shownReason);

        // 배경은 묶음 높이에 연동돼 있어, 묶음 높이를 먼저 바꿔야 배경 높이가 그대로 남는다.
        var contentBottom = RowY(2) + ItemHeight;
        var bgHeight = contentBottom + BgBottomPad - BgTop;
        section.Set("height", contentBottom + SectionBottomPad);
        section.Field("bg")?.Set("height", bgHeight);
        section.Call("GetChild", "n3")?.Set("height", bgHeight + SideDecorExtra);

        section.Call("SetXY", 0f, StartY);
        view.Call("AddChild", section);
        PlayCutIn(section.Field("lable_title"));
        PlayCutIn(section.Field("bg"));
    }

    private static float RowY(int index) => ContentTop + index * (ItemHeight + ItemGap);

    private static RuntimeObject AddRow(RuntimeObject section, string title, int index)
    {
        var row = Create("UISetting_Com_BindingItem");
        row.Field("txt_option")!.Set("text", title);
        row.Field("binding_Item")?.Set("visible", false);
        row.Call("SetXY", 0f, RowY(index));
        section.Call("AddChild", row);
        return row;
    }

    private static RuntimeObject AddCombo(RuntimeObject row, IEnumerable<string> items, int selected)
    {
        var combo = Create("UISetting_Com_ComboBox");
        combo.Set("items", RuntimeObject.FromPointer(new Il2CppStringArray(items.ToArray()).Pointer));
        combo.Set("selectedIndex", selected);
        combo.Call("SetXY", ControlX, (ItemHeight - combo.Get<float>("height")) / 2);
        row.Call("AddChild", combo);
        return combo;
    }

    private static RuntimeObject Create(string name)
    {
        var klass = RuntimeObject.FindClass("UI", name);
        var url = klass == IntPtr.Zero ? null : RuntimeObject.StaticField(klass, "URL")?.String();
        return (url == null ? null : RuntimeObject.StaticCall(GameUi.Require("FairyGUI", "UIPackage"), "CreateObjectFromURL", url))
            ?? throw new InvalidOperationException("게임 설정 부품을 만들지 못했습니다: " + name);
    }

    // 다른 모드 묶음과 서로 밀어내지 않도록 자기 위 묶음만 본다(docs/ARCHITECTURE.md "설정 창 묶음").
    private static void PlaceBelowGameSections()
    {
        if (!GameUi.Alive(_section)) return;
        var myY = _section!.Get<float>("y");
        var myIndex = _view!.Call("GetChildIndex", _section)!.Value<int>();
        float bottom = 0f, x = 0f;
        var count = _view.Get<int>("numChildren");
        for (var i = 0; i < count; i++)
        {
            var child = _view.Call("GetChildAt", i);
            if (child == null || i == myIndex || !child.Get<bool>("visible")) continue;
            var childY = child.Get<float>("y");
            if (childY > myY || (childY == myY && i > myIndex)) continue;
            var childBottom = childY + child.Get<float>("height");
            if (childBottom < bottom) continue;
            bottom = childBottom;
            x = child.Get<float>("x");
        }
        var y = bottom + SectionGap;
        if (Math.Abs(_section.Get<float>("x") - x) > 0.01f || Math.Abs(myY - y) > 0.01f)
            _section.Call("SetXY", x, y);
    }

    // IL2CPP 이벤트 구독이 불안정해 선택 값을 매 프레임 비교한다.
    private static void Sync()
    {
        _shownRecommend = SyncCombo(_recommendCombo!, _shownRecommend, SwitchIndex(Plugin.Recommendation), Switch.Length, i => Plugin.Recommendation.Value = i == 0);
        _shownLayout = SyncCombo(_layoutCombo!, _shownLayout, LayoutIndex(), Layouts.Length, i => Plugin.BuildLayout.Value = Layouts[i]);
        _shownReason = SyncCombo(_reasonCombo!, _shownReason, SwitchIndex(Plugin.ReasonTooltip), Switch.Length, i => Plugin.ReasonTooltip.Value = i == 0);
    }

    private static int SyncCombo(RuntimeObject combo, int shown, int current, int count, Action<int> select)
    {
        var selected = combo.Get<int>("selectedIndex");
        if (selected != shown && selected >= 0 && selected < count)
        {
            select(selected);
            Guide.Refresh();
            return selected;
        }
        if (current != shown) combo.Set("selectedIndex", current);
        return current;
    }

    private static int LayoutIndex() => Math.Max(0, Array.IndexOf(Layouts, Plugin.BuildLayout.Value));

    private static int SwitchIndex(ConfigEntry<bool> entry) => entry.Value ? 0 : 1;

    private static void PlayCutIn(RuntimeObject? part)
    {
        try { part?.Field("cut_in")?.Call("Play"); }
        catch (Exception ex) { Plugin.Logger.LogWarning($"설정 묶음 애니메이션을 건너뜁니다: {ex.Message}"); }
    }
}
