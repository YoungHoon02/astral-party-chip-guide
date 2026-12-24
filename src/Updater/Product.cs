namespace AstralParty.Updater;

// 모드마다 다른 값은 이 파일에만 둔다. 같은 폴더의 나머지 .cs는 세 모드 저장소에서 똑같이 유지한다.
internal static class Product
{
    public const string Title = "Astral Party 칩 선택 가이드";
    public const string PluginDll = "AstralPartyChipGuide.dll";
    public const string UpdaterName = "AstralPartyChipGuideUpdater";
    public const string Repository = "YoungHoon02/astral-party-chip-guide";
    public const string ZipPrefix = "AstralPartyChipGuide";
    // const로 두면 쓰지 않는 쪽 분기가 도달할 수 없는 코드로 경고된다.
    public static readonly bool ShowIcon = false;
}
