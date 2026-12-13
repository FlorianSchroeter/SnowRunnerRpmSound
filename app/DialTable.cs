namespace SnowRunnerRpmSound;

/// <summary>Idle and max RPM per truck as its tachometer shows them, read from the game's dial textures and needle angles.</summary>
static class DialTable
{
    /// <summary>The game's RPM value that belongs to the table's max RPM; short spikes go higher.</summary>
    public const double ValueAtMax = 1.0;

    public static bool Has(string? truck) => truck is not null && Trucks.ContainsKey(truck);

    /// <summary>The general defaults on the truck's RPM scale: base RPMs follow the idle RPM, blend points stay at the same point in the game.</summary>
    public static Profile Defaults(string truck)
    {
        var p = new Profile();
        if (!Trucks.TryGetValue(truck, out var dial)) return p;
        double factor = dial.Idle / p.IdleRpm;
        double stretch = (dial.Max - dial.Idle) / (ValueAtMax - p.VIdle) * (p.VMax - p.VIdle) / (p.MaxRpm - p.IdleRpm);
        static double Round(double rpm) => Math.Round(rpm / 10) * 10;
        double Blend(double rpm) => Round(dial.Idle + (rpm - p.IdleRpm) * stretch);
        (p.LowFade, p.HiFrom, p.HiTo) = (Round(p.LowFade * stretch), Blend(p.HiFrom), Blend(p.HiTo));
        (p.BaseLow, p.BaseHigh) = (Round(p.BaseLow * factor), Round(p.BaseHigh * factor));
        (p.IdleRpm, p.MaxRpm, p.VMax) = (dial.Idle, dial.Max, ValueAtMax);
        return p;
    }

    static readonly Dictionary<string, (double Idle, double Max)> Trucks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aac_58dw"] = (1150, 2630),
        ["ank_mk38"] = (770, 2460),
        ["ank_mk38_ht"] = (770, 2460),
        ["ankatra_1160"] = (710, 2310),
        ["aramatsu_forester"] = (530, 1470),
        ["avenhorn_a15"] = (760, 2460),
        ["azov_4220_antarctic"] = (1100, 2330),
        ["azov_43_191_sprinter"] = (670, 2540),
        ["azov_5319"] = (770, 2100),
        ["azov_64131"] = (530, 1720),
        ["azov_670963n"] = (570, 1840),
        ["azov_73210"] = (620, 1820),
        ["boar_45318"] = (570, 1840),
        ["burlak_6x6"] = (1140, 3690),
        ["cat_745c"] = (570, 1840),
        ["cat_770g"] = (530, 1860),
        ["cat_ct680"] = (670, 2060),
        ["cat_ct681"] = (680, 2200),
        ["cat_th357"] = (950, 3070),
        ["chevrolet_kodiakc70"] = (950, 3080),
        ["dan_96320"] = (790, 1900),
        ["derry_longhorn_3194"] = (660, 2150),
        ["derry_savior"] = (560, 1740),
        ["derry_special_15c177"] = (910, 2520),
        ["don_71"] = (1910, 5100),
        ["earthroamer_lti"] = (1040, 3380),
        ["earthroamer_sx"] = (1140, 3690),
        ["femm_37at"] = (570, 1840),
        ["ford_clt9000"] = (500, 1610),
        ["ford_f750"] = (760, 2460),
        ["freightliner_114sd"] = (570, 1840),
        ["freightliner_fld120"] = (570, 1840),
        ["gmc_8000"] = (660, 2140),
        ["gmc_9500"] = (410, 1280),
        ["gor_by4"] = (1650, 5500),
        ["hib_billert_1980"] = (850, 2210),
        ["hib_billert_m816"] = (770, 2470),
        ["hummer_h2"] = (1280, 3940),
        ["international_fleetstar_f2070a"] = (660, 2150),
        ["international_hx_520"] = (480, 1540),
        ["international_loadstar_1700"] = (890, 2410),
        ["international_paystar_5070"] = (660, 2150),
        ["international_transtar_4070a"] = (480, 1540),
        ["jangsu_rx600"] = (570, 1840),
        ["jeep_cj7_renegade"] = (1140, 3690),
        ["jeep_wrangler"] = (730, 2360),
        ["kenworth_963"] = (570, 1840),
        ["kenworth_c500"] = (570, 1840),
        ["kenworth_t880"] = (580, 1890),
        ["khan_317_sentinel"] = (1140, 3690),
        ["khan_39_marshall"] = (580, 2360),
        ["kirovets_k700"] = (750, 1510),
        ["kirovets_k7m"] = (630, 2050),
        ["kolob_74760"] = (730, 1920),
        ["kolob_74941"] = (950, 2700),
        ["land_rover_defender_90"] = (1140, 3690),
        ["mack_defense_m917"] = (730, 1920),
        ["mack_pinnacle"] = (730, 1920),
        ["mack_terra_pro"] = (530, 1720),
        ["mercedes_3850"] = (650, 1850),
        ["mercedes_benz_actros_6x6"] = (640, 1880),
        ["mercedes_benz_zetros_6x6"] = (480, 1540),
        ["mercedes_mamute_1519"] = (640, 1610),
        ["mercer_6x6r_230"] = (650, 1880),
        ["mercer_k520"] = (680, 1880),
        ["mtb_8106"] = (1140, 3690),
        ["navistar_5000mv"] = (410, 1610),
        ["pacific_p12w"] = (760, 2460),
        ["pacific_p16"] = (660, 2150),
        ["pacific_p512"] = (760, 2460),
        ["padera_std4"] = (570, 1840),
        ["paystar_5600ts"] = (420, 1550),
        ["plad_440"] = (940, 2540),
        ["rezvani_hercules_6x6"] = (1330, 4300),
        ["rezvani_tank"] = (1330, 4300),
        ["royal_bm17"] = (570, 1840),
        ["sleiter_mfk816"] = (900, 2400),
        ["sleiter_st833_chimera"] = (570, 1840),
        ["step_310e"] = (1040, 2360),
        ["step_39331_pike"] = (720, 1860),
        ["tatra_force_t815_7"] = (570, 1840),
        ["tatra_phoenix"] = (610, 1500),
        ["tatra_t813"] = (410, 1280),
        ["tayga_6436"] = (680, 1800),
        ["tuz_108_warthog"] = (970, 2570),
        ["tuz_420_tatarin"] = (880, 2510),
        ["voron_ae4380"] = (690, 1890),
        ["voron_d53233"] = (690, 2490),
        ["voron_g5352"] = (880, 2480),
        ["voron_grad"] = (760, 2460),
        ["western_star_49x"] = (480, 1540),
        ["western_star_57x"] = (480, 1540),
        ["western_star_6900xd"] = (570, 1840),
        ["western_star_nf1424"] = (480, 1540),
        ["western_star_nf1430"] = (480, 1540),
        ["ws_4964_white"] = (680, 1800),
        ["ws_6900xd_twin"] = (570, 1840),
        ["yar_87"] = (1140, 3690),
        ["zikz_566a"] = (570, 1840),
        ["zikz_605r"] = (1010, 2070),
        ["zikz_612h_mastodont"] = (760, 2460),
    };
}
