using System.Text;

namespace PathPilot.Core.Search;

/// <summary>
/// 轻量零重依赖中文拼音全拼 + 首字母模糊匹配器：
/// 基于 GB2312 一级字库严格按拼音序排列的 396 音节区间表 + 常用高频二级字补充，
/// 支持无输入法盲打搜索中文目录（如输入 "sjms" / "sheji" 命中 "设计模式"，"gs" 命中 "高数"，"hs" 命中 "函数式编程"）。
/// </summary>
public static class PinyinMatcher
{
    private static readonly Encoding Gb2312;

    // GB2312 一级汉字拼音分界码表（396 音节，严格升序）
    private static readonly int[] PyValues =
    {
        -20319,-20317,-20304,-20295,-20292,-20283,-20265,-20257,-20242,-20230,-20051,-20036,
        -20032,-20026,-20002,-19990,-19986,-19982,-19976,-19805,-19784,-19775,-19774,-19763,
        -19756,-19751,-19746,-19741,-19739,-19728,-19725,-19715,-19540,-19531,-19525,-19515,
        -19500,-19484,-19479,-19467,-19289,-19288,-19281,-19275,-19270,-19263,-19261,-19249,
        -19243,-19242,-19238,-19235,-19227,-19224,-19218,-19212,-19038,-19023,-19018,-19006,
        -19003,-18996,-18977,-18961,-18952,-18783,-18774,-18773,-18763,-18756,-18741,-18735,
        -18731,-18722,-18710,-18697,-18696,-18526,-18518,-18501,-18490,-18478,-18463,-18448,
        -18447,-18446,-18239,-18237,-18231,-18220,-18211,-18201,-18184,-18183,-18181,-18012,
        -17997,-17988,-17970,-17964,-17961,-17950,-17947,-17931,-17928,-17922,-17759,-17752,
        -17733,-17730,-17721,-17703,-17701,-17697,-17692,-17683,-17676,-17496,-17487,-17482,
        -17468,-17454,-17433,-17427,-17417,-17202,-17185,-16983,-16970,-16942,-16915,-16733,
        -16708,-16706,-16689,-16664,-16657,-16647,-16474,-16470,-16465,-16459,-16452,-16448,
        -16433,-16429,-16427,-16423,-16419,-16412,-16407,-16403,-16401,-16393,-16220,-16216,
        -16212,-16205,-16202,-16187,-16180,-16171,-16169,-16158,-16155,-15959,-15958,-15944,
        -15933,-15920,-15915,-15903,-15889,-15878,-15707,-15701,-15681,-15667,-15661,-15659,
        -15652,-15640,-15631,-15625,-15454,-15448,-15436,-15435,-15419,-15416,-15408,-15394,
        -15385,-15377,-15375,-15369,-15363,-15362,-15183,-15180,-15165,-15158,-15153,-15150,
        -15149,-15144,-15143,-15141,-15140,-15139,-15128,-15121,-15119,-15117,-15110,-15109,
        -14941,-14937,-14933,-14930,-14929,-14928,-14926,-14922,-14921,-14914,-14908,-14902,
        -14894,-14889,-14882,-14873,-14871,-14857,-14678,-14674,-14670,-14668,-14663,-14654,
        -14645,-14630,-14594,-14429,-14407,-14399,-14384,-14379,-14368,-14355,-14353,-14345,
        -14170,-14159,-14151,-14149,-14145,-14140,-14137,-14135,-14125,-14123,-14122,-14112,
        -14109,-14099,-14097,-14094,-14092,-14090,-14087,-14083,-13917,-13914,-13910,-13907,
        -13906,-13905,-13896,-13894,-13878,-13870,-13859,-13847,-13831,-13658,-13611,-13601,
        -13406,-13404,-13400,-13398,-13395,-13391,-13387,-13383,-13367,-13359,-13356,-13343,
        -13340,-13329,-13326,-13318,-13147,-13138,-13120,-13107,-13096,-13095,-13091,-13076,
        -13068,-13063,-13060,-12888,-12875,-12871,-12860,-12858,-12852,-12849,-12838,-12831,
        -12829,-12812,-12802,-12607,-12597,-12594,-12585,-12556,-12359,-12346,-12320,-12300,
        -12120,-12099,-12089,-12074,-12067,-12058,-12039,-11867,-11861,-11847,-11831,-11798,
        -11781,-11604,-11589,-11536,-11358,-11340,-11339,-11324,-11303,-11097,-11077,-11067,
        -11055,-11052,-11045,-11041,-11038,-11024,-11020,-11019,-11018,-11014,-10838,-10832,
        -10815,-10800,-10790,-10780,-10764,-10587,-10544,-10533,-10519,-10331,-10329,-10328,
        -10322,-10315,-10309,-10307,-10296,-10281,-10274,-10270,-10262,-10260,-10256,-10254
    };

