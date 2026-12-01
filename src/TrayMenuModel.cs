namespace AudioTaskbar;

/// <summary>
/// v5.4: the structure of the tray right-click menu, separate from WinForms so it can be unit-tested.
/// "Bật/tắt hiệu ứng (F8)" and "Hiện thông tin thời tiết & địa điểm" are gone (the F8 hotkey still works; weather and
/// location info live in the control panel), and the two update commands are one: "Kiểm tra & cập nhật".
/// </summary>
internal static class TrayMenuModel
{
    public const string Open = "open", Scene = "scene", Time = "time", Season = "season", Region = "region", Preview = "preview",
        Refresh = "refresh", Reload = "reload", Update = "update", Exit = "exit", Sep = "-";

    public static string UpdateText => S.ButtonUpdate;

    public sealed record Entry(string Id, string Text);

    public static IReadOnlyList<Entry> TopLevel(bool storeUpdates)
    {
        var list = new List<Entry>
        {
            new(Open, S.TrayOpen),
            new(Sep, ""),
            new(Scene, S.TrayScene),
            new(Time, S.TrayTime),
            new(Season, S.TraySeason),
            new(Region, S.TrayRegion),
            new(Preview, S.TrayPreview),
            new(Refresh, S.TrayRefresh),
            new(Sep, ""),
            new(Reload, S.TrayReload),
        };
        // Microsoft Store builds are updated by the Store, never from GitHub.
        if (!storeUpdates) list.Add(new Entry(Update, UpdateText));
        list.Add(new Entry(Sep, ""));
        list.Add(new Entry(Exit, S.ButtonExit));
        return list;
    }

    // v5.4.2: the two automatic season modes live in the same list (the separate "Tự đổi mùa" check box is gone).
    public static readonly string[] SeasonIds = { AudioTaskbar.Seasons.Real, AudioTaskbar.Seasons.Cycle, "spring", "summer", "autumn", "winter" };
    // v5.4.2: "Ngẫu nhiên" replaces the separate "Tự đổi thời tiết" setting.
    public static readonly string[] WeatherIds = { "live", WeatherCycle.Random, "sunny", "cloudy", "rain", "storm", "snow", "night" };
    public static readonly string[] TimeIds = { "cycle", "real", "day", "night" };

    /// <summary>v5.5: labels are in the interface language at the time of the call.</summary>
    public static IReadOnlyList<(string Id, string Label)> Seasons => SeasonIds.Select(id => (id, S.Season(id))).ToArray();
    public static IReadOnlyList<(string Id, string Label)> Weathers => WeatherIds.Select(id => (id, S.Weather(id))).ToArray();
    public static IReadOnlyList<(string Id, string Label)> Times => TimeIds.Select(id => (id, S.Time(id))).ToArray();

    public static string IconPaddingText => S.TrayIconPadding;

    /// <summary>v5.5.0 "Độ tương phản khay hệ thống": auto (default), plate, off.</summary>
    public static IReadOnlyList<(string Id, string Label)> TrayContrasts
        => TrayContrast.Ids.Select(id => (id, S.TrayContrastOption(id))).ToArray();
}
