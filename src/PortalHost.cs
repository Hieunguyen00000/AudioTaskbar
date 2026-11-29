namespace AudioTaskbar;

/// <summary>What the control panel needs from the running app (also implemented by a fake for headless previews).</summary>
internal interface IPortalHost
{
    /// <summary>The live configuration (edits preview immediately; they are written to disk only by <see cref="SaveConfig"/>).</summary>
    AppConfig Config { get; }
    bool EffectOn { get; }
    bool Fused { get; }
    string StatusText { get; }
    string HotkeyDisplay { get; }
    bool HotkeyOk { get; }
    UpdateCheckResult? LastUpdateResult { get; }
    bool UpdateBusy { get; }
    double UpdateProgress { get; }
    string UpdateStage { get; }
    PortalInfo WeatherInfo { get; }
    bool HasUnsavedChanges { get; }
    /// <summary>v5.4.2: standard volumes of the automatic sound mix ("Tự phối theo cảnh") for the scene shown right now.</summary>
    IReadOnlyDictionary<string, int> SceneSoundMix => SceneMix(Config, null);

    /// <summary>The automatic mix for a config and a weather reading (shared by the app and the preview host).</summary>
    static IReadOnlyDictionary<string, int> SceneMix(AppConfig cfg, WeatherSnapshot? w)
        => SoundMix.Preset(RegionCatalog.Resolve(cfg, w), SceneClock.Compose(w, cfg, DateTime.Now), Seasons.Parse(cfg.EffectiveSeason));
    event Action? StateChanged;

    void Mutate(Action<AppConfig> change, bool refreshWeather = false, bool hotkey = false, bool fusion = false);
    void SetEffect(bool on);
    /// <summary>The single update command: check, and install when a newer version exists.</summary>
    Task CheckAndUpdateAsync();
    /// <summary>Write the current settings to config.json.</summary>
    void SaveConfig();
    /// <summary>Throw away unsaved edits and go back to what is in config.json.</summary>
    void DiscardChanges();
    void ExitFromPortal();
}

/// <summary>Weather and location as shown in the control panel (the taskbar badge was removed in v5.4).</summary>
internal sealed record PortalInfo(string Location, string Temperature, string Condition, string Region, string Season, string Showing)
{
    public static PortalInfo Build(WeatherSnapshot? w, AppConfig cfg, RegionProfile region)
    {
        bool ok = w is { Ok: true };
        string location = ok ? SceneClock.ShortPlace(w!.LocationName) : S.NoLocation;
        string temp = ok ? w!.TemperatureText(cfg.WeatherUnits == "fahrenheit") : "—";
        string cond = ok ? w!.Condition : S.NoData;
        string season = Seasons.Name(Seasons.Parse(cfg.EffectiveSeason)) + Seasons.NormalizeMode(cfg.Season) switch
        {
            Seasons.Cycle => S.SuffixCycle, Seasons.Real => S.SuffixReal, _ => ""
        };
        string showing = NameOfWeather(cfg.EffectiveWeather, cond) + (cfg.WeatherPreview == WeatherCycle.Random ? S.SuffixRandom : "");
        return new PortalInfo(location, temp, cond, region.Name, season, showing);
    }

    public static string NameOfWeather(string id, string liveCondition) => id switch
    {
        "sunny" or "cloudy" or "rain" or "storm" or "snow" or "night" => S.Weather(id),
        _ => S.LiveWeatherOf(liveCondition)
    };

    public string Line1 => S.InfoLine1(Location, Temperature, Condition);
    public string Line2 => S.InfoLine2(Region, Season, Showing);
}