    private static readonly string[] PyNames =
    {
        "a","ai","an","ang","ao","ba","bai","ban","bang","bao","bei","ben",
        "beng","bi","bian","biao","bie","bin","bing","bo","bu","ca","cai","can",
        "cang","cao","ce","ceng","cha","chai","chan","chang","chao","che","chen","cheng",
        "chi","chong","chou","chu","chuai","chuan","chuang","chui","chun","chuo","ci","cong",
        "cou","cu","cuan","cui","cun","cuo","da","dai","dan","dang","dao","de",
        "deng","di","dian","diao","die","ding","diu","dong","dou","du","duan","dui",
        "dun","duo","e","en","er","fa","fan","fang","fei","fen","feng","fo",
        "fou","fu","ga","gai","gan","gang","gao","ge","gei","gen","geng","gong",
        "gou","gu","gua","guai","guan","guang","gui","gun","guo","ha","hai","han",
        "hang","hao","he","hei","hen","heng","hong","hou","hu","hua","huai","huan",
        "huang","hui","hun","huo","ji","jia","jian","jiang","jiao","jie","jin","jing",
        "jiong","jiu","ju","juan","jue","jun","ka","kai","kan","kang","kao","ke",
        "ken","keng","kong","kou","ku","kua","kuai","kuan","kuang","kui","kun","kuo",
        "la","lai","lan","lang","lao","le","lei","leng","li","lia","lian","liang",
        "liao","lie","lin","ling","liu","long","lou","lu","lv","luan","lue","lun",
        "luo","ma","mai","man","mang","mao","me","mei","men","meng","mi","mian",
        "miao","mie","min","ming","miu","mo","mou","mu","na","nai","nan","nang",
        "nao","ne","nei","nen","neng","ni","nian","niang","niao","nie","nin","ning",
        "niu","nong","nu","nv","nuan","nue","nuo","o","ou","pa","pai","pan",
        "pang","pao","pei","pen","peng","pi","pian","piao","pie","pin","ping","po",
        "pu","qi","qia","qian","qiang","qiao","qie","qin","qing","qiong","qiu","qu",
        "quan","que","qun","ran","rang","rao","re","ren","reng","ri","rong","rou",
        "ru","ruan","rui","run","ruo","sa","sai","san","sang","sao","se","sen",
        "seng","sha","shai","shan","shang","shao","she","shen","sheng","shi","shou","shu",
        "shua","shuai","shuan","shuang","shui","shun","shuo","si","song","sou","su","suan",
        "sui","sun","suo","ta","tai","tan","tang","tao","te","teng","ti","tian",
        "tiao","tie","ting","tong","tou","tu","tuan","tui","tun","tuo","wa","wai",
        "wan","wang","wei","wen","weng","wo","wu","xi","xia","xian","xiang","xiao",
        "xie","xin","xing","xiong","xiu","xu","xuan","xue","xun","ya","yan","yang",
        "yao","ye","yi","yin","ying","yo","yong","you","yu","yuan","yue","yun",
        "za","zai","zan","zang","zao","ze","zei","zen","zeng","zha","zhai","zhan",
        "zhang","zhao","zhe","zhen","zheng","zhi","zhong","zhou","zhu","zhua","zhuai","zhuan",
        "zhuang","zhui","zhun","zhuo","zi","zong","zou","zu","zuan","zui","zun","zuo"
    };

    // 常用高频二级字 / 现代目录名补充词典（GB2312 一级表之外的常见汉字）
    private static readonly Dictionary<char, string> ExtraCharPinyin = new()
    {
        ['哔'] = "bi", ['哩'] = "li", ['鑫'] = "xin", ['睿'] = "rui", ['梓'] = "zi",
        ['沐'] = "mu", ['岚'] = "lan", ['皓'] = "hao", ['宸'] = "chen", ['茗'] = "ming",
        ['淼'] = "miao", ['焱'] = "yan", ['垚'] = "yao", ['喆'] = "zhe", ['琪'] = "qi",
        ['琦'] = "qi", ['瑜'] = "yu", ['璇'] = "xuan", ['瑾'] = "jin", ['琛'] = "chen",
        ['曦'] = "xi", ['昊'] = "hao", ['煜'] = "yu", ['炫'] = "xuan", ['翊'] = "yi",
        ['奕'] = "yi", ['晗'] = "han", ['昕'] = "xin", ['晟'] = "sheng", ['曜'] = "yao",
        ['骁'] = "xiao", ['骐'] = "qi", ['骥'] = "ji", ['鲲'] = "kun", ['喵'] = "miao",
        ['哒'] = "da", ['哟'] = "yo", ['呗'] = "bei", ['嘞'] = "lei", ['喽'] = "lou",
        ['咔'] = "ka", ['咚'] = "dong", ['嗯'] = "en", ['噢'] = "o", ['咦'] = "yi",
        ['囧'] = "jiong", ['尬'] = "ga", ['氪'] = "ke", ['撸'] = "lu", ['怼'] = "dui",
        ['飒'] = "sa", ['飙'] = "biao", ['麒'] = "qi", ['琥'] = "hu", ['珀'] = "po",
        ['翡'] = "fei", ['巅'] = "dian", ['穹'] = "qiong", ['砚'] = "yan", ['笺'] = "jian",
        ['扉'] = "fei", ['棂'] = "ling", ['檐'] = "yan", ['斋'] = "zhai", ['麓'] = "lu",
        ['汀'] = "ting", ['汐'] = "xi", ['澜'] = "lan", ['澈'] = "che", ['泓'] = "hong",
        ['洵'] = "xun", ['涧'] = "jian", ['霏'] = "fei", ['霁'] = "ji", ['霭'] = "ai",
        ['霆'] = "ting", ['筠'] = "yun", ['筱'] = "xiao", ['笙'] = "sheng", ['筝'] = "zheng",
        ['箫'] = "xiao", ['柚'] = "you", ['柠'] = "ning", ['檬'] = "meng", ['樱'] = "ying",
        ['莓'] = "mei", ['榛'] = "zhen", ['芙'] = "fu", ['薇'] = "wei", ['蔷'] = "qiang",
        ['茉'] = "mo", ['菡'] = "han", ['萏'] = "dan", ['萱'] = "xuan", ['芷'] = "zhi",
        ['荟'] = "hui", ['萃'] = "cui", ['菁'] = "jing", ['萤'] = "ying", ['鹭'] = "lu",
        ['鸢'] = "yuan", ['豚'] = "tun", ['獭'] = "ta", ['鲨'] = "sha", ['鳄'] = "e",
        ['蟒'] = "mang", ['蜥'] = "xi", ['蜴'] = "yi", ['钛'] = "tai", ['铂'] = "bo",
        ['锂'] = "li", ['幂'] = "mi", ['熵'] = "shang", ['阈'] = "yu", ['啰'] = "luo",
        ['嗦'] = "suo", ['吐'] = "tu", ['姬'] = "ji", ['佬'] = "lao", ['糗'] = "qiu",
        ['帧'] = "zhen", ['萌'] = "meng", ['魅'] = "mei", ['麟'] = "lin"
    };

