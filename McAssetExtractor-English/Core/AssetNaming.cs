namespace McAssetExtractor.Core;

/// <summary>
/// Turns a logical path into something readable: "lang/zh_cn.json" becomes
/// "Chinese (Simplified) language (zh_cn.json)"; sounds, textures and the like are grouped
/// by folder. Used for display and search only - never for the actual output paths.
/// </summary>
public static class AssetNaming
{
    // Common Minecraft language codes → English name (unknown codes fall back to the code itself)
    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["af_za"] = "Afrikaans", ["ar_sa"] = "Arabic", ["ast_es"] = "Asturian",
        ["az_az"] = "Azerbaijani", ["ba_ru"] = "Bashkir", ["bar"] = "Bavarian",
        ["be_by"] = "Belarusian", ["bg_bg"] = "Bulgarian", ["br_fr"] = "Breton",
        ["bs_ba"] = "Bosnian", ["ca_es"] = "Catalan", ["cs_cz"] = "Czech",
        ["cy_gb"] = "Welsh", ["da_dk"] = "Danish", ["de_at"] = "German (Austria)",
        ["de_ch"] = "German (Switzerland)", ["de_de"] = "German", ["el_gr"] = "Greek",
        ["en_au"] = "English (Australia)", ["en_ca"] = "English (Canada)", ["en_gb"] = "English (UK)",
        ["en_nz"] = "English (New Zealand)", ["en_pt"] = "English (Pirate)", ["en_ud"] = "English (Upside down)",
        ["en_us"] = "English (US)", ["enp"] = "English (Noble)", ["enws"] = "English (Shakespearean)",
        ["eo_uy"] = "Esperanto", ["es_ar"] = "Spanish (Argentina)", ["es_cl"] = "Spanish (Chile)",
        ["es_ec"] = "Spanish (Ecuador)", ["es_es"] = "Spanish (Spain)",
        ["es_mx"] = "Spanish (Mexico)", ["es_uy"] = "Spanish (Uruguay)",
        ["es_ve"] = "Spanish (Venezuela)", ["et_ee"] = "Estonian", ["eu_es"] = "Basque",
        ["fa_ir"] = "Persian", ["fi_fi"] = "Finnish", ["fil_ph"] = "Filipino",
        ["fo_fo"] = "Faroese", ["fr_ca"] = "French (Canada)", ["fr_fr"] = "French",
        ["fra_de"] = "Franconian", ["fur_it"] = "Friulian", ["fy_nl"] = "Western Frisian",
        ["ga_ie"] = "Irish", ["gd_gb"] = "Scottish Gaelic", ["gl_es"] = "Galician",
        ["haw_us"] = "Hawaiian", ["he_il"] = "Hebrew", ["hi_in"] = "Hindi",
        ["hr_hr"] = "Croatian", ["hu_hu"] = "Hungarian", ["hy_am"] = "Armenian",
        ["id_id"] = "Indonesian", ["ig_ng"] = "Igbo", ["io_en"] = "Ido",
        ["is_is"] = "Icelandic", ["it_it"] = "Italian", ["ja_jp"] = "Japanese",
        ["jbo_en"] = "Lojban", ["ka_ge"] = "Georgian", ["kk_kz"] = "Kazakh",
        ["kn_in"] = "Kannada", ["ko_kr"] = "Korean", ["ksh_de"] = "Kölsch",
        ["kw_gb"] = "Cornish", ["la_la"] = "Latin", ["lb_lu"] = "Luxembourgish",
        ["li_li"] = "Limburgish", ["lo_la"] = "Lao", ["lt_lt"] = "Lithuanian",
        ["lv_lv"] = "Latvian", ["lzh"] = "Literary Chinese", ["mk_mk"] = "Macedonian",
        ["mn_mn"] = "Mongolian", ["ms_my"] = "Malay", ["mt_mt"] = "Maltese",
        ["nah"] = "Nahuatl", ["nds_de"] = "Low German", ["nl_be"] = "Dutch (Belgium)",
        ["nl_nl"] = "Dutch", ["nn_no"] = "Norwegian Nynorsk", ["no_no"] = "Norwegian",
        ["oc_fr"] = "Occitan", ["oj_ca"] = "Ojibwe", ["ovd"] = "Elfdalian",
        ["pl_pl"] = "Polish", ["pt_br"] = "Portuguese (Brazil)", ["pt_pt"] = "Portuguese (Portugal)",
        ["qya_aa"] = "Quenya", ["ro_ro"] = "Romanian", ["ru_ru"] = "Russian",
        ["ry_ua"] = "Rusyn", ["sah_sah"] = "Sakha", ["se_no"] = "Northern Sami",
        ["sk_sk"] = "Slovak", ["sl_si"] = "Slovenian", ["so_so"] = "Somali",
        ["sq_al"] = "Albanian", ["sr_sp"] = "Serbian", ["sv_se"] = "Swedish",
        ["sxu"] = "Upper Saxon", ["szl"] = "Silesian", ["ta_in"] = "Tamil",
        ["th_th"] = "Thai", ["tl_ph"] = "Tagalog", ["tlh_aa"] = "Klingon",
        ["tok"] = "Toki Pona", ["tr_tr"] = "Turkish", ["tt_ru"] = "Tatar",
        ["uk_ua"] = "Ukrainian", ["val_es"] = "Valencian", ["vec_it"] = "Venetian",
        ["vi_vn"] = "Vietnamese", ["yi_de"] = "Yiddish", ["yo_ng"] = "Yoruba",
        ["zh_cn"] = "Chinese (Simplified)", ["zh_hk"] = "Chinese (Traditional, Hong Kong)",
        ["zh_tw"] = "Chinese (Traditional, Taiwan)"
    };

    // Music disc ids → official track titles (a bare "cat.ogg" tells you very little)
    private static readonly Dictionary<string, string> Records = new(StringComparer.OrdinalIgnoreCase)
    {
        ["13"] = "13", ["cat"] = "Cat", ["blocks"] = "Blocks", ["chirp"] = "Chirp",
        ["far"] = "Far", ["mall"] = "Mall", ["mellohi"] = "Mellohi", ["stal"] = "Stal",
        ["strad"] = "Strad", ["ward"] = "Ward", ["11"] = "11", ["wait"] = "Wait",
        ["pigstep"] = "Pigstep", ["otherside"] = "Otherside", ["relic"] = "Relic",
        ["precipice"] = "Precipice", ["creator"] = "Creator",
        ["creator_music_box"] = "Creator (Music Box)", ["tears"] = "Tears",
        ["lava_chicken"] = "Lava Chicken", ["bounce"] = "Bounce", ["flurry"] = "Flurry"
    };

    // Sound folder prefixes → readable label (most specific first)
    private static readonly (string Prefix, string Label)[] SoundLabels =
    {
        ("sounds/music/menu/", "Title screen music"),
        ("sounds/music/game/", "In-game music"),
        ("sounds/music/end/", "End music"),
        ("sounds/music/nether/", "Nether music"),
        ("sounds/music/", "Music"),
        ("sounds/records/", "Music disc"),
        ("sounds/ambient/", "Ambient sound"),
        ("sounds/block/", "Block sound"),
        ("sounds/tile/", "Block sound"),
        ("sounds/entity/", "Mob sound"),
        ("sounds/mob/", "Mob sound"),
        ("sounds/item/", "Item sound"),
        ("sounds/ui/", "UI sound"),
        ("sounds/random/", "Random sound"),
        ("sounds/step/", "Footstep"),
        ("sounds/damage/", "Damage sound"),
        ("sounds/dig/", "Dig sound"),
        ("sounds/fire/", "Fire sound"),
        ("sounds/liquid/", "Liquid sound"),
        ("sounds/minecart/", "Minecart sound"),
        ("sounds/note/", "Note block sound"),
        ("sounds/portal/", "Portal sound")
    };

    // Texture folder prefixes → readable label
    private static readonly (string Prefix, string Label)[] TextureLabels =
    {
        ("textures/gui/title/", "Title screen texture"),
        ("textures/gui/container/", "Container GUI texture"),
        ("textures/gui/", "GUI texture"),
        ("textures/block/", "Block texture"),
        ("textures/entity/", "Entity texture"),
        ("textures/item/", "Item texture"),
        ("textures/particle/", "Particle texture"),
        ("textures/painting/", "Painting texture"),
        ("textures/mob_effect/", "Status effect icon"),
        ("textures/map/", "Map texture"),
        ("textures/colormap/", "Colormap"),
        ("textures/environment/", "Sky and light texture"),
        ("textures/font/", "Font texture"),
        ("textures/misc/", "Misc texture"),
        ("textures/", "Texture")
    };

    /// <summary>
    /// Returns a readable label such as "Chinese (Simplified) language (zh_cn.json)".
    /// With <paramref name="official"/> set, sounds use the game's own subtitle strings and
    /// discs use the game's track titles instead of guessing from the folder.
    /// </summary>
    public static string Describe(string logicalPath, SoundNameTable? official = null)
    {
        var rel = StripNamespace(logicalPath);
        var fileName = FileNameOf(rel);

        // ---- Language files ----
        if (rel.StartsWith("lang/", StringComparison.OrdinalIgnoreCase))
        {
            if (rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                var code = fileName[..^".json".Length];
                var lang = Languages.TryGetValue(code, out var name) ? name : code;
                return $"{lang} language ({fileName})";
            }

            return $"Language file ({fileName})";
        }

        // ---- Sounds ----
        if (rel.StartsWith("sounds/", StringComparison.OrdinalIgnoreCase))
        {
            // Music discs first: a track title says much more than "Music disc"
            if (rel.StartsWith("sounds/records/", StringComparison.OrdinalIgnoreCase))
            {
                var track = fileName.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
                    ? fileName[..^".ogg".Length]
                    : fileName;

                if (Records.TryGetValue(track, out var title))
                    return $"Music disc: {title} ({fileName})";

                if (official?.TryGetDisc(rel, out var officialTitle) == true)
                    return $"Music disc: {officialTitle} ({fileName})";

                return $"Music disc ({fileName})";
            }

            // Official subtitle, e.g. sounds/random/levelup.ogg -> "Player levels up"
            if (official?.TryGetSubtitle(rel, out var subtitle) == true)
                return $"{subtitle} ({fileName})";

            foreach (var (prefix, label) in SoundLabels)
            {
                if (!rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                return $"{label} ({fileName})";
            }

            return $"Sound ({fileName})";
        }

        // ---- Textures ----
        if (rel.StartsWith("textures/", StringComparison.OrdinalIgnoreCase))
        {
            // The six title-screen panoramas: surface the index number right away
            const string panorama = "textures/gui/title/background/panorama_";
            if (rel.StartsWith(panorama, StringComparison.OrdinalIgnoreCase))
            {
                var tail = fileName.StartsWith("panorama_", StringComparison.OrdinalIgnoreCase)
                    ? fileName["panorama_".Length..]
                    : fileName;
                var dot = tail.LastIndexOf('.');
                var number = dot > 0 ? tail[..dot] : tail;
                return $"Title screen panorama {number} ({fileName})";
            }

            foreach (var (prefix, label) in TextureLabels)
            {
                if (rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return $"{label} ({fileName})";
            }

            return $"Texture ({fileName})";
        }

        // ---- Fonts ----
        if (rel.StartsWith("font/", StringComparison.OrdinalIgnoreCase))
            return $"Font file ({fileName})";

        // ---- Other well-known files ----
        switch (rel.ToLowerInvariant())
        {
            case "sounds.json":
                return "Sound event definitions (sounds.json)";
            case "pack.mcmeta":
                return "Resource pack metadata (pack.mcmeta)";
            case "pack.png":
                return "Resource pack icon (pack.png)";
        }

        if (rel.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase))
            return $"Shader ({fileName})";

        if (rel.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            return $"Model ({fileName})";

        if (rel.StartsWith("blockstates/", StringComparison.OrdinalIgnoreCase))
            return $"Block state ({fileName})";

        if (rel.StartsWith("icons/", StringComparison.OrdinalIgnoreCase))
            return $"Icon ({fileName})";

        return $"Other asset ({fileName})";
    }

    /// <summary>Just the label part, without the trailing "(file name)" - handy for search.</summary>
    public static string SearchName(string logicalPath, SoundNameTable? official = null)
    {
        var describe = Describe(logicalPath, official);
        var idx = describe.LastIndexOf(" (", StringComparison.Ordinal);
        return idx > 0 ? describe[..idx] : describe;
    }

    public static string StripNamespace(string logicalPath) =>
        logicalPath.StartsWith("minecraft/", StringComparison.OrdinalIgnoreCase)
            ? logicalPath["minecraft/".Length..]
            : logicalPath;

    private static string FileNameOf(string rel)
    {
        var slash = rel.LastIndexOf('/');
        return slash >= 0 ? rel[(slash + 1)..] : rel;
    }
}

