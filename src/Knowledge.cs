using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace GeekCleaner
{
    /// <summary>
    /// 程序功能识别和重要级别判断。
    /// 规则按顺序匹配“名称 | 发布者 | 主程序文件名 | 安装目录”，第一条命中的给出分类和功能说明；
    /// 都不命中时用主程序文件的“文件说明”（FileDescription）作为功能说明。
    /// </summary>
    static class Knowledge
    {
        public static readonly string[] LevelNames = { L.T("不要删"), L.T("常用"), L.T("一般"), L.T("长期不用") };

        // ---------------- 用途：把细分类归成十类，供筛选；用户改过的优先 ----------------

        public static readonly string[] Groups = { "办公学习", "聊天会议", "影音创作", "游戏", "上网下载", "开发", "工具", "安全", "系统和驱动", "其他" };
        static readonly KeyValuePair<Regex, string>[] map = {
            G("安全", "安全"), G("系统清理|磁盘工具|压缩|效率|桌面美化|输入法|辅助|AI 助手|金融|购物", "工具"), G("运行库|驱动|系统|硬件|打印", "系统和驱动"),
            G("开发|数据库|终端|虚拟机", "开发"), G("游戏|模拟器", "游戏"), G("通讯|会议|社交", "聊天会议"), G("影音|视频|音频|录屏|图像|绘图|素材|动画", "影音创作"),
            G("办公|PDF|笔记|文献|写作|排版|学习|翻译|统计", "办公学习"), G("浏览器|下载|网盘|云盘|代理|传输|远程", "上网下载")
        };
        static readonly KeyValuePair<Regex, string>[] byName = {
            G("杀毒|安全卫士|防火墙|antivirus", "安全"), G("截图|录屏|剪辑|视频|音乐|播放器|图片|照片|photo|video|audio|player", "影音创作"),
            G("PDF|笔记|文档|词典|翻译|阅读|office|note", "办公学习"), G("浏览器|下载|网盘|browser|download", "上网下载"),
            G("聊天|会议|meeting|chat", "聊天会议"), G("驱动|运行库|driver|runtime|redistributable", "系统和驱动"), G("清理|压缩|转换|工具|管理器|tool|clean|convert|zip", "工具")
        };
        static KeyValuePair<Regex, string> G(string re, string g) { return new KeyValuePair<Regex, string>(new Regex(re, RegexOptions.IgnoreCase), g); }

        /// <summary>用途在程序内部和设置文件里一律用中文，显示时才翻译。</summary>
        public static string Show(string s) { return L.T(s); }

        static Dictionary<string, string> own;
        static string OwnFile { get { return Path.Combine(Util.DataRoot, "categories.txt"); } }
        static string OwnKey(AppEntry a) { return (a.KeyName ?? a.PackageFullName ?? a.InstallLocation ?? "") + "|" + a.Name; }

        static Dictionary<string, string> Own()
        {
            if (own != null) return own;
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(OwnFile))
                    foreach (string l in File.ReadAllLines(OwnFile, System.Text.Encoding.UTF8)) { string[] p = l.Split('\t'); if (p.Length == 2) d[p[0]] = p[1]; }
            }
            catch { }
            return own = d;
        }

        public static string GroupOf(AppEntry a)
        {
            string g;
            if (Own().TryGetValue(OwnKey(a), out g)) return g;
            foreach (var m in map) if (m.Key.IsMatch(a.Category)) return m.Value;
            foreach (var m in byName) if (m.Key.IsMatch(a.Name + " " + a.Function)) return m.Value;     // 没有规则的程序，看名称和说明
            return "其他";     //KEEP
        }

        public static void SetGroup(AppEntry a, string g)
        {
            Own()[OwnKey(a)] = g;
            try
            {
                Directory.CreateDirectory(Util.DataRoot);
                File.WriteAllText(OwnFile, string.Concat(own.Select(k => k.Key + "\t" + k.Value + "\r\n")), System.Text.Encoding.UTF8);
            }
            catch { }
        }

        class Rule
        {
            public Regex Re;
            public string Cat, Func;
            public int Floor = -1;   // 重要级别下限（0 = 核心），-1 表示不限
        }

        static readonly List<Rule> rules = new List<Rule>();

        static void R(string pattern, string cat, string func) { R(pattern, cat, func, -1); }
        static void R(string pattern, string cat, string func, int floor)
        {
            rules.Add(new Rule { Re = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), Cat = cat, Func = func, Floor = floor });
        }

        static Knowledge()
        {
            // ---- 系统、驱动、运行库：其他程序依赖，勿删 ----
            R(@"visual c\+\+|vc_?redist|redistributable|microsoft \.net|\.net (framework|runtime|desktop)|asp\.net core|windows desktop runtime|directx|xna framework|openal|physx|vulkan run|java\(tm\)|java \d|\bjre\b|\bjdk\b|webview2|edge webview|microsoft update health|windows sdk|windows app ?runtime|vcpp|msvc", "运行库", "其他程序运行所需的公共组件", 0);
            R(@"nvidia|geforce", "显卡驱动", "NVIDIA 显卡驱动及其配套组件（显示、音频、控制面板）", 0);
            R(@"\bamd\b|radeon|advanced micro devices", "显卡/芯片驱动", "AMD 显卡或芯片组驱动", 0);
            R(@"\bintel\b", "芯片/硬件驱动", "Intel 芯片组、显卡、网卡、蓝牙或管理引擎驱动", 0);
            R(@"realtek|瑞昱", "声卡/网卡驱动", "Realtek 声卡或网卡驱动", 0);
            R(@"\bdriver\b|驱动|chipset|firmware|固件|synaptics|\belan\b|goodix|qualcomm|mediatek|broadcom|killer (network|performance|wireless|control)", "硬件驱动", "硬件设备驱动程序", 0);
            R(@"windows defender|microsoft defender|windows security", "安全防护", "Windows 自带的杀毒和安全防护", 0);
            R(@"火绒|huorong|360安全|360 total|360se|360杀毒|kaspersky|卡巴斯基|\beset\b|norton|mcafee|avast|avg |bitdefender|malwarebytes|腾讯电脑管家|qqpcmgr|金山毒霸", "安全防护", "杀毒 / 安全防护软件（实时保护电脑）", 0);
            R(@"输入法|\bime\b|sogou ?pinyin|搜狗拼音|rime|小狼毫|手心输入|百度输入", "输入法", "中文输入法", 0);
            R(@"bonjour|microsoft gameinput|gaming services|xbox (identity|game bar)|windows subsystem for linux|\bwsl\b|hyper-v|virtualbox guest", "系统组件", "Windows 系统功能或其他软件依赖的系统服务", 0);
            R(@"onedrive", "云盘同步", "微软 OneDrive 云盘，同步文件到云端");

            // ---- 游戏平台与游戏 ----
            R(@"^steam \||steam client", "游戏平台", "Steam 游戏平台客户端（管理、下载、启动 Steam 游戏）", 1);
            R(@"epic games launcher|epicgameslauncher", "游戏平台", "Epic 游戏平台客户端", 1);
            R(@"wegame", "游戏平台", "腾讯 WeGame 游戏平台", 1);
            R(@"battle\.net|blizzard", "游戏平台", "暴雪 Battle.net 游戏平台", 1);
            R(@"ea app|ea desktop|origin\b|electronic arts", "游戏平台", "EA 游戏平台（EA App / Origin）", 1);
            R(@"ubisoft connect|uplay", "游戏平台", "育碧 Ubisoft Connect 游戏平台", 1);
            R(@"gog galaxy", "游戏平台", "GOG Galaxy 游戏平台", 1);
            R(@"米哈游启动器|hoyoplay|对战平台|鸿图|htplatform|竞界|topora2|浩方|11对战|网易游戏中心|\btgp\b", "游戏平台", "游戏启动 / 联机对战平台");
            R(@"mihoyo|米哈游|hoyoverse|崩坏|原神|星穹铁道|绝区零|蓝色星原|browndust|neowiz|westwood|yuri's revenge|red alert|红警|\bra2|ra2game|yr\d{6,}|gamemd|英雄联盟|league of legends|穿越火线|\bcf\b|地下城与勇士|王者荣耀|和平精英|无畏契约|valorant|minecraft|我的世界|贪吃蛇|snake", "游戏", "游戏");
            R(@"azurlaneautoscript|\balas\b|maa\b|maaassistant|脚本助手|game ?assist", "游戏辅助", "游戏自动化脚本 / 辅助工具");
            R(@"wallpaper engine", "桌面美化", "Wallpaper Engine 动态壁纸（Steam 软件）");
            R(@"mumu|bluestacks|雷电模拟器|ldplayer|夜神|\bnox\b|逍遥模拟器|memu", "安卓模拟器", "在电脑上运行安卓手机应用和手游");
            R(@"加速器|uu ?加速|迅游|雷神加速|奇游|biubiu|nn加速|网易uu|番茄加速", "游戏加速", "游戏网络加速器（降低延迟、访问海外服务器）");
            R(@"razer|雷蛇|logitech g|g hub|lghub|steelseries|corsair|icue|roccat|hyperx|armoury crate|asus|rog |msi center|dragon center|alienware|lenovo legion|legion toolkit|拯救者|omen gaming|omen command", "外设/硬件工具", "鼠标、键盘、耳机灯光宏设置或主机厂商控制中心");

            // ---- 浏览器、通讯、办公 ----
            R(@"google chrome|chromium|microsoft edge|firefox|brave|opera|vivaldi|360安全浏览器|360极速|qq浏览器|qqbrowser|搜狗浏览器|2345浏览器|uc浏览器|arc browser", "浏览器", "上网浏览器", 1);
            R(@"微信|wechat|weixin", "通讯社交", "微信电脑版（聊天、文件传输）", 1);
            R(@"\bqq\b|腾讯qq|qqnt|\btim\b", "通讯社交", "腾讯 QQ / TIM 聊天");
            R(@"钉钉|dingtalk", "通讯办公", "钉钉（企业通讯、考勤、会议）");
            R(@"飞书|feishu|lark", "通讯办公", "飞书（企业通讯、文档、会议）");
            R(@"企业微信|wxwork|wecom", "通讯办公", "企业微信");
            R(@"telegram|discord|slack|whatsapp|\bline\b|skype|\bsignal\b|kakaotalk", "通讯社交", "即时通讯 / 社群聊天");
            R(@"腾讯会议|wemeet|tencentmeeting|zoom|microsoft teams|\bteams\b|webex|voov", "视频会议", "在线视频会议");
            R(@"microsoft office|microsoft 365|office 16|microsoft (word|excel|powerpoint|outlook|visio|project)", "办公", "微软 Office 办公套件（文档、表格、演示）", 1);
            R(@"wps|金山办公|kingsoft office", "办公", "WPS Office 办公套件");
            R(@"libreoffice|openoffice", "办公", "开源办公套件");
            R(@"adobe acrobat|acrobat reader|foxit|福昕|sumatra|pdf ?(xchange|element|expert|reader|编辑|阅读)|极速pdf|pdfgear|smallpdf", "PDF 工具", "阅读或编辑 PDF 文档");
            R(@"zotero|mendeley|endnote|知网研学|cajviewer|caj", "文献管理", "学术文献阅读与管理");
            R(@"notion|obsidian|typora|evernote|印象笔记|有道云笔记|youdao note|logseq|joplin|marktext|onenote", "笔记", "笔记与知识管理");
            R(@"有道词典|youdao dict|欧路|eudic|deepl|金山词霸|translator|翻译", "翻译词典", "翻译与查词");
            R(@"xmind|mindmanager|幕布|processon|drawio|draw\.io", "思维导图/绘图", "思维导图、流程图绘制");

            // ---- 开发与科研 ----
            R(@"visual studio code|vscode|\bcursor\b|windsurf", "开发工具", "代码编辑器", 1);
            R(@"visual studio (community|professional|enterprise|build tools|installer|\d)", "开发工具", "微软 Visual Studio 集成开发环境", 1);
            R(@"jetbrains|pycharm|intellij|webstorm|clion|rider|goland|datagrip|android studio", "开发工具", "JetBrains / Android 集成开发环境", 1);
            R(@"\bgit\b|github desktop|sourcetree|tortoisegit|tortoisesvn|gitkraken", "开发工具", "代码版本管理");
            R(@"python|anaconda|miniconda|conda", "开发工具", "Python 编程环境 / 科学计算发行版", 1);
            R(@"node\.?js|\bnvm\b|yarn|pnpm|deno|bun\b", "开发工具", "JavaScript 运行环境与包管理");
            R(@"docker|podman|kubernetes|minikube|vagrant", "开发工具", "容器与开发环境虚拟化");
            R(@"cmake|mingw|msys2|cygwin|llvm|clang|golang|\bgo programming|\brust\b|rustup|\bruby\b|\bperl\b|strawberry perl|\bphp\b|dotnet sdk|\.net sdk", "开发工具", "编程语言工具链");
            R(@"mysql|postgresql|mongodb|redis|sqlite|navicat|dbeaver|heidisql|sql server", "数据库", "数据库服务或数据库管理工具");
            R(@"postman|apifox|insomnia|fiddler|wireshark|charles proxy|^charles\b(?! milette)","开发工具", "接口调试 / 抓包分析");
            R(@"\brstudio\b|\br for windows\b|^r \d|\bstata\b|spss|\bsas\b|matlab|mathematica|maple|eviews|minitab|jmp", "统计/科研", "统计分析与科学计算");
            R(@"miktex|tex ?live|texstudio|texmaker|lyx|overleaf", "排版", "LaTeX 论文与公式排版");
            R(@"unity hub|unity \d|unreal|epic games.*engine|godot|cocos|blender|maya|3ds max|cinema 4d|houdini|substance|zbrush", "游戏开发/3D", "游戏引擎或三维建模动画软件");
            R(@"vmware|virtualbox|parallels|qemu|hyper-v manager", "虚拟机", "运行虚拟机");
            R(@"putty|xshell|xftp|winscp|filezilla|mobaxterm|termius|finalshell|securecrt|windows terminal", "远程/终端", "SSH 终端或文件传输");

            // ---- 影音图像 ----
            R(@"potplayer|vlc|mpc-hc|mpc-be|kmplayer|mpv|暴风影音|迅雷影音|恒星播放器|完美解码|kodi|plex", "影音播放", "视频播放器");
            R(@"网易云音乐|cloudmusic|qq音乐|qqmusic|酷狗|kugou|酷我|kuwo|spotify|foobar|musicbee|aimp|itunes|apple music", "影音播放", "音乐播放器");
            R(@"bilibili|哔哩哔哩|爱奇艺|iqiyi|腾讯视频|qqlive|优酷|youku|芒果tv|抖音|douyin|西瓜视频|快手", "影音播放", "在线视频客户端");
            R(@"obs studio|\bobs\b|bandicam|camtasia|ev录屏|oCam|sharex|snipaste|faststone capture|screen ?to ?gif|captura|screencut", "录屏截图", "屏幕录制或截图");
            R(@"premiere|after effects|davinci|达芬奇|剪映|jianying|capcut|vegas|final cut|会声会影|corel ?video|pr \d|快剪辑|必剪|handbrake|ffmpeg|格式工厂|format ?factory|shutter encoder", "视频编辑", "视频剪辑、特效或格式转换");
            R(@"photoshop|lightroom|illustrator|indesign|coreldraw|gimp|krita|paint\.net|affinity|clip studio|\bsai\b|美图秀秀|xnview|irfanview|honeyview|2345看图|imageglass|faststone image|acdsee|figma|sketch", "图像设计", "图片查看、编辑或平面设计");
            R(@"audacity|adobe audition|fl studio|ableton|cubase|reaper|cool ?edit|goldwave|voicemeeter|equalizer ?apo", "音频编辑", "音频录制、编辑或调音");
            R(@"live2d|spine|cubism|vroid|vtube|facerig|vseeface", "动画/虚拟形象", "二次元动画、Live2D 或虚拟主播工具");

            // ---- 下载、网盘、网络 ----
            R(@"迅雷|thunder|xunlei|idm|internet download manager|qbittorrent|utorrent|bitcomet|motrix|free download manager|aria2|neat download", "下载工具", "文件 / BT 下载");
            R(@"百度网盘|baidunetdisk|阿里云盘|aliyundrive|夸克|quark|123云盘|天翼云盘|115网盘|坚果云|nutstore|dropbox|google drive|icloud|\bmega\b", "网盘同步", "网盘客户端（上传下载、同步文件）");
            R(@"clash|v2ray|shadowsocks|ssr|trojan|nekoray|sing-box|wireguard|openvpn|pulse secure|ivanti|anyconnect|forticlient|globalprotect|easyconnect|vpn", "网络代理/VPN", "代理、VPN 或校园 / 公司远程接入");
            R(@"teamviewer|todesk|向日葵|sunlogin|anydesk|rustdesk|parsec|splashtop|远程桌面", "远程控制", "远程控制其他电脑");

            // ---- 系统工具 ----
            R(@"淘宝|taobao|阿里旺旺|aliwangwang|京东|拼多多|闲鱼|天猫", "购物", "电商购物 / 客服聊天客户端");
            R(@"小红书|xiaohongshu|微博|weibo|知乎|zhihu|豆瓣", "社交资讯", "社交与资讯内容平台");
            R(@"localsend|快传|airdroid|send anywhere|nearby share|附近共享", "文件传输", "在电脑、手机之间传文件");
            R(@"grammarly|languagetool|quillbot", "写作助手", "英文写作语法检查");
            R(@"officeplus", "办公", "微软 OfficePLUS 模板素材");
            R(@"antigravity|claude|codex|copilot|chatgpt|通义|豆包|kimi|deepseek|文心", "AI 助手", "AI 聊天 / 编程助手");
            R(@"github cli|\bgh\b|tex-fmt|latexindent", "开发工具", "命令行开发工具");
            R(@"\ scripts\b|archspec|pip\b", "开发工具", "Python 虚拟环境里的命令脚本（随环境一起管理，不要单独删）");
            R(@"vgmstream|repkg|assetstudio|uabea|\bunpack|解包", "素材工具", "游戏音频 / 资源解包工具");
            R(@"雷神|leigod|uu_agent|netease \ uu", "游戏加速", "游戏网络加速器（降低延迟、访问海外服务器）");
            R(@"flydigi|飞智|8bitdo|北通|betop", "外设/硬件工具", "游戏手柄设置工具");
            R(@"rivatuner|\brtss\b|图吧工具箱", "硬件检测", "硬件检测 / 帧率监控工具");
            R(@"pixpin|snipaste|截图", "录屏截图", "截图、贴图工具");
            R(@"小丸工具箱|maruko", "视频编辑", "视频压制 / 格式转换");
            R(@"megasync|pikpak", "网盘同步", "网盘客户端（上传下载、同步文件）");
            R(@"audiofix|speakerkeeper", "效率工具", "保持扬声器音频通道工作的小工具");
            R(@"compatibility fix database|兼容性", "系统组件", "Windows 应用兼容性修复数据", 0);
            R(@"^(照片|photos|copilot|计算器|calculator|记事本|notepad|画图|paint|microsoft store|时钟|clock|相机|camera|截图工具|snipping|邮件|mail|天气|weather|地图|maps|媒体播放器|media player|终端|terminal|录音机|sound recorder|便笺|sticky notes|手机连接|phone link|电影和电视|movies|groove|游戏栏|xbox)\b", "系统自带应用", "Windows 自带应用，可随时从微软商店重新安装");
            R(@"7-zip|7zip|winrar|bandizip|360压缩|好压|haozip|peazip|nanazip|快压", "压缩解压", "压缩包解压与打包", 1);
            R(@"everything|listary|wox|powertoys|utools|quicker|ditto|clipstack|keytapper|autohotkey|eartrumpet|translucenttb|startallback|explorerpatcher|rainmeter|fences|traffic monitor|lumatide|inputcycle", "效率工具", "系统增强 / 效率小工具");
            R(@"geek ?uninstaller|revo|iobit|ccleaner|dism\+\+|wise|腾讯柠檬|geekcleaner|spacesniffer|wiztree|treesize|windirstat", "系统清理", "卸载、清理或磁盘空间分析工具");
            R(@"crystaldisk|hwinfo|cpu-z|gpu-z|aida64|鲁大师|hwmonitor|msi afterburner|furmark|3dmark|occt|coretemp|throttlestop", "硬件检测", "硬件信息查看、跑分或监控");
            R(@"diskgenius|分区助手|aomei|easeus|macrium|acronis|norton ghost|一键ghost|ghost64|rufus|ventoy|ultraiso|daemon tools|imgburn|balena", "磁盘工具", "分区、备份、刻录或制作启动盘");
            R(@"edrawmax|亿图|visio", "绘图", "流程图与图表绘制");
            R(@"anki|mathtype|geogebra|desmos|wolfram", "学习工具", "学习、记忆或数学工具");
            R(@"智慧职教|超星|学习通|雨课堂|腾讯课堂|中国大学mooc|网易公开课|驾考", "学习工具", "在线课程学习");
            R(@"支付宝|alipay|网银|\bbank\b|银行|证券|同花顺|东方财富|通达信|大智慧|富途|老虎", "金融理财", "网银、证券或理财客户端");
            R(@"printer|打印|扫描|scanner|hp smart|canon|epson|\bbrother\b", "打印扫描", "打印机或扫描仪驱动与工具", 1);
            R(@"update|updater|更新|helper|助手|service|服务", "辅助组件", "其他程序的更新或后台辅助组件");
        }

        /// <summary>给程序判定分类、功能说明、重要级别。</summary>
        public static void Classify(AppEntry a)
        {
            string exeName = a.MainExe != null ? Path.GetFileNameWithoutExtension(a.MainExe) : "";
            string hay = a.Name + " | " + a.Publisher + " | " + exeName;
            Rule hit = null;

            // Steam 游戏：根据卸载项或安装位置识别
            bool steamGame = a.Launcher == "Steam" && a.AppId != null && a.AppId != "7";
            if (!steamGame && a.InstallLocation != null &&
                a.InstallLocation.IndexOf("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) >= 0) steamGame = true;

            if (steamGame && !Regex.IsMatch(a.Name, "wallpaper engine", RegexOptions.IgnoreCase))
            {
                a.Category = "游戏";     //KEEP
                a.Function = L.T("Steam 游戏");
            }
            else
            {
                foreach (var r in rules) if (r.Re.IsMatch(hay)) { hit = r; break; }
                if (hit != null) { a.Category = hit.Cat; a.Function = L.T(hit.Func); }
                else if (IsGameDir(a.InstallLocation))
                {
                    a.Category = "游戏";     //KEEP
                    a.Function = L.F("游戏{0}", (a.Description.Length > 0 && !Same(a.Description, a.Name) ? L.F("：{0}", a.Description) : ""));
                }
                else if (a.Kind == AppKind.Store)
                {
                    a.Category = "商店应用";     //KEEP
                    a.Function = L.F("微软商店应用{0}", (a.Description.Length > 0 ? L.F("：{0}", a.Description) : ""));
                }
                else
                {
                    a.Category = "其他";     //KEEP
                    a.Function = a.Description.Length > 0 && !Same(a.Description, a.Name) ? a.Description : GroupOf(a) != "其他" ? Show(GroupOf(a)) : L.T("用途未知");     //KEEP2
                }
                // 规则命中的是笼统描述时，补上程序自己的文件说明
                if (hit != null && a.Description.Length > 0 && !Same(a.Description, a.Name) && a.Description.Length <= 40 &&
                    (hit.Cat == "辅助组件" || hit.Cat == "硬件驱动" || hit.Cat == "外设/硬件工具" || hit.Cat == "游戏" || hit.Cat == "游戏平台"))
                    a.Function += L.F("：{0}", a.Description);
            }

            Rate(a, hit);
        }

        static bool Same(string x, string y)
        {
            return string.Equals((x ?? "").Trim(), (y ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static bool IsGameDir(string loc)
        {
            if (loc == null) return false;
            return Regex.IsMatch(loc, @"\\(games?|游戏|epic games|wegameapps|xboxgames|gog games|riot games|steamlibrary)\\", RegexOptions.IgnoreCase);
        }

        static void Rate(AppEntry a, Rule hit)
        {
            int lvl = 2;
            string why = L.T("普通程序，按使用情况决定是否保留");
            int floor = hit != null ? hit.Floor : -1;

            if (floor == 0)
            {
                lvl = 0;
                why = L.F("属于「{0}」，系统或其他程序依赖它，卸载可能导致硬件 / 软件工作异常", Show(a.Category));
            }
            else if (a.Category == "游戏平台" && HostsGames(a))
            {
                lvl = 0;
                why = L.T("本机还有游戏由它管理，卸载会连带让这些游戏无法启动（甚至被一并删除）");
            }
            else if (a.IdleDays >= 0 && a.IdleDays <= 30)
            {
                lvl = 1;
                why = L.F("最近一个月用过（{0}）", a.UsedText);
            }
            else if (floor == 1)
            {
                lvl = 1;
                why = L.F("「{0}」类常用基础软件", Show(a.Category));
            }

            // 长期不用的才降为“可清理”（核心类不降）
            if (lvl != 0 && (a.Advice == 1 || a.Advice == 2))
            {
                lvl = 3;
                why = a.AdviceWhy + (a.Size > 0 ? L.F("，占用 {0}", Util.FormatSize(a.Size)) : "");
            }
            a.Importance = lvl;
            a.ImportanceWhy = why;
        }

        static bool HostsGames(AppEntry a)
        {
            if (a.InstallLocation == null) return false;
            foreach (var o in Guard.KnownApps)
                if (o != a && o.InstallLocation != null && Util.IsUnder(o.InstallLocation, a.InstallLocation)) return true;
            if (a.Name.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0)
                return Guard.SteamLibraries().Any(l => Directory.Exists(Path.Combine(l, "steamapps", "common")) &&
                    Directory.EnumerateDirectories(Path.Combine(l, "steamapps", "common")).Any());
            return false;
        }
    }
}
