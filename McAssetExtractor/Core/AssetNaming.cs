namespace McAssetExtractor.Core;

/// <summary>
/// 把逻辑路径翻译成人话：语言文件的 zh_cn 显示成“简体中文语言”,
/// 标题界面音乐、唱片、界面贴图等也按目录归类。
/// 只做展示与搜索用，不参与实际路径映射。
/// </summary>
public static class AssetNaming
{
    // 常见 Minecraft 语言代码 → 中文名（不在表里的直接显示代码，例如 "xx_yy 语言"）
    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["af_za"] = "南非荷兰语", ["ar_sa"] = "阿拉伯语", ["ast_es"] = "阿斯图里亚斯语",
        ["az_az"] = "阿塞拜疆语", ["ba_ru"] = "巴什基尔语", ["bar"] = "巴伐利亚语",
        ["be_by"] = "白俄罗斯语", ["bg_bg"] = "保加利亚语", ["br_fr"] = "布列塔尼语",
        ["bs_ba"] = "波斯尼亚语", ["ca_es"] = "加泰罗尼亚语", ["cs_cz"] = "捷克语",
        ["cy_gb"] = "威尔士语", ["da_dk"] = "丹麦语", ["de_at"] = "德语（奥地利）",
        ["de_ch"] = "德语（瑞士）", ["de_de"] = "德语", ["el_gr"] = "希腊语",
        ["en_au"] = "英语（澳大利亚）", ["en_ca"] = "英语（加拿大）", ["en_gb"] = "英语（英国）",
        ["en_nz"] = "英语（新西兰）", ["en_pt"] = "英语（海盗）", ["en_ud"] = "英语（倒置）",
        ["en_us"] = "英语（美国）", ["enp"] = "英语（贵族）", ["enws"] = "英语（莎士比亚）",
        ["eo_uy"] = "世界语", ["es_ar"] = "西班牙语（阿根廷）", ["es_cl"] = "西班牙语（智利）",
        ["es_ec"] = "西班牙语（厄瓜多尔）", ["es_es"] = "西班牙语（西班牙）",
        ["es_mx"] = "西班牙语（墨西哥）", ["es_uy"] = "西班牙语（乌拉圭）",
        ["es_ve"] = "西班牙语（委内瑞拉）", ["et_ee"] = "爱沙尼亚语", ["eu_es"] = "巴斯克语",
        ["fa_ir"] = "波斯语", ["fi_fi"] = "芬兰语", ["fil_ph"] = "菲律宾语",
        ["fo_fo"] = "法罗语", ["fr_ca"] = "法语（加拿大）", ["fr_fr"] = "法语",
        ["fra_de"] = "法兰克尼亚语", ["fur_it"] = "弗留利语", ["fy_nl"] = "西弗里西亚语",
        ["ga_ie"] = "爱尔兰语", ["gd_gb"] = "苏格兰盖尔语", ["gl_es"] = "加利西亚语",
        ["haw_us"] = "夏威夷语", ["he_il"] = "希伯来语", ["hi_in"] = "印地语",
        ["hr_hr"] = "克罗地亚语", ["hu_hu"] = "匈牙利语", ["hy_am"] = "亚美尼亚语",
        ["id_id"] = "印度尼西亚语", ["ig_ng"] = "伊博语", ["io_en"] = "伊多语",
        ["is_is"] = "冰岛语", ["it_it"] = "意大利语", ["ja_jp"] = "日语",
        ["jbo_en"] = "逻辑语", ["ka_ge"] = "格鲁吉亚语", ["kk_kz"] = "哈萨克语",
        ["kn_in"] = "卡纳达语", ["ko_kr"] = "韩语", ["ksh_de"] = "科隆语",
        ["kw_gb"] = "康沃尔语", ["la_la"] = "拉丁语", ["lb_lu"] = "卢森堡语",
        ["li_li"] = "林堡语", ["lo_la"] = "老挝语", ["lt_lt"] = "立陶宛语",
        ["lv_lv"] = "拉脱维亚语", ["lzh"] = "文言文", ["mk_mk"] = "马其顿语",
        ["mn_mn"] = "蒙古语", ["ms_my"] = "马来语", ["mt_mt"] = "马耳他语",
        ["nah"] = "纳瓦特尔语", ["nds_de"] = "低地德语", ["nl_be"] = "荷兰语（比利时）",
        ["nl_nl"] = "荷兰语", ["nn_no"] = "挪威语（新诺斯克）", ["no_no"] = "挪威语",
        ["oc_fr"] = "奥克语", ["oj_ca"] = "奥吉布瓦语", ["ovd"] = "艾尔夫达伦语",
        ["pl_pl"] = "波兰语", ["pt_br"] = "葡萄牙语（巴西）", ["pt_pt"] = "葡萄牙语（葡萄牙）",
        ["qya_aa"] = "昆雅语", ["ro_ro"] = "罗马尼亚语", ["ru_ru"] = "俄语",
        ["ry_ua"] = "卢森尼亚语", ["sah_sah"] = "雅库特语", ["se_no"] = "北萨米语",
        ["sk_sk"] = "斯洛伐克语", ["sl_si"] = "斯洛文尼亚语", ["so_so"] = "索马里语",
        ["sq_al"] = "阿尔巴尼亚语", ["sr_sp"] = "塞尔维亚语", ["sv_se"] = "瑞典语",
        ["sxu"] = "上撒克逊语", ["szl"] = "西里西亚语", ["ta_in"] = "泰米尔语",
        ["th_th"] = "泰语", ["tl_ph"] = "他加禄语", ["tlh_aa"] = "克林贡语",
        ["tok"] = "道本语", ["tr_tr"] = "土耳其语", ["tt_ru"] = "鞑靼语",
        ["uk_ua"] = "乌克兰语", ["val_es"] = "瓦伦西亚语", ["vec_it"] = "威尼斯语",
        ["vi_vn"] = "越南语", ["yi_de"] = "意第绪语", ["yo_ng"] = "约鲁巴语",
        ["zh_cn"] = "简体中文", ["zh_hk"] = "繁体中文（香港）", ["zh_tw"] = "繁体中文（台湾）"
    };

    // 唱片曲目 id → 官方中文唱片名（曲目文件名就这些，翻译后一眼能认出是哪张唱片）
    private static readonly Dictionary<string, string> Records = new(StringComparer.OrdinalIgnoreCase)
    {
        ["13"] = "13", ["cat"] = "猫", ["blocks"] = "方块", ["chirp"] = "啁啾",
        ["far"] = "远方", ["mall"] = "商场", ["mellohi"] = "米洛希", ["stal"] = "斯塔尔",
        ["strad"] = "斯特拉德", ["ward"] = "守卫者", ["11"] = "11", ["wait"] = "等待",
        ["pigstep"] = "猪步", ["otherside"] = "彼岸", ["relic"] = "遗物",
        ["precipice"] = "悬崖", ["creator"] = "创世者", ["creator_music_box"] = "创世者（音乐盒）",
        ["tears"] = "泪", ["lava_chicken"] = "岩浆鸡", ["bounce"] = "弹跳", ["flurry"] = "疾风"
    };

    // 声音目录前缀 → 中文名称（按顺序匹配，越具体越靠前）
    private static readonly (string Prefix, string Label)[] SoundLabels =
    {
        ("sounds/music/menu/", "标题界面音乐"),
        ("sounds/music/game/", "游戏内音乐"),
        ("sounds/music/end/", "末地音乐"),
        ("sounds/music/nether/", "下界音乐"),
        ("sounds/music/", "音乐"),
        ("sounds/records/", "唱片音乐"),
        ("sounds/ambient/", "环境音效"),
        ("sounds/block/", "方块音效"),
        ("sounds/tile/", "方块音效"),
        ("sounds/entity/", "生物音效"),
        ("sounds/mob/", "生物音效"),
        ("sounds/item/", "物品音效"),
        ("sounds/ui/", "界面音效"),
        ("sounds/random/", "随机音效"),
        ("sounds/step/", "脚步声"),
        ("sounds/damage/", "受伤音效"),
        ("sounds/dig/", "挖掘音效"),
        ("sounds/fire/", "火焰音效"),
        ("sounds/liquid/", "液体音效"),
        ("sounds/minecart/", "矿车音效"),
        ("sounds/note/", "音符盒音效"),
        ("sounds/portal/", "传送门音效")
    };

    // 贴图目录前缀 → 中文名称
    private static readonly (string Prefix, string Label)[] TextureLabels =
    {
        ("textures/gui/title/background/panorama_", "标题界面全景图"),
        ("textures/gui/title/", "标题界面贴图"),
        ("textures/gui/container/", "物品栏界面贴图"),
        ("textures/gui/", "界面贴图"),
        ("textures/block/", "方块贴图"),
        ("textures/entity/", "生物贴图"),
        ("textures/item/", "物品贴图"),
        ("textures/particle/", "粒子贴图"),
        ("textures/painting/", "画作贴图"),
        ("textures/mob_effect/", "状态效果图标"),
        ("textures/map/", "地图贴图"),
        ("textures/colormap/", "颜色映射贴图"),
        ("textures/environment/", "天空与光照贴图"),
        ("textures/font/", "字体贴图"),
        ("textures/misc/", "杂项贴图"),
        ("textures/", "贴图")
    };

    /// <summary>
    /// 返回形如“简体中文语言（zh_cn.json）”的可读名称。
    /// 传入 <paramref name="official"/> 时，音效优先用游戏自带的字幕翻译，
    /// 唱片优先用官方曲名（都是游戏自己的语言文件，不是我硬编的）。
    /// </summary>
    public static string Describe(string logicalPath, SoundNameTable? official = null)
    {
        var rel = StripNamespace(logicalPath);
        var fileName = FileNameOf(rel);

        // ---- 语言文件 ----
        if (rel.StartsWith("lang/", StringComparison.OrdinalIgnoreCase))
        {
            if (rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                var code = fileName[..^".json".Length];
                var lang = Languages.TryGetValue(code, out var name) ? name : code;
                return $"{lang}语言（{fileName}）";
            }

            return $"语言文件（{fileName}）";
        }

        // ---- 声音 ----
        if (rel.StartsWith("sounds/", StringComparison.OrdinalIgnoreCase))
        {
            // 唱片先处理：曲目名比“唱片音乐”这种大类直观得多
            if (rel.StartsWith("sounds/records/", StringComparison.OrdinalIgnoreCase))
            {
                var track = fileName.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
                    ? fileName[..^".ogg".Length]
                    : fileName;

                // 我手写的中文唱片名优先（zh_cn 里官方的唱片曲名是 “C418 - cat” 这种唱片原题，
                // 对中文用户不如“猫”直观），认不出来时再用官方曲名兜底
                if (Records.TryGetValue(track, out var title))
                    return $"唱片音乐：{title}（{fileName}）";

                if (official?.TryGetDisc(rel, out var officialTitle) == true)
                    return $"唱片音乐：{officialTitle}（{fileName}）";

                return $"唱片音乐（{fileName}）";
            }

            // 官方字幕：例如 sounds/dig/stone1.ogg → “方块：被破坏”
            if (official?.TryGetSubtitle(rel, out var subtitle) == true)
                return $"{subtitle}（{fileName}）";

            foreach (var (prefix, label) in SoundLabels)
            {
                if (!rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                return $"{label}（{fileName}）";
            }

            return $"音效（{fileName}）";
        }

        // ---- 贴图 ----
        if (rel.StartsWith("textures/", StringComparison.OrdinalIgnoreCase))
        {
            // 标题界面的 6 张全景图：把编号单独提出来，方便一眼看出是第几张
            const string panorama = "textures/gui/title/background/panorama_";
            if (rel.StartsWith(panorama, StringComparison.OrdinalIgnoreCase))
            {
                var tail = fileName.StartsWith("panorama_", StringComparison.OrdinalIgnoreCase)
                    ? fileName["panorama_".Length..]
                    : fileName;
                var dot = tail.LastIndexOf('.');
                var number = dot > 0 ? tail[..dot] : tail;
                return $"标题界面全景图 {number}（{fileName}）";
            }

            foreach (var (prefix, label) in TextureLabels)
            {
                if (rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return $"{label}（{fileName}）";
            }

            return $"贴图（{fileName}）";
        }

        // ---- 字体 ----
        if (rel.StartsWith("font/", StringComparison.OrdinalIgnoreCase))
            return $"字体文件（{fileName}）";

        // ---- 其它常见文件 ----
        switch (rel.ToLowerInvariant())
        {
            case "sounds.json":
                return "声音事件定义（sounds.json）";
            case "pack.mcmeta":
                return "资源包元数据（pack.mcmeta）";
            case "pack.png":
                return "资源包图标（pack.png）";
        }

        if (rel.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase))
            return $"着色器（{fileName}）";

        if (rel.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            return $"模型（{fileName}）";

        if (rel.StartsWith("blockstates/", StringComparison.OrdinalIgnoreCase))
            return $"方块状态（{fileName}）";

        if (rel.StartsWith("icons/", StringComparison.OrdinalIgnoreCase))
            return $"图标（{fileName}）";

        return $"其他资源（{fileName}）";
    }

    /// <summary>用于搜索的纯名称部分（去掉括号里的文件名，方便“中文”这类关键词匹配）。</summary>
    public static string SearchName(string logicalPath, SoundNameTable? official = null)
    {
        var describe = Describe(logicalPath, official);
        var idx = describe.LastIndexOf('（');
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

