using ChipGuide.Core;
using ChipGuide.Plugin.Runtime;
using UnityEngine;

namespace ChipGuide.Plugin.View;

internal enum BuildLayout
{
    세로,
    가로,
}

internal static class BuildPanel
{
    private const int AlignCenter = 1, AlignRight = 2;
    private static readonly string[] SideButtons = { "btn_OpenExpr", "btn_OpenChat", "btn_MapTool", "btn_MapChat" };
    private static readonly string[] BandTexts = { "txt_Probability", "txt_HasSelectSystem" };

    private static RuntimeObject? _panel;

    internal static bool Alive => GameUi.Alive(_panel);

    // 같은 정보가 배지 아래 글자 블럭으로도 보여, 기준을 못 찾으면 엉뚱한 자리에 두느니 그리지 않는다.
    internal static void Show(RuntimeObject container, IReadOnlyList<BuildLine>? builds, int textSize, BuildLayout layout)
    {
        RuntimeObject? panel = null;
        try
        {
            Clear();
            if (builds == null || builds.Count == 0) return;
            var band = TitleBand.Find(container);
            var title = Title(container, band);
            // 확률 글자가 숨은 창(칩 상점 선택으로 추정)에서는 띠를 못 찾으므로 제목 글자 높이를 대신 쓴다.
            if ((band ?? (title is { } t ? (t.Top, t.Bottom) : null)) is not { } row)
            {
                Plugin.Logger.LogInfo("제목 띠와 창 제목을 찾지 못해 빌드 설명을 그리지 않습니다");
                return;
            }
            panel = RuntimeObject.New(GameUi.Require("FairyGUI", "GComponent"));
            panel.Set("touchable", false);
            var labels = new List<RuntimeObject>();
            foreach (var build in builds)
            {
                var label = Ui.Text(build.Label, textSize, Color.white, 0f, wrap: false);
                panel.Call("AddChild", label);
                labels.Add(label);
            }
            var lineHeight = labels.Max(label => label.Get<float>("height"));
            var tagGap = textSize * 0.3f;
            var lineGap = textSize * 0.15f;
            var padding = textSize * KeywordPanel.PaddingRatio;
            var right = RightLimit(container, row.Top, row.Bottom) - padding;
            var titleRight = title?.Right ?? 0f;
            var left = titleRight + textSize;
            var maxWidth = layout == BuildLayout.세로 ? 0f : right - left;
            float x = 0f, y = 0f, width = 0f;
            for (var i = 0; i < builds.Count; i++)
            {
                var labelWidth = labels[i].Get<float>("width");
                var groupWidth = lineHeight + tagGap + labelWidth;
                var start = x > 0f ? x + textSize : 0f;
                if (x > 0f && start + groupWidth > maxWidth)
                {
                    start = 0f;
                    y += lineHeight + lineGap;
                }
                var tag = BuildTag.Create(builds[i].Letter, lineHeight, textSize);
                panel.Call("AddChild", tag);
                tag.Call("SetXY", start, y);
                labels[i].Call("SetXY", start + lineHeight + tagGap, y + (lineHeight - labels[i].Get<float>("height")) / 2);
                x = start + groupWidth;
                width = Math.Max(width, x);
            }
            var height = y + lineHeight;
            panel.Call("SetSize", width, height);
            var panelX = titleRight > 0f && left + width <= right ? left : right - width;
            panel.Call("SetXY", panelX, (row.Top + row.Bottom - height) / 2);
            container.Call("AddChild", panel);
            _panel = panel;
            if (Plugin.Diagnostics.Value)
                Plugin.Logger.LogInfo($"[진단] 빌드 설명 배치={layout} 띠={(band == null ? "못 찾음" : "찾음")} 제목 오른쪽={titleRight} 오른쪽 한계={right} x={panelX} 폭={width} 높이={height}");
        }
        catch (Exception ex)
        {
            GameUi.Dispose(panel);
            Plugin.Logger.LogWarning($"빌드 설명을 그리지 못했습니다: {ex.Message}");
        }
    }

    internal static void Clear()
    {
        try { GameUi.Dispose(_panel); }
        finally { _panel = null; }
    }

    // 창 제목은 이름 없는 자식이라 창 가운데를 지나는 글자 칸으로 찾고, 칸이 글자보다 넓을 수 있어 정렬로 실제 글자 끝을 구한다.
    private static (float Right, float Top, float Bottom)? Title(RuntimeObject container, (float Top, float Bottom)? band)
    {
        try
        {
            var skip = BandTexts.Select(container.Field).OfType<RuntimeObject>().Select(field => field.Pointer).ToHashSet();
            var center = container.Get<float>("width") / 2;
            var top = band?.Top ?? float.MinValue;
            var bottom = band?.Bottom ?? container.Get<float>("height") * 0.3f;
            (float Right, float Top, float Bottom)? found = null;
            var count = container.Get<int>("numChildren");
            for (var i = 0; i < count; i++)
            {
                var child = container.Call("GetChildAt", i);
                if (child == null || skip.Contains(child.Pointer) || !child.Get<bool>("visible") || !child.TypeName.Contains("TextField")) continue;
                if (string.IsNullOrWhiteSpace(child.Get("text")?.String())) continue;
                var x = child.Get<float>("x");
                var y = child.Get<float>("y");
                var w = child.Get<float>("width");
                var h = child.Get<float>("height");
                if (x > center || x + w < center || y + h / 2 < top || y + h / 2 > bottom) continue;
                if (found != null && y >= found.Value.Top) continue;
                var spare = Math.Max(0f, w - child.Get<float>("textWidth"));
                var right = child.Get<int>("align") switch
                {
                    AlignCenter => x + w - spare / 2,
                    AlignRight => x + w,
                    _ => x + w - spare,
                };
                found = (right, y, y + h);
            }
            return found;
        }
        catch (Exception ex)
        {
            if (Plugin.Diagnostics.Value) Plugin.Logger.LogInfo($"[진단] 창 제목 위치를 읽지 못했습니다: {ex.Message}");
            return null;
        }
    }

    // 게임의 표정·채팅 버튼 줄이 칩 선택 창 위에 떠서 띠 오른쪽 끝을 덮으므로, 띠와 겹치는 버튼의 왼쪽에서 멈춘다.
    private static float RightLimit(RuntimeObject container, float top, float bottom)
    {
        var right = container.Get<float>("width");
        try
        {
            if (GameUi.Root() is not { } root || GameUi.FindWindow(root, "ExpressionWindow")?.Get("contentPane")?.Field("com_Interact_PC") is not { } buttons)
                return right;
            foreach (var name in SideButtons)
            {
                var button = buttons.Field(name);
                if (!GameUi.Visible(button)) continue;
                var a = ToLocal(container, button!, Vector2.zero);
                var b = ToLocal(container, button!, new Vector2(button!.Get<float>("width"), button.Get<float>("height")));
                if (Math.Max(a.y, b.y) > top && Math.Min(a.y, b.y) < bottom) right = Math.Min(right, Math.Min(a.x, b.x));
            }
        }
        catch (Exception ex)
        {
            if (Plugin.Diagnostics.Value) Plugin.Logger.LogInfo($"[진단] 오른쪽 버튼 위치를 읽지 못해 띠 오른쪽 끝에 붙입니다: {ex.Message}");
        }
        return right;
    }

    private static Vector2 ToLocal(RuntimeObject container, RuntimeObject target, Vector2 point) =>
        container.Call("GlobalToLocal", target.Call("LocalToGlobal", point)!.Value<Vector2>())!.Value<Vector2>();
}