    static PinyinMatcher()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gb2312 = Encoding.GetEncoding("GB2312");
    }

    public static bool IsMatch(string targetText, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (string.IsNullOrEmpty(targetText)) return false;

        // 支持空格分隔多词（如 "notes sjms"）以及正反斜杠统一（如 "docs/design" / "hssbc/doc"）
        var normTarget = targetText.Replace('/', '\\');
        var tokens = query.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return true;

        string? fullPinyin = null;
        string? initialsWithSep = null;
        string? initialsCompact = null;

        foreach (var rawToken in tokens)
        {
            var token = rawToken.Replace('/', '\\').ToLowerInvariant();
            if (normTarget.Contains(token, StringComparison.OrdinalIgnoreCase))
                continue;

            var hasAsciiLetter = false;
            foreach (var ch in token)
            {
                if (ch is >= 'a' and <= 'z') { hasAsciiLetter = true; break; }
            }
            if (!hasAsciiLetter) return false;

            if (fullPinyin == null)
            {
                BuildPinyinKeys(normTarget, out fullPinyin, out initialsCompact, out initialsWithSep);
            }

            var matched = fullPinyin.Contains(token, StringComparison.Ordinal) ||
                          initialsWithSep!.Contains(token, StringComparison.Ordinal) ||
                          initialsCompact!.Contains(token, StringComparison.Ordinal);
            if (!matched) return false;
        }

        return true;
    }

    public static void BuildPinyinKeys(string text, out string fullPinyin, out string initials)
    {
        BuildPinyinKeys(text, out fullPinyin, out initials, out _);
    }

    private static void BuildPinyinKeys(string text, out string fullPinyin, out string initialsCompact, out string initialsWithSep)
    {
        var fullSb = new StringBuilder(text.Length * 3);
        var initCompactSb = new StringBuilder(text.Length);
        var initSepSb = new StringBuilder(text.Length);

        foreach (var ch in text)
        {
            if (ch < 128)
            {
                var lower = ch == '/' ? '\\' : char.ToLowerInvariant(ch);
                fullSb.Append(lower);
                if (char.IsLetterOrDigit(lower))
                {
                    initCompactSb.Append(lower);
                    initSepSb.Append(lower);
                }
                else if (lower == '\\')
                {
                    initSepSb.Append('\\');
                }
                continue;
            }

            var py = CharToPinyin(ch);
            if (!string.IsNullOrEmpty(py))
            {
                fullSb.Append(py);
                initCompactSb.Append(py[0]);
                initSepSb.Append(py[0]);
            }
        }

        fullPinyin = fullSb.ToString();
        initialsCompact = initCompactSb.ToString();
        initialsWithSep = initSepSb.ToString();
    }

    private static string? CharToPinyin(char ch)
    {
        if (ExtraCharPinyin.TryGetValue(ch, out var extra))
            return extra;

        var bytes = Gb2312.GetBytes(new[] { ch });
        if (bytes.Length != 2) return null;

        int code = bytes[0] * 256 + bytes[1] - 65536;
        if (code < -20319 || code > -10247) return null;

        // 二分查找所属拼音区间
        int lo = 0, hi = PyValues.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (PyValues[mid] <= code) lo = mid + 1;
            else hi = mid - 1;
        }
        return hi >= 0 ? PyNames[hi] : null;
    }
}
