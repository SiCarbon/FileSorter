using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;

namespace FileSorter
{
    // =================================================================== 内核
    internal static class Core
    {
        public const string Unknown = "未分类";

        public class Rule
        {
            public string Name;
            public List<string> Keywords;
            public Rule(string name)
            {
                Name = name;
                Keywords = new List<string>();
            }
        }

        public class Finding
        {
            public string Subject = Unknown;
            public double Score;
            public string Confidence = "未识别";
            public string Evidence = "";
            public string Type = "其他";
        }

        public class OpResult
        {
            public string Src;
            public string Dst;
            public string Action;
            public string Status = "成功";
            public string Message = "";
        }

        private static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "$recycle.bin", "system volume information", "__pycache__", ".git", ".idea",
            ".vs", "node_modules", "归类日志", "已撤销"
        };

        private static readonly HashSet<string> SkipFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "desktop.ini", "thumbs.db", ".ds_store"
        };

        private static readonly string[][] TypeTable = new string[][]
        {
            new string[] { "答案", "参考答案,答案,解析,评分标准,评分细则,详解,阅卷" },
            new string[] { "试题", "试题,试卷,模拟,联考,检测,诊断,真题,考试,考生须知,答题卡,期中,期末,一模,二模" },
            new string[] { "笔记", "笔记,错题,思维导图,总结,梳理,提纲,手写,整理" },
            new string[] { "教材", "教材,课本,必修,选修,人教版,湘教版,部编版,外研版" },
            new string[] { "作业", "作业,练习,限时训练,课后,周练" }
        };

        // ---------------------------------------------------------- 规则

        public static float SystemScale()
        {
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                    return g.DpiX / 96f;
            }
            catch { return 1f; }
        }

        private static void AddRule(List<Rule> list, string name, string keywords)
        {
            var r = new Rule(name);
            foreach (var kw in keywords.Split(','))
            {
                string k = kw.Trim();
                if (k.Length > 0 && !r.Keywords.Contains(k)) r.Keywords.Add(k);
            }
            list.Add(r);
        }

        public static List<Rule> DefaultRules()
        {
            var list = new List<Rule>();
            AddRule(list, "语文", "语文,作文,文言文,古诗,默写,语言文字运用,现代文阅读,诗歌鉴赏,红楼梦,论语,小说阅读,散文,议论文");
            AddRule(list, "数学", "数学,函数,导数,圆锥曲线,数列,三角函数,立体几何,解析几何,向量,不等式,排列组合,概率,复数,集合,二项式,极坐标,参数方程");
            AddRule(list, "英语", "英语,English,听力,完形,七选五,语法填空,读后续写,应用文,阅读理解,词汇,续写,写作批改,听说");
            AddRule(list, "物理", "物理,力学,电磁,热力学,光学,动量,电场,磁场,机械波,牛顿,能量守恒,恒定电流,交变电流,圆周运动,万有引力,原子物理");
            AddRule(list, "化学", "化学,有机合成,无机,元素周期,电化学,水解,氧化还原,化学方程式,物质结构,实验,烃,卤素,溶液,反应原理");
            AddRule(list, "生物", "生物,细胞,遗传,光合,呼吸作用,生态系统,基因,蛋白质,酶,神经调节,免疫,种群,群落,发酵");
            AddRule(list, "政治", "政治,思想政治,经济生活,哲学,文化生活,法治,时政,矛盾,人大,政府,国际社会,价值观");
            AddRule(list, "历史", "历史,史料,朝代,编年,世界史,中国史,变法,革命,战争,王朝,民国,古代史,近代史,人物贡献,考点预测");
            AddRule(list, "地理", "地理,地图,气候,地形,洋流,等高线,区域,人口,城市化,农业区位,工业区位,地球运动,大气环流,地貌");
            AddRule(list, "技术", "技术,信息技术,通用技术,算法,python,编程,三视图,设计图,流程图,电路,数据结构");
            return list;
        }

        public static List<Rule> LoadRules(string path)
        {
            var list = new List<Rule>();
            try
            {
                if (File.Exists(path))
                {
                    foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        int idx = line.IndexOf('|');
                        if (idx <= 0) continue;
                        string name = line.Substring(0, idx).Trim();
                        if (name.Length == 0) continue;
                        var r = new Rule(name);
                        foreach (var kw in line.Substring(idx + 1).Split(new char[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string k = kw.Trim();
                            if (k.Length > 0 && !r.Keywords.Contains(k)) r.Keywords.Add(k);
                        }
                        list.Add(r);
                    }
                }
            }
            catch { }
            if (list.Count == 0)
            {
                list = DefaultRules();
                SaveRules(path, list);
            }
            return list;
        }

        public static void SaveRules(string path, List<Rule> rules)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 文件归类助手 规则表");
            sb.AppendLine("# 格式：科目|关键词1,关键词2");
            foreach (var r in rules)
                sb.AppendLine(r.Name + "|" + string.Join(",", r.Keywords.ToArray()));
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        // ---------------------------------------------------------- 识别

        private static void Bump(Dictionary<string, double> scores, string key, double v)
        {
            if (!scores.ContainsKey(key)) scores[key] = 0;
            scores[key] = scores[key] + v;
        }

        private static void Note(Dictionary<string, List<string>> evid, string key, string text)
        {
            if (!evid.ContainsKey(key)) evid[key] = new List<string>();
            if (!evid[key].Contains(text)) evid[key].Add(text);
        }

        private static int CountOf(string text, string sub)
        {
            if (sub.Length == 0) return 0;
            int count = 0, i = 0;
            while (true)
            {
                int p = text.IndexOf(sub, i, StringComparison.Ordinal);
                if (p < 0) break;
                count++;
                i = p + sub.Length;
            }
            return count;
        }

        public static Finding DetectSubject(string name, string folderText, string content, List<Rule> rules, bool ocrMode)
        {
            var f = new Finding();
            var scores = new Dictionary<string, double>();
            var evid = new Dictionary<string, List<string>>();

            string lname = (name ?? "").ToLowerInvariant();
            string lfolder = (folderText ?? "").ToLowerInvariant();
            string lcontent = content == null ? "" : content.ToLowerInvariant();

            foreach (var rule in rules)
            {
                foreach (var kw in rule.Keywords)
                {
                    if (kw.Length == 0) continue;
                    string k = kw.ToLowerInvariant();
                    double w = 10 + Math.Min(kw.Length, 4) * 1.5;
                    bool hit = false;

                    if (lname.IndexOf(k, StringComparison.Ordinal) >= 0)
                    {
                        Bump(scores, rule.Name, w + 2);
                        Note(evid, rule.Name, "文件名含「" + kw + "」");
                        hit = true;
                    }
                    else if (lfolder.Length > 0 && lfolder.IndexOf(k, StringComparison.Ordinal) >= 0)
                    {
                        Bump(scores, rule.Name, 6);
                        Note(evid, rule.Name, "文件夹含「" + kw + "」");
                        hit = true;
                    }

                    if (lcontent.Length > 0)
                    {
                        int c = Math.Min(CountOf(lcontent, k), 3);
                        if (c > 0)
                        {
                            Bump(scores, rule.Name, ocrMode ? Math.Min(1.0 * c, 3) : Math.Min(1.5 * c, 6));
                            if (!hit) Note(evid, rule.Name, "正文出现「" + kw + "」");
                        }
                        if (ocrMode && c > 0)
                        {
                            int pos = lcontent.IndexOf(k, StringComparison.Ordinal);
                            if (pos >= 0 && pos < 50)
                            {
                                Bump(scores, rule.Name, 4.5);
                                Note(evid, rule.Name, "开头写着「" + kw + "」");
                            }
                            else if (pos >= 0 && pos < 100)
                            {
                                Bump(scores, rule.Name, 2);
                                Note(evid, rule.Name, "前几行提到「" + kw + "」");
                            }
                        }
                    }
                }
            }

            if (lcontent.Length > 0)
            {
                int letters = 0;
                foreach (char ch in lcontent)
                    if (ch >= 'a' && ch <= 'z') letters++;
                if (letters > 200 && letters * 2 > lcontent.Length)
                {
                    Bump(scores, "英语", 9);
                    Note(evid, "英语", "正文以英文为主");
                }
            }

            if (scores.Count == 0) return f;

            var ranked = scores.OrderByDescending(x => x.Value).ToList();
            string best = ranked[0].Key;
            double bs = ranked[0].Value;
            string second = ranked.Count > 1 ? ranked[1].Key : "";
            double ss = ranked.Count > 1 ? ranked[1].Value : 0;

            string conf = ocrMode
                ? (bs >= 9 ? "高" : (bs >= 4 ? "中" : "低"))
                : (bs >= 12 ? "高" : (bs >= 6 ? "中" : "低"));
            if (ss >= 6 && bs - ss < 4)
            {
                conf = "中";
                if (!evid.ContainsKey(best)) evid[best] = new List<string>();
                evid[best].Insert(0, "与「" + second + "」接近，建议确认");
            }

            f.Subject = best;
            f.Score = bs;
            f.Confidence = conf;
            var list = evid.ContainsKey(best) ? evid[best] : new List<string>();
            f.Evidence = string.Join("；", list.Take(3).ToArray());
            return f;
        }

        public static string DetectType(string name)
        {
            string best = "其他";
            double bestScore = 0;
            foreach (var row in TypeTable)
            {
                double s = 0;
                foreach (var kw in row[1].Split(','))
                {
                    if (kw.Length > 0 && name.IndexOf(kw, StringComparison.Ordinal) >= 0)
                        s += 10 + Math.Min(kw.Length, 4) * 1.5;
                }
                if (s > bestScore)
                {
                    best = row[0];
                    bestScore = s;
                }
            }
            return best;
        }

        public static Finding ScanOne(FileInfo file, List<Rule> rules, bool useContent)
        {
            string folderText = file.Directory.Name;
            if (file.Directory.Parent != null) folderText += " " + file.Directory.Parent.Name;
            string name = Path.GetFileNameWithoutExtension(file.Name);
            Finding f = DetectSubject(name, folderText, "", rules, false);

            string ext = file.Extension.ToLowerInvariant();
            if (useContent && f.Score < 12 && (ext == ".docx" || ext == ".txt" || ext == ".md" || ext == ".csv"))
            {
                string content = ExtractText(file.FullName);
                if (content.Length > 0)
                {
                    Finding deeper = DetectSubject(name, folderText, content, rules, false);
                    if (deeper.Score > f.Score) f = deeper;
                }
            }

            if (useContent && OcrEnabled && f.Score < 12
                && (ext == ".pdf" || ext == ".jpg" || ext == ".jpeg" || ext == ".png"
                    || ext == ".bmp" || ext == ".webp"))
            {
                string ocr = OcrText(file);
                if (ocr.Length > 0)
                {
                    Finding deeper = DetectSubject(name, folderText, ocr, rules, true);
                    if (deeper.Score >= 4 && deeper.Score > f.Score)
                    {
                        deeper.Evidence = "图里看到：" + deeper.Evidence;
                        f = deeper;
                    }
                    if (DetectType(name) == "其他")
                    {
                        string head = ocr.Length > 120 ? ocr.Substring(0, 120) : ocr;
                        if (head.IndexOf("评分标准", StringComparison.Ordinal) >= 0
                            || head.IndexOf("参考答案", StringComparison.Ordinal) >= 0
                            || head.IndexOf("答案", StringComparison.Ordinal) >= 0)
                            f.Type = "答案";
                        else if (head.IndexOf("试题", StringComparison.Ordinal) >= 0
                            || head.IndexOf("试卷", StringComparison.Ordinal) >= 0)
                            f.Type = "试题";
                    }
                }
            }

            if (string.IsNullOrEmpty(f.Type) || f.Type == "其他") f.Type = DetectType(name);
            return f;
        }

        // ---------------------------------------------------------- 图片 / PDF 识别（Windows OCR）

        public static string OcrScriptPath = "";
        public static string OcrCacheDir = "";
        public static bool OcrEnabled = true;

        public static string OcrText(FileInfo file)
        {
            try
            {
                if (string.IsNullOrEmpty(OcrScriptPath) || !File.Exists(OcrScriptPath)) return "";
                string key = Hash(file.FullName + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks + "|v2");
                if (string.IsNullOrEmpty(OcrCacheDir)) return "";
                string cache = Path.Combine(OcrCacheDir, key + ".txt");
                if (File.Exists(cache))
                {
                    string cached = File.ReadAllText(cache, Encoding.UTF8);
                    return cached.StartsWith("ERR", StringComparison.Ordinal) ? "" : cached;
                }

                Directory.CreateDirectory(OcrCacheDir);
                string tmp = Path.Combine(OcrCacheDir, key + ".new");
                if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }

                var psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + OcrScriptPath
                                + "\" -Path \"" + file.FullName + "\" -OutFile \"" + tmp + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;

                using (var p = Process.Start(psi))
                {
                    if (!p.WaitForExit(60000))
                    {
                        try { p.Kill(); } catch { }
                        return "";
                    }
                }

                if (!File.Exists(tmp)) return "";
                string text = File.ReadAllText(tmp, Encoding.UTF8);
                try { File.Delete(tmp); } catch { }
                text = Regex.Replace(text, "\\s+", " ").Trim();
                // Windows OCR 会在汉字之间插空格，去掉后再匹配关键词
                text = Regex.Replace(text, "(?<=[\\u4e00-\\u9fa5])\\s+(?=[\\u4e00-\\u9fa5])", "");
                if (text.Length > 6000) text = text.Substring(0, 6000);
                File.WriteAllText(cache, text, new UTF8Encoding(false));
                return text;
            }
            catch { return ""; }
        }

        private static string Hash(string s)
        {
            using (var md5 = MD5.Create())
            {
                byte[] b = md5.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                foreach (byte x in b) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        // ---------------------------------------------------------- 英语词库 / 翻译

        public static string DictPath = "";
        private static Dictionary<string, string[]> _dict;
        private static readonly object DictLock = new object();

        public static bool LoadDict()
        {
            if (_dict != null) return true;
            lock (DictLock)
            {
                if (_dict != null) return true;
                if (string.IsNullOrEmpty(DictPath) || !File.Exists(DictPath)) return false;
                var d = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadLines(DictPath, Encoding.UTF8))
                {
                    string[] p = line.Split('\t');
                    if (p.Length < 3 || p[0].Length == 0) continue;
                    string tag = p.Length > 3 ? p[3] : "";
                    d[p[0]] = new string[] { p[1], p[2], tag };
                }
                _dict = d;
                return true;
            }
        }

        public static int DictCount()
        {
            if (_dict == null && !LoadDict()) return 0;
            return _dict.Count;
        }

        private static string TagText(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return "";
            var map = new Dictionary<string, string>();
            map["zk"] = "中考"; map["gk"] = "高考"; map["cet4"] = "四级"; map["cet6"] = "六级";
            map["ky"] = "考研"; map["toefl"] = "托福"; map["ielts"] = "雅思"; map["gre"] = "GRE";
            var sb = new StringBuilder();
            foreach (string t in tag.Split(' '))
            {
                if (map.ContainsKey(t))
                {
                    if (sb.Length > 0) sb.Append("/");
                    sb.Append(map[t]);
                }
            }
            return sb.ToString();
        }

        private static string[] LookupRaw(string word)
        {
            if (_dict == null) return null;
            string[] v;
            if (_dict.TryGetValue(word, out v)) return v;

            string w = word.ToLowerInvariant();
            var tries = new List<string>();
            if (w.EndsWith("ies") && w.Length > 4) tries.Add(w.Substring(0, w.Length - 3) + "y");
            if (w.EndsWith("es") && w.Length > 3) tries.Add(w.Substring(0, w.Length - 2));
            if (w.EndsWith("s") && w.Length > 2) tries.Add(w.Substring(0, w.Length - 1));
            if (w.EndsWith("ied") && w.Length > 4) tries.Add(w.Substring(0, w.Length - 3) + "y");
            if (w.EndsWith("ed") && w.Length > 3)
            {
                tries.Add(w.Substring(0, w.Length - 2));
                tries.Add(w.Substring(0, w.Length - 1));
                if (w.Length > 4) tries.Add(w.Substring(0, w.Length - 3));
            }
            if (w.EndsWith("ing") && w.Length > 4)
            {
                tries.Add(w.Substring(0, w.Length - 3));
                tries.Add(w.Substring(0, w.Length - 3) + "e");
                if (w.Length > 5) tries.Add(w.Substring(0, w.Length - 4));
            }
            if (w.EndsWith("ly") && w.Length > 3) tries.Add(w.Substring(0, w.Length - 2));
            foreach (string t in tries)
            {
                if (_dict.TryGetValue(t, out v)) return v;
            }
            return null;
        }

        public static string Lookup(string word)
        {
            if (_dict == null && !LoadDict()) return null;
            string[] v = LookupRaw(word);
            if (v == null) return null;
            string s = v[0].Length > 0 ? "[" + v[0] + "] " : "";
            s += v[1];
            string tag = TagText(v[2]);
            if (tag.Length > 0) s += "  〔" + tag + "〕";
            return s;
        }

        public static string GlossText(string text, out int total, out int found)
        {
            total = 0;
            found = 0;
            if (!LoadDict()) return "";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            foreach (Match m in Regex.Matches(text, "[A-Za-z][A-Za-z'\\-]{1,}"))
            {
                string w = m.Value;
                if (w.Length <= 1) continue;
                if (!seen.Add(w)) continue;
                total++;
                string meaning = Lookup(w);
                if (meaning == null) continue;
                found++;
                sb.AppendLine(w + "\t" + meaning);
            }
            return sb.ToString();
        }

        // OCR 出来的英文常被拆开（"fro m"）或大小写误判（"tO"），翻译前先修一遍
        public static string FixOcrEnglish(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (!LoadDict()) return text;
            var sb = new StringBuilder();
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string line in lines)
            {
                string[] parts = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                var outp = new List<string>();
                for (int i = 0; i < parts.Length; i++)
                {
                    string cur = parts[i];
                    if (i + 1 < parts.Length)
                    {
                        string nxt = parts[i + 1];
                        if ((cur.Length <= 2 || nxt.Length <= 2) && IsAsciiWord(cur) && IsAsciiWord(nxt))
                        {
                            string merged = cur + nxt;
                            if (LookupRaw(merged) != null && (nxt.Length == 1 || LookupRaw(nxt) == null || (!HasTag(nxt) && HasTag(merged))))
                            {
                                outp.Add(merged);
                                i++;
                                continue;
                            }
                        }
                    }
                    outp.Add(FixTokenCase(cur));
                }
                sb.AppendLine(string.Join(" ", outp.ToArray()));
            }
            return sb.ToString().Trim();
        }

        private static bool HasTag(string w)
        {
            string[] v = LookupRaw(w);
            return v != null && v.Length > 2 && !string.IsNullOrEmpty(v[2]);
        }

        private static bool IsAsciiWord(string s)
        {
            if (s.Length == 0) return false;
            foreach (char c in s)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
                if (!ok && c != '\'' && c != '-') return false;
            }
            return true;
        }

        private static string FixTokenCase(string w)
        {
            if (w.Length < 2 || w.Length > 5) return w;
            bool hasUpper = false;
            foreach (char c in w) if (c >= 'A' && c <= 'Z') hasUpper = true;
            if (hasUpper && w[0] >= 'a' && w[0] <= 'z')
            {
                string low = w.ToLowerInvariant();
                if (LookupRaw(low) != null) return low;
            }
            if (w[0] == 'l' && w.Length <= 3)
            {
                string alt = "I" + w.Substring(1);
                if (LookupRaw(alt) != null) return alt;
            }
            return w;
        }

        private static string JsonUnescape(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[i + 1];
                    if (n == 'u' && i + 5 < s.Length)
                    {
                        try { sb.Append((char)Convert.ToInt32(s.Substring(i + 2, 4), 16)); }
                        catch { }
                        i += 5;
                    }
                    else if (n == 'n') { sb.Append('\n'); i++; }
                    else if (n == 't') { sb.Append('\t'); i++; }
                    else if (n == 'r') { i++; }
                    else { sb.Append(n); i++; }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static List<string> SplitChunks(string text, int max)
        {
            var list = new List<string>();
            string norm = Regex.Replace(text.Replace("\r", ""), "[ \t]+", " ");
            foreach (string para in norm.Split('\n'))
            {
                string p = para.Trim();
                if (p.Length == 0) continue;
                if (p.Length <= max) { list.Add(p); continue; }

                string[] sentences = Regex.Split(p, "(?<=[.!?;:])\\s+");
                var sb = new StringBuilder();
                foreach (string s0 in sentences)
                {
                    string s = s0.Trim();
                    if (s.Length == 0) continue;
                    if (s.Length > max)
                    {
                        if (sb.Length > 0) { list.Add(sb.ToString()); sb.Length = 0; }
                        for (int i = 0; i < s.Length; i += max)
                            list.Add(s.Substring(i, Math.Min(max, s.Length - i)));
                        continue;
                    }
                    if (sb.Length + s.Length + 1 > max && sb.Length > 0)
                    {
                        list.Add(sb.ToString());
                        sb.Length = 0;
                    }
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(s);
                }
                if (sb.Length > 0) list.Add(sb.ToString());
            }
            return list;
        }

        public static string TranslateChunk(string en)
        {
            try
            {
                string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(en)
                             + "&langpair=en%7Czh-CN";
                string json = GetHtml(url, null, 20000);
                Match m = Regex.Match(json, "\"translatedText\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
                if (!m.Success) return null;
                string t = JsonUnescape(m.Groups[1].Value);
                if (t.IndexOf("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                if (t.IndexOf("QUERY LENGTH LIMIT", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                return t.Trim().Length == 0 ? null : t;
            }
            catch { return null; }
        }

        public static string TranslateText(string text, out string note)
        {
            note = "";
            if (text.Length > 20000)
            {
                text = text.Substring(0, 20000);
                note = "正文太长，只翻了前 2 万字符。";
            }
            var chunks = SplitChunks(text, 420);
            var sb = new StringBuilder();
            int failed = 0;
            int done = 0;
            foreach (string c in chunks)
            {
                string t = TranslateChunk(c);
                done++;
                if (t == null)
                {
                    failed++;
                    sb.AppendLine("[这段没翻成] " + c);
                }
                else sb.AppendLine(t);
                sb.AppendLine();
            }
            if (failed > 0)
                note += "有 " + failed + "/" + chunks.Count + " 段没翻成（免费接口限流），已保留英文原文。";
            return sb.ToString().Trim();
        }

        public static string ExtractText(string path)
        {
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".docx") return ExtractDocx(path);
                if (ext == ".txt" || ext == ".md" || ext == ".csv")
                {
                    using (var sr = new StreamReader(path, Encoding.UTF8, true))
                    {
                        char[] buf = new char[8000];
                        int n = sr.Read(buf, 0, buf.Length);
                        return new string(buf, 0, n);
                    }
                }
            }
            catch { }
            return "";
        }

        private static string ExtractDocx(string path)
        {
            try
            {
                using (var zip = ZipFile.OpenRead(path))
                {
                    var entry = zip.GetEntry("word/document.xml");
                    if (entry == null) return "";
                    using (var stream = entry.Open())
                    using (var sr = new StreamReader(stream, Encoding.UTF8))
                    {
                        string xml = sr.ReadToEnd();
                        if (xml.Length > 400000) xml = xml.Substring(0, 400000);
                        xml = xml.Replace("</w:p>", "\n");
                        string text = Regex.Replace(xml, "<[^>]+>", "");
                        text = text.Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">")
                                   .Replace("&quot;", "\"").Replace("&apos;", "'");
                        return text.Length > 8000 ? text.Substring(0, 8000) : text;
                    }
                }
            }
            catch { return ""; }
        }

        // ---------------------------------------------------------- 文件枚举

        public static List<FileInfo> EnumerateFiles(string src, bool recursive, string[] excludes)
        {
            var list = new List<FileInfo>();
            var excl = new List<string>();
            foreach (var e in excludes)
            {
                if (string.IsNullOrEmpty(e)) continue;
                try { excl.Add(Path.GetFullPath(e).TrimEnd('\\')); }
                catch { }
            }

            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(src));
            while (stack.Count > 0)
            {
                DirectoryInfo dir = stack.Pop();
                string full = dir.FullName.TrimEnd('\\');
                bool skip = false;
                foreach (var e in excl)
                    if (string.Equals(full, e, StringComparison.OrdinalIgnoreCase)) { skip = true; break; }
                if (skip) continue;

                FileInfo[] files;
                DirectoryInfo[] subs;
                try
                {
                    files = dir.GetFiles();
                    subs = dir.GetDirectories();
                }
                catch { continue; }

                foreach (var fi in files)
                {
                    if (fi.Name.StartsWith("~$") || fi.Name.StartsWith(".")) continue;
                    if (SkipFiles.Contains(fi.Name)) continue;
                    try
                    {
                        if ((fi.Attributes & FileAttributes.Hidden) == FileAttributes.Hidden) continue;
                    }
                    catch { }
                    list.Add(fi);
                }

                if (!recursive) continue;
                foreach (var di in subs)
                {
                    if (di.Name.StartsWith(".")) continue;
                    if (SkipDirs.Contains(di.Name)) continue;
                    stack.Push(di);
                }
            }
            return list;
        }

        // ---------------------------------------------------------- 执行

        public static string BuildTarget(string root, string subject, string type, string fileName, bool useType)
        {
            string dir = Path.Combine(root, subject);
            if (useType && !string.IsNullOrEmpty(type) && type != "其他") dir = Path.Combine(dir, type);
            return Path.Combine(dir, fileName);
        }

        public static string UniquePath(string dest)
        {
            if (!File.Exists(dest)) return dest;
            string dir = Path.GetDirectoryName(dest);
            string stem = Path.GetFileNameWithoutExtension(dest);
            string ext = Path.GetExtension(dest);
            for (int i = 2; i < 1000; i++)
            {
                string cand = Path.Combine(dir, stem + " (" + i + ")" + ext);
                if (!File.Exists(cand)) return cand;
            }
            return dest;
        }

        public static List<OpResult> Execute(List<KeyValuePair<string, string>> pairs, string action)
        {
            var results = new List<OpResult>();
            foreach (var pair in pairs)
            {
                var r = new OpResult();
                r.Src = pair.Key;
                r.Dst = pair.Value;
                r.Action = action;
                try
                {
                    var srcInfo = new FileInfo(pair.Key);
                    if (!srcInfo.Exists)
                    {
                        r.Status = "跳过";
                        r.Message = "源文件不存在";
                        results.Add(r);
                        continue;
                    }
                    var dstInfo = new FileInfo(pair.Value);
                    if (dstInfo.Exists && dstInfo.Length == srcInfo.Length)
                    {
                        r.Status = "跳过";
                        r.Message = "目标已有同名同大小文件";
                        results.Add(r);
                        continue;
                    }
                    string dir = Path.GetDirectoryName(pair.Value);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string final = UniquePath(pair.Value);
                    if (action == "move") File.Move(pair.Key, final);
                    else File.Copy(pair.Key, final, false);
                    r.Dst = final;
                }
                catch (Exception ex)
                {
                    r.Status = "失败";
                    r.Message = ex.Message;
                }
                results.Add(r);
            }
            return results;
        }

        private static string Csv(string s)
        {
            return "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        }

        public static string WriteLog(List<OpResult> results, string logDir)
        {
            var ok = results.Where(x => x.Status == "成功").ToList();
            if (ok.Count == 0) return null;
            Directory.CreateDirectory(logDir);
            string path = Path.Combine(logDir, "归类日志_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
            var sb = new StringBuilder();
            sb.AppendLine("时间,操作,原路径,新路径");
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            foreach (var r in ok)
            {
                sb.AppendLine(string.Join(",", new string[]
                {
                    Csv(stamp), Csv(r.Action == "move" ? "移动" : "复制"), Csv(r.Src), Csv(r.Dst)
                }));
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return path;
        }

        private static List<string> ParseCsv(string line)
        {
            var cols = new List<string>();
            var sb = new StringBuilder();
            bool inQuote = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (inQuote)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else inQuote = false;
                    }
                    else sb.Append(ch);
                }
                else
                {
                    if (ch == '"') inQuote = true;
                    else if (ch == ',') { cols.Add(sb.ToString()); sb.Length = 0; }
                    else sb.Append(ch);
                }
            }
            cols.Add(sb.ToString());
            return cols;
        }

        public static int[] UndoLog(string logPath)
        {
            int ok = 0, fail = 0;
            string[] lines;
            try { lines = File.ReadAllLines(logPath, Encoding.UTF8); }
            catch { return new int[] { 0, 0 }; }

            for (int i = lines.Length - 1; i >= 1; i--)
            {
                var cols = ParseCsv(lines[i]);
                if (cols.Count < 4) continue;
                string action = cols[1];
                string src = cols[2];
                string dst = cols[3];
                try
                {
                    if (action == "移动")
                    {
                        if (File.Exists(dst) && !File.Exists(src))
                        {
                            string dir = Path.GetDirectoryName(src);
                            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                            File.Move(dst, src);
                            ok++;
                        }
                        else fail++;
                    }
                    else
                    {
                        if (File.Exists(dst)) { File.Delete(dst); ok++; }
                        else fail++;
                    }
                }
                catch { fail++; }
            }

            try
            {
                string archive = Path.Combine(Path.GetDirectoryName(logPath), "已撤销");
                Directory.CreateDirectory(archive);
                string target = Path.Combine(archive, Path.GetFileName(logPath));
                if (File.Exists(target)) File.Delete(target);
                File.Move(logPath, target);
            }
            catch { }
            return new int[] { ok, fail };
        }

        // ---------------------------------------------------------- 联网搜索 / 下载

        public class SearchHit
        {
            public string Title = "";
            public string Link = "";
            public string Desc = "";
        }

        public class DownloadResult
        {
            public bool Ok;
            public string FilePath = "";
            public string Subject = "";
            public string Message = "";
        }

        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

        public static List<SearchHit> SearchBing(string query, int count)
        {
            var hits = new List<SearchHit>();
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            catch { }
            try
            {
                string url = "https://cn.bing.com/search?format=rss&count=" + count.ToString()
                             + "&q=" + Uri.EscapeDataString(query);
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = UserAgent;
                req.Timeout = 20000;
                req.ReadWriteTimeout = 20000;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var sr = new StreamReader(stream, Encoding.UTF8))
                {
                    string xml = sr.ReadToEnd();
                    var doc = new XmlDocument();
                    doc.LoadXml(xml);
                    XmlNodeList nodes = doc.SelectNodes("/rss/channel/item");
                    if (nodes != null)
                    {
                        foreach (XmlNode node in nodes)
                        {
                            var hit = new SearchHit();
                            XmlNode t = node.SelectSingleNode("title");
                            XmlNode l = node.SelectSingleNode("link");
                            XmlNode d = node.SelectSingleNode("description");
                            hit.Title = t == null ? "" : t.InnerText.Trim();
                            hit.Link = l == null ? "" : l.InnerText.Trim();
                            hit.Desc = d == null ? "" : d.InnerText.Trim();
                            if (hit.Title.Length > 0 && hit.Link.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                                hits.Add(hit);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                var err = new SearchHit();
                err.Title = "搜索失败：" + ex.Message;
                err.Link = "";
                err.Desc = "";
                hits.Add(err);
            }
            return hits;
        }

        // ---------------------------------------------------------- 试卷搜索（第一试卷网 / 教习网）

        public class PaperHit
        {
            public string Title = "";
            public string Url = "";
            public string Source = "";
            public bool Downloadable;
        }

        private static string GetHtml(string url, string referer, int timeoutMs)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            catch { }
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.Accept = "text/html,application/xhtml+xml,*/*;q=0.8";
            if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var s = resp.GetResponseStream())
            {
                byte[] bytes;
                using (var ms = new MemoryStream())
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    bytes = ms.ToArray();
                }
                Encoding enc = Encoding.UTF8;
                string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
                Match cm = Regex.Match(head, "charset\\s*=\\s*[\"']?([a-zA-Z0-9\\-]+)", RegexOptions.IgnoreCase);
                if (cm.Success)
                {
                    try { enc = Encoding.GetEncoding(cm.Groups[1].Value); }
                    catch { }
                }
                return enc.GetString(bytes);
            }
        }

        private static string StripTags(string s)
        {
            s = Regex.Replace(s, "<[^>]+>", " ");
            s = WebUtility.HtmlDecode(s);
            s = Regex.Replace(s, "\\s+", " ");
            return s.Trim();
        }

        private static string SjCode(string subject)
        {
            switch (subject)
            {
                case "语文": return "sjyw";
                case "英语": return "sjyy";
                case "物理": return "sjwl";
                case "化学": return "sjhx";
                case "生物": return "sjsw";
                case "政治": return "sjzz";
                case "历史": return "sjls";
                case "地理": return "sjdl";
                default: return "sjsx";
            }
        }

        public static List<PaperHit> SearchShijuan1(string subject, string kind, string year, string keyword)
        {
            var hits = new List<PaperHit>();
            string code = SjCode(subject);
            var cats = new List<string>();
            if (kind != "模拟卷") cats.Add(code + "gk");
            if (kind != "真题") cats.Add(code + "g3");

            var seen = new HashSet<string>();
            foreach (string cat in cats)
            {
                string html;
                try { html = GetHtml("https://www.shijuan1.com/a/" + cat + "/", null, 15000); }
                catch { continue; }

                var ms = Regex.Matches(html,
                    "<a[^>]+href=\"(/a/" + cat + "/\\d+\\.html)\"[^>]*>([\\s\\S]{0,140}?)</a>");
                foreach (Match m in ms)
                {
                    string href = m.Groups[1].Value;
                    string title = StripTags(m.Groups[2].Value);
                    if (title.Length < 6) continue;
                    if (!seen.Add(href)) continue;

                    if (!string.IsNullOrEmpty(year) && year != "不限"
                        && title.IndexOf(year, StringComparison.Ordinal) < 0) continue;
                    if (keyword.Length > 0
                        && title.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (keyword.Length == 0 && kind == "真题"
                        && title.IndexOf("浙江", StringComparison.Ordinal) < 0) continue;

                    var h = new PaperHit();
                    h.Title = title;
                    h.Url = "https://www.shijuan1.com" + href;
                    h.Source = "第一试卷网";
                    h.Downloadable = true;
                    hits.Add(h);
                }
            }

            hits.Sort(delegate(PaperHit a, PaperHit b)
            {
                int za = a.Title.IndexOf("浙江") >= 0 ? 0 : 1;
                int zb = b.Title.IndexOf("浙江") >= 0 ? 0 : 1;
                if (za != zb) return za - zb;
                return string.Compare(b.Title, a.Title, StringComparison.Ordinal);
            });
            return hits;
        }

        public static List<PaperHit> SearchJiaoxi(string subject, string kind, string year, string keyword)
        {
            var hits = new List<PaperHit>();
            string q;
            if (!string.IsNullOrEmpty(year) && year != "不限")
                q = "浙江" + year + "高考" + subject;
            else
                q = "浙江高考" + subject;
            if (kind == "真题") q += "真题";
            else if (kind == "模拟卷") q += "模拟卷";
            if (keyword.Length > 0) q += keyword;

            string html;
            try
            {
                html = GetHtml("https://www.51jiaoxi.com/search?keyword=" + Uri.EscapeDataString(q), null, 15000);
            }
            catch { return hits; }

            var ms = Regex.Matches(html,
                "<a[^>]+href=\"(/(?:album|doc)-\\d+\\.html)\"[^>]*>([\\s\\S]{0,180}?)</a>");
            var seen = new HashSet<string>();
            foreach (Match m in ms)
            {
                string href = m.Groups[1].Value;
                string title = StripTags(m.Groups[2].Value);
                title = Regex.Replace(title, "\\s*\\[共\\d+份\\]\\s*", "");
                if (title.Length < 6) continue;
                if (!seen.Add(href)) continue;

                var h = new PaperHit();
                h.Title = title;
                h.Url = "https://www.51jiaoxi.com" + href;
                h.Source = "教习网";
                h.Downloadable = false;
                hits.Add(h);
                if (hits.Count >= 20) break;
            }
            return hits;
        }

        public static string ResolveDownloadLink(string pageUrl, out string pageTitle)
        {
            pageTitle = "";
            string html = GetHtml(pageUrl, null, 20000);
            Match t = Regex.Match(html, "<title>([\\s\\S]*?)</title>", RegexOptions.IgnoreCase);
            if (t.Success) pageTitle = StripTags(t.Groups[1].Value);

            var ms = Regex.Matches(html, "href=\"([^\"]+)\"");
            foreach (Match m in ms)
            {
                string href = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (href.Length < 4) continue;
                bool isFile = href.IndexOf("uploads/soft/", StringComparison.OrdinalIgnoreCase) >= 0
                              || Regex.IsMatch(href, "\\.(pdf|docx?|rar|zip|7z)(\\?|$)", RegexOptions.IgnoreCase);
                if (!isFile) continue;
                if (href.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return href;
                if (href.StartsWith("/")) return "https://www.shijuan1.com" + href;
                return "https://www.shijuan1.com/" + href;
            }
            return "";
        }

        private static string CleanPaperName(string title)
        {
            title = Regex.Replace(title, "[_|—].*(第一试卷网|教习网|学科网|21世纪教育网).*$", "");
            foreach (char c in Path.GetInvalidFileNameChars())
                title = title.Replace(c, '_');
            title = Regex.Replace(title, "\\s+", " ").Trim();
            if (title.Length > 80) title = title.Substring(0, 80);
            return title.Length == 0 ? "下载的试卷" : title;
        }

        public static Action<long> DownloadProgress;

        private static void DownloadToFile(string url, string referer, string path)
        {
            long total = -1;
            try
            {
                var probe = (HttpWebRequest)WebRequest.Create(url);
                probe.UserAgent = UserAgent;
                probe.Referer = referer;
                probe.Timeout = 20000;
                probe.ReadWriteTimeout = 20000;
                probe.AddRange(0, 0);
                using (var pr = (HttpWebResponse)probe.GetResponse())
                {
                    string cr = pr.Headers["Content-Range"];
                    if (!string.IsNullOrEmpty(cr))
                    {
                        Match m = Regex.Match(cr, "/(\\d+)");
                        if (m.Success) long.TryParse(m.Groups[1].Value, out total);
                    }
                    else if (pr.StatusCode == HttpStatusCode.OK && pr.ContentLength > 0)
                        total = pr.ContentLength;
                }
            }
            catch { total = -1; }

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                long pos = 0;
                long lastReport = 0;
                const int chunk = 262144;
                while (total < 0 || pos < total)
                {
                    long end = total < 0 ? -1 : Math.Min(pos + chunk - 1, total - 1);
                    bool done = false;
                    Exception last = null;
                    for (int attempt = 0; attempt < 3 && !done; attempt++)
                    {
                        try
                        {
                            var req = (HttpWebRequest)WebRequest.Create(url);
                            req.UserAgent = UserAgent;
                            req.Referer = referer;
                            req.Timeout = 180000;
                            req.ReadWriteTimeout = 180000;
                            if (end >= 0) req.AddRange(pos, end);
                            using (var resp = (HttpWebResponse)req.GetResponse())
                            using (var s = resp.GetResponseStream())
                            {
                                byte[] buf = new byte[16384];
                                int n;
                                long got = 0;
                                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                                {
                                    fs.Write(buf, 0, n);
                                    got += n;
                                    if (DownloadProgress != null && pos + got - lastReport >= 65536)
                                    {
                                        lastReport = pos + got;
                                        try { DownloadProgress(pos + got); }
                                        catch { }
                                    }
                                }
                                fs.Flush();
                                if (end < 0) { done = true; break; }
                                if (got == end - pos + 1) { pos += got; done = true; }
                                else
                                {
                                    try { fs.SetLength(pos); } catch { }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            last = ex;
                            try { fs.SetLength(pos); } catch { }
                        }
                    }
                    if (!done) throw new Exception("网络不稳定，下载中断了" + (last == null ? "。" : "：" + last.Message));
                    if (end < 0) break;
                }
            }
        }

        public static DownloadResult DownloadPaper(PaperHit hit, string saveDir, string dstRoot,
                                                  List<Rule> rules, bool autoClassify, bool useType)
        {
            var r = new DownloadResult();
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            catch { }

            try
            {
                string fileUrl = hit.Url;
                string title = hit.Title;
                string referer = hit.Url;

                bool direct = fileUrl.IndexOf("/uploads/soft/", StringComparison.OrdinalIgnoreCase) >= 0
                              || Regex.IsMatch(fileUrl, "\\.(pdf|docx?|rar|zip|7z)(\\?|$)", RegexOptions.IgnoreCase);
                if (!direct)
                {
                    string pageTitle;
                    string found = ResolveDownloadLink(fileUrl, out pageTitle);
                    if (found.Length == 0)
                    {
                        r.Message = "这个页面没有可以直接下载的文件（多半要登录或开通会员）。\n可以点「打开网页」在浏览器里下载，下载后本程序照样能自动归类。";
                        return r;
                    }
                    fileUrl = found;
                    if (pageTitle.Length > 0) title = pageTitle;
                }

                string ext = "";
                try { ext = Path.GetExtension(new Uri(fileUrl).AbsolutePath); }
                catch { }
                if (ext.Length == 0 || ext.Length > 6) ext = ".pdf";

                string name = CleanPaperName(title) + ext;
                Directory.CreateDirectory(saveDir);
                string path = UniquePath(Path.Combine(saveDir, name));

                DownloadToFile(fileUrl, referer, path);

                var fi = new FileInfo(path);
                if (fi.Length < 1024)
                {
                    try { File.Delete(path); } catch { }
                    r.Message = "下载到的文件不完整，可能被网站拦截了。";
                    return r;
                }

                r.Ok = true;
                r.FilePath = path;

                if (autoClassify)
                {
                    Finding f = ScanOne(fi, rules, true);
                    if (f.Subject != Unknown)
                    {
                        string target = BuildTarget(dstRoot, f.Subject, f.Type, fi.Name, useType);
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        string final = UniquePath(target);
                        File.Move(path, final);
                        r.FilePath = final;
                        r.Subject = f.Subject;
                    }
                }
            }
            catch (Exception ex)
            {
                r.Message = ex.Message;
            }
            return r;
        }

        private static string PickFileName(HttpWebResponse resp, string url)
        {
            string name = null;
            string cd = resp.Headers["Content-Disposition"];
            if (!string.IsNullOrEmpty(cd))
            {
                int star = cd.IndexOf("filename*=UTF-8''", StringComparison.OrdinalIgnoreCase);
                if (star >= 0)
                {
                    name = cd.Substring(star + 17).Trim('"', ';', ' ');
                    try { name = Uri.UnescapeDataString(name); }
                    catch { }
                }
                else
                {
                    int i = cd.IndexOf("filename=", StringComparison.OrdinalIgnoreCase);
                    if (i >= 0)
                    {
                        name = cd.Substring(i + 9).Trim('"', ';', ' ');
                        try { name = Uri.UnescapeDataString(name); }
                        catch { }
                    }
                }
            }
            if (string.IsNullOrEmpty(name))
            {
                try
                {
                    var uri = new Uri(url);
                    name = Path.GetFileName(uri.LocalPath);
                    name = Uri.UnescapeDataString(name);
                }
                catch { }
            }
            if (string.IsNullOrEmpty(name) || name.IndexOf('.') < 0) name = "下载的试卷";
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');

            if (Path.GetExtension(name).Length == 0)
            {
                string ct = resp.ContentType ?? "";
                if (ct.IndexOf("pdf", StringComparison.OrdinalIgnoreCase) >= 0) name += ".pdf";
                else if (ct.IndexOf("word", StringComparison.OrdinalIgnoreCase) >= 0) name += ".docx";
                else if (ct.IndexOf("zip", StringComparison.OrdinalIgnoreCase) >= 0) name += ".zip";
            }
            return name;
        }

        public static DownloadResult DownloadFile(string url, string saveDir, string dstRoot,
                                                  List<Rule> rules, bool autoClassify, bool useType)
        {
            var r = new DownloadResult();
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            catch { }
            string path = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = UserAgent;
                req.Timeout = 60000;
                req.ReadWriteTimeout = 60000;
                req.AllowAutoRedirect = true;

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    string name = PickFileName(resp, url);
                    Directory.CreateDirectory(saveDir);
                    path = UniquePath(Path.Combine(saveDir, name));
                    DownloadToFile(url, url, path);

                    // 有些站点会返回登录页 / 错误页
                    var fi = new FileInfo(path);
                    byte[] head = new byte[600];
                    int read;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
                        read = fs.Read(head, 0, head.Length);
                    string hs = Encoding.ASCII.GetString(head, 0, Math.Max(read, 0)).ToLowerInvariant();
                    bool looksHtml = hs.IndexOf("<html") >= 0 || hs.IndexOf("<!doctype html") >= 0;
                    if (looksHtml || fi.Length < 1024)
                    {
                        try { File.Delete(path); } catch { }
                        r.Message = "这个链接返回的是网页而不是文件（可能需要登录或权限）。\n可以在浏览器里打开后手动下载，或换一个以 .pdf / .docx 结尾的直接链接。";
                        return r;
                    }
                    if (fi.Extension.ToLowerInvariant() == ".pdf" && hs.IndexOf("%pdf") < 0)
                    {
                        try { File.Delete(path); } catch { }
                        r.Message = "下载内容不是有效的 PDF，可能被网站拦截了。";
                        return r;
                    }
                }

                r.Ok = true;
                r.FilePath = path;

                if (autoClassify)
                {
                    var info = new FileInfo(path);
                    Finding f = ScanOne(info, rules, true);
                    if (f.Subject != Unknown)
                    {
                        string target = BuildTarget(dstRoot, f.Subject, f.Type, info.Name, useType);
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        string final = UniquePath(target);
                        File.Move(path, final);
                        r.FilePath = final;
                        r.Subject = f.Subject;
                    }
                }
            }
            catch (Exception ex)
            {
                r.Message = ex.Message;
                if (path != null && File.Exists(path) && new FileInfo(path).Length == 0)
                {
                    try { File.Delete(path); } catch { }
                }
            }
            return r;
        }
    }

    // =================================================================== 主界面
    internal class MainForm : Form
    {
        private readonly string _appDir;
        private readonly string _settingsPath;
        private readonly string _rulesPath;
        private readonly string _logDir;

        private List<Core.Rule> _rules;
        private readonly List<Item> _items = new List<Item>();
        private bool _busy;
        private Dictionary<string, string> _presets;

        private TextBox _txtSrc;
        private TextBox _txtDst;
        private ComboBox _cmbPreset;
        private CheckBox _chkRecursive;
        private CheckBox _chkType;
        private CheckBox _chkOcr;
        private Button _btnScan;
        private Button _btnMove;
        private Button _btnCopy;
        private Button _btnUndo;
        private ListView _list;
        private Label _lblStatus;
        private ProgressBar _progress;
        private float _scale = 1f;

        private class Item
        {
            public string Path;
            public string Subject;
            public string Type;
            public string Confidence;
            public string Evidence;
            public ListViewItem Row;
        }

        private static readonly Color BgColor = Color.FromArgb(243, 245, 249);
        private static readonly Color TextColor = Color.FromArgb(27, 36, 48);
        private static readonly Color MutedColor = Color.FromArgb(107, 118, 134);
        private static readonly Color AccentColor = Color.FromArgb(47, 107, 255);

        public MainForm()
        {
            _appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            // 程序放在桌面时，规则和日志仍集中保存在 D 盘主目录
            string dataHome = @"D:\文件归类助手";
            if (Directory.Exists(dataHome)) _appDir = dataHome;
            _settingsPath = System.IO.Path.Combine(_appDir, "设置.ini");
            _rulesPath = System.IO.Path.Combine(_appDir, "规则.txt");
            _logDir = System.IO.Path.Combine(_appDir, "归类日志");
            Core.OcrScriptPath = System.IO.Path.Combine(_appDir, "ocr.ps1");
            if (!File.Exists(Core.OcrScriptPath))
                Core.OcrScriptPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ocr.ps1");
            Core.OcrCacheDir = System.IO.Path.Combine(_appDir, "OCR缓存");
            Core.DictPath = System.IO.Path.Combine(_appDir, "词库", "ecdict.tsv");
            _rules = Core.LoadRules(_rulesPath);
            _presets = Presets();
            BuildUi();
            ApplySettings();
        }

        // ---------------------------------------------------------- 界面搭建

        private void BuildUi()
        {
            Text = "文件归类助手";
            BackColor = BgColor;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleMode = AutoScaleMode.None;
            _scale = Core.SystemScale();
            ClientSize = new Size(S(1120), S(700));
            MinimumSize = new Size(S(880), S(560));
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            Icon = SystemIcons.Application;

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = BgColor;
            root.Padding = P(20, 10, 20, 10);
            root.ColumnCount = 1;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowCount = 5;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(72)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(150)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(54)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(34)));
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildCard(), 0, 1);
            root.Controls.Add(BuildToolbar(), 0, 2);
            root.Controls.Add(BuildTable(), 0, 3);
            root.Controls.Add(BuildFooter(), 0, 4);
        }

        private Control BuildHeader()
        {
            var p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = BgColor;
            p.Margin = new Padding(0);

            var title = new Label();
            title.Text = "文件归类助手";
            title.Font = new Font("Microsoft YaHei UI", 17f, FontStyle.Bold);
            title.ForeColor = TextColor;
            title.AutoSize = true;
            title.Location = new Point(S(2), S(8));
            p.Controls.Add(title);

            var sub = new Label();
            sub.Text = "把每份资料按科目归到对应文件夹";
            sub.Font = new Font("Microsoft YaHei UI", 9f);
            sub.ForeColor = MutedColor;
            sub.AutoSize = true;
            int titleWidth = TextRenderer.MeasureText(title.Text, title.Font).Width;
            sub.Location = new Point(S(2) + titleWidth + S(18), S(26));
            p.Controls.Add(sub);

            var right = new FlowLayoutPanel();
            right.Dock = DockStyle.Right;
            right.WrapContents = false;
            right.AutoSize = true;
            right.BackColor = BgColor;
            right.Padding = P(0, 14, 0, 0);
            p.Controls.Add(right);

            var trans = MakeButton("英语翻译", false);
            trans.Size = new Size(S(96), S(30));
            trans.Margin = P(0, 0, 8, 0);
            trans.Click += delegate
            {
                using (var dlg = new TranslateForm()) dlg.ShowDialog(this);
            };
            right.Controls.Add(trans);

            var find = MakeButton("在线找卷", true);
            find.Size = new Size(S(96), S(30));
            find.Margin = P(0, 0, 8, 0);
            find.Click += delegate { OpenFind(); };
            right.Controls.Add(find);

            var help = MakeButton("使用说明", false);
            help.Size = new Size(S(88), S(30));
            help.Margin = P(0, 0, 8, 0);
            help.Click += delegate { ShowHelp(); };
            right.Controls.Add(help);

            var rules = MakeButton("规则设置", false);
            rules.Size = new Size(S(88), S(30));
            rules.Click += delegate { OpenRules(); };
            right.Controls.Add(rules);

            return p;
        }

        private Control BuildCard()
        {
            var card = new Panel();
            card.Dock = DockStyle.Fill;
            card.BackColor = Color.White;
            card.Margin = P(0, 0, 0, 8);
            card.Padding = P(16, 10, 16, 8);

            var g = new TableLayoutPanel();
            g.Dock = DockStyle.Fill;
            g.BackColor = Color.White;
            g.ColumnCount = 4;
            g.RowCount = 3;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(116)));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(80)));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(124)));
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, S(40)));
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, S(40)));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            card.Controls.Add(g);

            var lblSrc = MakeFieldLabel("待整理文件夹");
            lblSrc.Margin = P(0, 10, 8, 0);
            g.Controls.Add(lblSrc, 0, 0);

            _txtSrc = new TextBox();
            _txtSrc.BorderStyle = BorderStyle.FixedSingle;
            _txtSrc.Font = new Font("Microsoft YaHei UI", 9.5f);
            _txtSrc.Dock = DockStyle.Fill;
            _txtSrc.Margin = P(0, 6, 0, 6);
            g.Controls.Add(_txtSrc, 1, 0);

            var btnSrc = MakeButton("浏览…", false);
            btnSrc.Dock = DockStyle.Fill;
            btnSrc.Margin = P(8, 6, 0, 6);
            btnSrc.Click += delegate { PickFolder(_txtSrc, "选择待整理的文件夹"); };
            g.Controls.Add(btnSrc, 2, 0);

            _cmbPreset = new ComboBox();
            _cmbPreset.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbPreset.Font = new Font("Microsoft YaHei UI", 9.5f);
            _cmbPreset.Dock = DockStyle.Fill;
            _cmbPreset.Margin = P(8, 6, 0, 6);
            foreach (var key in _presets.Keys) _cmbPreset.Items.Add(key);
            if (_cmbPreset.Items.Count > 0) _cmbPreset.SelectedIndex = 0;
            _cmbPreset.SelectedIndexChanged += delegate
            {
                string name = _cmbPreset.SelectedItem as string;
                if (name != null && _presets.ContainsKey(name)) _txtSrc.Text = _presets[name];
            };
            g.Controls.Add(_cmbPreset, 3, 0);

            var lblDst = MakeFieldLabel("归类到");
            lblDst.Margin = P(0, 10, 8, 0);
            g.Controls.Add(lblDst, 0, 1);

            _txtDst = new TextBox();
            _txtDst.BorderStyle = BorderStyle.FixedSingle;
            _txtDst.Font = new Font("Microsoft YaHei UI", 9.5f);
            _txtDst.Dock = DockStyle.Fill;
            _txtDst.Margin = P(0, 6, 0, 6);
            _txtDst.Leave += delegate { RefreshTargets(); };
            g.Controls.Add(_txtDst, 1, 1);

            var btnDst = MakeButton("浏览…", false);
            btnDst.Dock = DockStyle.Fill;
            btnDst.Margin = P(8, 6, 0, 6);
            btnDst.Click += delegate { PickFolder(_txtDst, "选择归类到哪个文件夹"); };
            g.Controls.Add(btnDst, 2, 1);

            var btnOpen = MakeButton("打开目录", false);
            btnOpen.Dock = DockStyle.Fill;
            btnOpen.Margin = P(8, 6, 0, 6);
            btnOpen.Click += delegate { OpenFolder(_txtDst.Text.Trim()); };
            g.Controls.Add(btnOpen, 3, 1);

            var opts = new FlowLayoutPanel();
            opts.Dock = DockStyle.Fill;
            opts.WrapContents = false;
            opts.BackColor = Color.White;
            opts.Margin = P(0, 0, 0, 0);
            g.Controls.Add(opts, 0, 2);
            g.SetColumnSpan(opts, 4);

            _chkRecursive = new CheckBox();
            _chkRecursive.Text = "包含子文件夹";
            _chkRecursive.AutoSize = true;
            _chkRecursive.ForeColor = TextColor;
            _chkRecursive.Margin = P(0, 4, 0, 0);
            opts.Controls.Add(_chkRecursive);

            _chkType = new CheckBox();
            _chkType.Text = "再按类型分层（答案/试题/笔记…）";
            _chkType.AutoSize = true;
            _chkType.ForeColor = TextColor;
            _chkType.Margin = P(20, 4, 0, 0);
            _chkType.CheckedChanged += delegate { RefreshTargets(); };
            opts.Controls.Add(_chkType);

            _chkOcr = new CheckBox();
            _chkOcr.Text = "看图识科目（图片/PDF）";
            _chkOcr.AutoSize = true;
            _chkOcr.ForeColor = TextColor;
            _chkOcr.Margin = P(20, 4, 0, 0);
            _chkOcr.Checked = true;
            opts.Controls.Add(_chkOcr);

            var hint = new Label();
            hint.Text = "目标下自动建「科目」文件夹";
            hint.AutoSize = true;
            hint.ForeColor = MutedColor;
            hint.Font = new Font("Microsoft YaHei UI", 8.5f);
            hint.Margin = P(26, 6, 0, 0);
            opts.Controls.Add(hint);

            return card;
        }

        private Control BuildToolbar()
        {
            var p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = BgColor;
            p.Margin = new Padding(0);

            var left = new FlowLayoutPanel();
            left.Dock = DockStyle.Left;
            left.WrapContents = false;
            left.AutoSize = true;
            left.BackColor = BgColor;
            left.Padding = P(0, 8, 0, 0);
            p.Controls.Add(left);

            _btnScan = MakeButton("扫描文件", true);
            _btnScan.Size = new Size(S(112), S(36));
            _btnScan.Margin = P(0, 0, 0, 0);
            _btnScan.Click += delegate { StartScan(); };
            left.Controls.Add(_btnScan);

            var btnAll = MakeButton("全选", false);
            btnAll.Size = new Size(S(68), S(32));
            btnAll.Margin = P(10, 2, 0, 0);
            btnAll.Click += delegate { CheckAll(true); };
            left.Controls.Add(btnAll);

            var btnNone = MakeButton("全不选", false);
            btnNone.Size = new Size(S(76), S(32));
            btnNone.Margin = P(6, 2, 0, 0);
            btnNone.Click += delegate { CheckAll(false); };
            left.Controls.Add(btnNone);

            var right = new FlowLayoutPanel();
            right.Dock = DockStyle.Right;
            right.FlowDirection = FlowDirection.RightToLeft;
            right.WrapContents = false;
            right.AutoSize = true;
            right.BackColor = BgColor;
            right.Padding = P(0, 8, 0, 0);
            p.Controls.Add(right);

            _btnMove = MakeButton("移动归类", true);
            _btnMove.Size = new Size(S(112), S(36));
            _btnMove.Margin = P(0, 0, 8, 0);
            _btnMove.Enabled = false;
            _btnMove.Click += delegate { DoExecute("move"); };
            right.Controls.Add(_btnMove);

            _btnCopy = MakeButton("复制归类", false);
            _btnCopy.Size = new Size(S(96), S(36));
            _btnCopy.Margin = P(0, 0, 8, 0);
            _btnCopy.Enabled = false;
            _btnCopy.Click += delegate { DoExecute("copy"); };
            right.Controls.Add(_btnCopy);

            _btnUndo = MakeButton("撤销上次归类", false);
            _btnUndo.Size = new Size(S(116), S(36));
            _btnUndo.Margin = P(0, 0, 8, 0);
            _btnUndo.Click += delegate { DoUndo(); };
            right.Controls.Add(_btnUndo);

            return p;
        }

        private Control BuildTable()
        {
            var frame = new Panel();
            frame.Dock = DockStyle.Fill;
            frame.BackColor = Color.FromArgb(227, 232, 240);
            frame.Padding = P(1, 1, 1, 1);
            frame.Margin = P(0, 0, 0, 6);

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.CheckBoxes = true;
            _list.HideSelection = false;
            _list.BorderStyle = BorderStyle.None;
            _list.BackColor = Color.White;
            _list.ForeColor = TextColor;
            _list.Font = new Font("Microsoft YaHei UI", 9.5f);
            _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _list.MultiSelect = true;

            var iml = new ImageList();
            iml.ImageSize = new Size(1, (int)(28 * _scale));
            iml.ColorDepth = ColorDepth.Depth32Bit;
            _list.SmallImageList = iml;

            _list.Columns.Add("文件", (int)(330 * _scale));
            _list.Columns.Add("科目", (int)(86 * _scale), HorizontalAlignment.Center);
            _list.Columns.Add("把握", (int)(64 * _scale), HorizontalAlignment.Center);
            _list.Columns.Add("归类到", (int)(320 * _scale));
            _list.Columns.Add("判断依据", (int)(300 * _scale));

            _list.ItemChecked += delegate { UpdateButtons(); };
            _list.DoubleClick += delegate
            {
                if (_list.SelectedItems.Count > 0)
                {
                    var it = (Item)_list.SelectedItems[0].Tag;
                    if (it != null) RevealFile(it.Path);
                }
            };
            _list.MouseUp += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right) return;
                ListViewItem hit = _list.GetItemAt(e.X, e.Y);
                if (hit == null) return;
                _list.SelectedItems.Clear();
                hit.Selected = true;
                ShowMenu(hit, e.Location);
            };
            _list.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Space)
                {
                    foreach (ListViewItem lv in _list.SelectedItems) lv.Checked = !lv.Checked;
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Delete)
                {
                    foreach (ListViewItem lv in new List<ListViewItem>(_list.SelectedItems.Cast<ListViewItem>()))
                        RemoveRow(lv);
                    e.Handled = true;
                }
            };
            _list.Resize += delegate { FitColumns(); };

            frame.Controls.Add(_list);
            return frame;
        }

        private void FitColumns()
        {
            if (_list == null || _list.Columns.Count < 5) return;
            int subjW = (int)(86 * _scale);
            int confW = (int)(64 * _scale);
            int rest = _list.ClientSize.Width - subjW - confW - (int)(4 * _scale);
            if (rest < (int)(640 * _scale)) return;
            int nameW = (int)(rest * 0.36);
            int targetW = (int)(rest * 0.32);
            int evidW = rest - nameW - targetW;
            _list.Columns[0].Width = nameW;
            _list.Columns[3].Width = targetW;
            _list.Columns[4].Width = evidW;
        }

        private Control BuildFooter()
        {
            var p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = BgColor;
            p.Margin = new Padding(0);

            _lblStatus = new Label();
            _lblStatus.AutoSize = false;
            _lblStatus.Dock = DockStyle.Left;
            _lblStatus.Width = (int)(760 * _scale);
            _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblStatus.ForeColor = MutedColor;
            _lblStatus.Font = new Font("Microsoft YaHei UI", 8.5f);
            _lblStatus.Text = "选好文件夹后点「扫描文件」，先预览再执行";
            p.Controls.Add(_lblStatus);

            _progress = new ProgressBar();
            _progress.Dock = DockStyle.Right;
            _progress.Width = (int)(196 * _scale);
            _progress.Height = (int)(12 * _scale);
            _progress.Style = ProgressBarStyle.Continuous;
            var wrap = new Panel();
            wrap.Dock = DockStyle.Right;
            wrap.Width = (int)(206 * _scale);
            wrap.BackColor = BgColor;
            wrap.Controls.Add(_progress);
            _progress.Location = new Point(0, (int)(8 * _scale));
            p.Controls.Add(wrap);

            return p;
        }

        private int S(double v)
        {
            return (int)Math.Round(v * _scale);
        }

        private Padding P(double l, double t, double r, double b)
        {
            return new Padding(S(l), S(t), S(r), S(b));
        }

        private Label MakeFieldLabel(string text)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.ForeColor = TextColor;
            l.Font = new Font("Microsoft YaHei UI", 9.5f);
            return l;
        }

        private Button MakeButton(string text, bool primary)
        {
            var b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.Font = new Font("Microsoft YaHei UI", 9.5f, primary ? FontStyle.Bold : FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            b.AutoSize = false;
            if (primary)
            {
                b.BackColor = AccentColor;
                b.ForeColor = Color.White;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(31, 85, 224);
                b.FlatAppearance.MouseDownBackColor = Color.FromArgb(24, 70, 190);
            }
            else
            {
                b.BackColor = Color.FromArgb(231, 235, 243);
                b.ForeColor = TextColor;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 226, 238);
                b.FlatAppearance.MouseDownBackColor = Color.FromArgb(210, 218, 232);
            }
            return b;
        }

        // ---------------------------------------------------------- 设置

        private static Dictionary<string, string> Presets()
        {
            var d = new Dictionary<string, string>();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string dl = System.IO.Path.Combine(home, "Downloads");
            string desk = System.IO.Path.Combine(home, "Desktop");
            if (Directory.Exists(dl)) d["下载文件夹"] = dl;
            if (Directory.Exists(desk)) d["桌面"] = desk;
            foreach (var p in new string[] { System.IO.Path.Combine(docs, "xwechat_files"), System.IO.Path.Combine(docs, "WeChat Files") })
            {
                if (Directory.Exists(p)) { d["微信接收文件"] = p; break; }
            }
            return d;
        }

        private string DefaultSrc()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string dl = System.IO.Path.Combine(home, "Downloads");
            if (Directory.Exists(dl)) return dl;
            string desk = System.IO.Path.Combine(home, "Desktop");
            if (Directory.Exists(desk)) return desk;
            return home;
        }

        private void ApplySettings()
        {
            var dict = new Dictionary<string, string>();
            try
            {
                if (File.Exists(_settingsPath))
                {
                    foreach (var line in File.ReadAllLines(_settingsPath, Encoding.UTF8))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) dict[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
                }
            }
            catch { }

            string src;
            if (!dict.TryGetValue("src", out src) || string.IsNullOrEmpty(src) || !Directory.Exists(src))
                src = DefaultSrc();
            string dst;
            if (!dict.TryGetValue("dst", out dst) || string.IsNullOrEmpty(dst))
                dst = @"D:\高考资料\学习资料";
            string v;
            _chkRecursive.Checked = !dict.TryGetValue("recursive", out v) || v != "0";
            _chkType.Checked = dict.TryGetValue("useType", out v) && v == "1";
            _chkOcr.Checked = !dict.TryGetValue("ocr", out v) || v != "0";
            _txtSrc.Text = src;
            _txtDst.Text = dst;
        }

        private void SaveSettings()
        {
            try
            {
                var lines = new string[]
                {
                    "src=" + _txtSrc.Text.Trim(),
                    "dst=" + _txtDst.Text.Trim(),
                    "recursive=" + (_chkRecursive.Checked ? "1" : "0"),
                    "useType=" + (_chkType.Checked ? "1" : "0"),
                    "ocr=" + (_chkOcr.Checked ? "1" : "0")
                };
                File.WriteAllLines(_settingsPath, lines, new UTF8Encoding(false));
            }
            catch { }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(Width, wa.Width - 40);
            int h = Math.Min(Height, wa.Height - 40);
            if (w < Width || h < Height)
            {
                MinimumSize = new Size(Math.Min(880, w), Math.Min(560, h));
                Size = new Size(w, h);
            }
            Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2),
                                 wa.Top + Math.Max(0, (wa.Height - Height) / 2));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            base.OnFormClosing(e);
        }

        // ---------------------------------------------------------- 交互

        private void PickFolder(TextBox target, string description)
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = description;
                dlg.ShowNewFolderButton = true;
                string current = target.Text.Trim();
                if (Directory.Exists(current)) dlg.SelectedPath = current;
                if (dlg.ShowDialog(this) == DialogResult.OK) target.Text = dlg.SelectedPath;
            }
        }

        private void OpenFolder(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch { }
        }

        private void RevealFile(string path)
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); }
            catch { }
        }

        private void ShowHelp()
        {
            MessageBox.Show(this,
                "用法：\n" +
                "1. 选「待整理文件夹」（比如下载文件夹、微信接收文件夹）\n" +
                "2. 选「归类到」，一般就是你的资料库，比如 D:\\高考资料\\学习资料\n" +
                "3. 点「扫描文件」，看每份资料被认成了哪一科\n" +
                "4. 认错的：右键 → 指定科目；不想归的：取消勾选\n" +
                "5. 点「移动归类」，文件就会进对应的科目文件夹\n\n" +
                "几个细节：\n" +
                "• 归类完可以点「撤销上次归类」一键还原\n" +
                "• 「复制归类」会保留原文件，适合整理微信里的图片\n" +
                "• 想让它更聪明：右上角「规则设置」里加自己常遇到的关键词\n" +
                "• 同名文件不会覆盖，会自动加上 (2)\n" +
                "• 右上角「英语翻译」：选一张图片或 PDF，自动识别英文再翻成中文；\n" +
                "   「逐词释义」走本地 3012 条高考词库，断网也能查\n" +
                "• 「在线找卷」按科目搜浙江真题/模拟卷，能下就直接下到对应科目文件夹",
                "使用说明");
        }

        private void OpenFind()
        {
            string src = _txtSrc.Text.Trim();
            string dst = _txtDst.Text.Trim();
            if (src.Length == 0)
            {
                src = Path.Combine(_appDir, "待整理");
                Directory.CreateDirectory(src);
                _txtSrc.Text = src;
            }
            if (dst.Length == 0) dst = Path.Combine(_appDir, "学习资料");

            using (var dlg = new FindForm(src, dst, _rules, _chkType.Checked))
            {
                dlg.ShowDialog(this);
                if (dlg.DownloadedCount > 0)
                {
                    _lblStatus.Text = "下载了 " + dlg.DownloadedCount + " 份资料，正在刷新列表…";
                    StartScan();
                }
            }
        }

        private void OpenRules()
        {
            using (var dlg = new RulesForm(_rules))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _rules = dlg.ResultRules;
                    Core.SaveRules(_rulesPath, _rules);
                    _lblStatus.Text = "规则已保存，重新扫描后生效";
                }
            }
        }

        private string TargetRel(string subject, string type, string fileName)
        {
            if (subject == Core.Unknown) return "（不归类，留原处）";
            string rel = subject;
            if (_chkType.Checked && !string.IsNullOrEmpty(type) && type != "其他")
                rel = System.IO.Path.Combine(rel, type);
            return System.IO.Path.Combine(rel, fileName);
        }

        private void RefreshTargets()
        {
            foreach (var it in _items)
            {
                if (it.Row == null) continue;
                it.Row.SubItems[3].Text = TargetRel(it.Subject, it.Type, System.IO.Path.GetFileName(it.Path));
            }
        }

        // ---------------------------------------------------------- 扫描

        private void StartScan()
        {
            if (_busy) return;
            string src = _txtSrc.Text.Trim();
            string dst = _txtDst.Text.Trim();
            if (!Directory.Exists(src))
            {
                MessageBox.Show(this, "找不到这个文件夹：\n" + src, "路径不对", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (dst.Length == 0)
            {
                MessageBox.Show(this, "请先选择归类到哪个文件夹。", "缺少目标", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                if (Directory.Exists(dst) && System.IO.Path.GetFullPath(src).TrimEnd('\\')
                    .Equals(System.IO.Path.GetFullPath(dst).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "待整理文件夹和归类目标不能是同一个。", "路径重复", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            catch { }

            _list.Items.Clear();
            _items.Clear();
            SetBusy(true);
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Maximum = 100;
            _progress.Value = 0;
            _lblStatus.Text = "正在扫描…";

            var rules = _rules;
            bool recursive = _chkRecursive.Checked;
            Core.OcrEnabled = _chkOcr.Checked;

            var thread = new Thread(delegate()
            {
                try
                {
                    var files = Core.EnumerateFiles(src, recursive, new string[] { dst, _appDir });
                    Ui(delegate
                    {
                        _progress.Maximum = Math.Max(files.Count, 1);
                        _lblStatus.Text = "共找到 " + files.Count + " 个文件，正在识别…";
                    });
                    foreach (var file in files)
                    {
                        Core.Finding f;
                        try { f = Core.ScanOne(file, rules, true); }
                        catch { f = new Core.Finding(); f.Evidence = "读取失败，可右键手动指定"; }
                        FileInfo ff = file;
                        Core.Finding fm = f;
                        Ui(delegate
                        {
                            AddRow(ff, fm);
                            if (_progress.Value < _progress.Maximum) _progress.Value = _progress.Value + 1;
                        });
                    }
                    Ui(delegate { FinishScan(files.Count); });
                }
                catch (Exception ex)
                {
                    Ui(delegate { ShowError(ex); });
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        private void AddRow(FileInfo file, Core.Finding f)
        {
            var it = new Item();
            it.Path = file.FullName;
            it.Subject = f.Subject;
            it.Type = f.Type;
            it.Confidence = f.Confidence;
            it.Evidence = f.Evidence;

            var row = new ListViewItem(file.Name);
            row.SubItems.Add(f.Subject);
            row.SubItems.Add(f.Confidence);
            row.SubItems.Add(TargetRel(f.Subject, f.Type, file.Name));
            row.SubItems.Add(f.Evidence);
            row.Tag = it;
            it.Row = row;

            _items.Add(it);
            row.Checked = f.Subject != Core.Unknown;
            row.ForeColor = ConfColor(f.Confidence);
            _list.Items.Add(row);
        }

        private static Color ConfColor(string conf)
        {
            if (conf == "高") return TextColor;
            if (conf == "中") return Color.FromArgb(180, 83, 9);
            if (conf == "低") return Color.FromArgb(138, 148, 166);
            return Color.FromArgb(217, 63, 63);
        }

        private void FinishScan(int count)
        {
            SetBusy(false);
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = _progress.Maximum;
            int unknown = _items.Count(x => x.Subject == Core.Unknown);
            _lblStatus.Text = "共 " + count + " 个文件 · 未识别 " + unknown + " 个（可右键指定科目）· 勾选后执行归类";
            UpdateButtons();
        }

        // ---------------------------------------------------------- 勾选

        private void CheckAll(bool value)
        {
            if (_busy) return;
            _list.BeginUpdate();
            foreach (ListViewItem row in _list.Items) row.Checked = value;
            _list.EndUpdate();
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            int selected = 0, unknown = 0;
            foreach (var it in _items)
            {
                if (it.Subject == Core.Unknown) unknown++;
                else if (it.Row.Checked) selected++;
            }
            _btnMove.Enabled = !_busy && selected > 0;
            _btnCopy.Enabled = _btnMove.Enabled;
            if (_items.Count > 0 && !_busy)
                _lblStatus.Text = "共 " + _items.Count + " 个文件 · 已选 " + selected + " 个待归类 · 未识别 " + unknown + " 个";
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnScan.Enabled = !busy;
            _btnUndo.Enabled = !busy;
            _txtSrc.Enabled = !busy;
            _txtDst.Enabled = !busy;
            _chkRecursive.Enabled = !busy;
            _chkType.Enabled = !busy;
            _cmbPreset.Enabled = !busy;
            if (busy)
            {
                _btnMove.Enabled = false;
                _btnCopy.Enabled = false;
                _progress.Style = ProgressBarStyle.Marquee;
            }
            else
            {
                _progress.Style = ProgressBarStyle.Continuous;
                UpdateButtons();
            }
            UseWaitCursor = busy;
        }

        private void Ui(MethodInvoker action)
        {
            try
            {
                if (!IsDisposed) BeginInvoke(action);
            }
            catch { }
        }

        // ---------------------------------------------------------- 右键菜单

        private void ShowMenu(ListViewItem row, Point location)
        {
            var it = (Item)row.Tag;
            if (it == null) return;

            var menu = new ContextMenuStrip();
            menu.Font = new Font("Microsoft YaHei UI", 9.5f);

            var sub = new ToolStripMenuItem("指定科目");
            foreach (var rule in _rules)
            {
                string name = rule.Name;
                var mi = new ToolStripMenuItem(name);
                mi.Click += delegate { SetSubject(row, name); };
                sub.DropDownItems.Add(mi);
            }
            sub.DropDownItems.Add(new ToolStripSeparator());
            var miUnknown = new ToolStripMenuItem("未分类");
            miUnknown.Click += delegate { SetSubject(row, Core.Unknown); };
            sub.DropDownItems.Add(miUnknown);
            menu.Items.Add(sub);

            menu.Items.Add(new ToolStripSeparator());

            var miOpen = new ToolStripMenuItem("打开文件所在位置");
            miOpen.Click += delegate { RevealFile(it.Path); };
            menu.Items.Add(miOpen);

            var miTarget = new ToolStripMenuItem("打开目标文件夹");
            miTarget.Click += delegate
            {
                string root = _txtDst.Text.Trim();
                if (it.Subject == Core.Unknown) OpenFolder(root);
                else OpenFolder(System.IO.Path.GetDirectoryName(
                    Core.BuildTarget(root, it.Subject, it.Type, System.IO.Path.GetFileName(it.Path), _chkType.Checked)));
            };
            menu.Items.Add(miTarget);

            menu.Items.Add(new ToolStripSeparator());

            var miRemove = new ToolStripMenuItem("从列表移除");
            miRemove.Click += delegate { RemoveRow(row); };
            menu.Items.Add(miRemove);

            menu.Show(_list, location);
        }

        private void SetSubject(ListViewItem row, string subject)
        {
            var it = (Item)row.Tag;
            if (it == null) return;
            it.Subject = subject;
            it.Confidence = subject == Core.Unknown ? "未识别" : "手动";
            row.SubItems[1].Text = subject;
            row.SubItems[2].Text = it.Confidence;
            row.SubItems[3].Text = TargetRel(subject, it.Type, System.IO.Path.GetFileName(it.Path));
            row.SubItems[4].Text = subject == Core.Unknown ? it.Evidence : "手动指定";
            row.ForeColor = subject == Core.Unknown ? Color.FromArgb(217, 63, 63) : TextColor;
            row.Checked = subject != Core.Unknown;
            UpdateButtons();
        }

        private void RemoveRow(ListViewItem row)
        {
            var it = (Item)row.Tag;
            _list.Items.Remove(row);
            if (it != null) _items.Remove(it);
            UpdateButtons();
        }

        // ---------------------------------------------------------- 执行

        private void DoExecute(string action)
        {
            if (_busy) return;
            string root = _txtDst.Text.Trim();
            if (root.Length == 0)
            {
                MessageBox.Show(this, "请先选择归类到哪个文件夹。", "缺少目标", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var todo = new List<Item>();
            foreach (var it in _items)
                if (it.Row.Checked && it.Subject != Core.Unknown) todo.Add(it);
            if (todo.Count == 0)
            {
                MessageBox.Show(this, "没有勾选可归类的文件。\n先扫描，再勾选要归类的资料。", "空空如也",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var pairs = new List<KeyValuePair<string, string>>();
            foreach (var it in todo)
                pairs.Add(new KeyValuePair<string, string>(it.Path,
                    Core.BuildTarget(root, it.Subject, it.Type, System.IO.Path.GetFileName(it.Path), _chkType.Checked)));

            string verb = action == "move" ? "移动" : "复制";
            string extra = action == "move" ? "（原位置的文件会消失）" : "（原文件保留）";
            string msg = "即将" + verb + " " + pairs.Count + " 个文件到：\n" + root +
                         "\n\n每门科目会自动放进对应子文件夹。" + extra +
                         "\n\n执行后可用「撤销上次归类」还原。";
            if (MessageBox.Show(this, msg, "确认" + verb, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            SetBusy(true);
            _lblStatus.Text = "正在" + verb + "…";
            var thread = new Thread(delegate()
            {
                try
                {
                    var results = Core.Execute(pairs, action);
                    string log = Core.WriteLog(results, _logDir);
                    Ui(delegate { FinishExecute(results, action, log); });
                }
                catch (Exception ex)
                {
                    Ui(delegate { ShowError(ex); });
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        private void FinishExecute(List<Core.OpResult> results, string action, string log)
        {
            SetBusy(false);
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = 0;

            int ok = 0, skipped = 0, failed = 0;
            var done = new Dictionary<string, bool>();
            foreach (var r in results)
            {
                if (r.Status == "成功") { ok++; done[r.Src] = true; }
                else if (r.Status == "跳过") { skipped++; done[r.Src] = true; }
                else failed++;
            }

            for (int i = _list.Items.Count - 1; i >= 0; i--)
            {
                var it = (Item)_list.Items[i].Tag;
                if (it != null && done.ContainsKey(it.Path))
                {
                    _list.Items.RemoveAt(i);
                    _items.Remove(it);
                }
            }
            UpdateButtons();

            string verb = action == "move" ? "移动" : "复制";
            _lblStatus.Text = "已" + verb + " " + ok + " 个 · 跳过 " + skipped + " 个 · 失败 " + failed + " 个";

            var sb = new StringBuilder();
            sb.AppendLine("成功" + verb + " " + ok + " 个文件");
            if (skipped > 0) sb.AppendLine("跳过 " + skipped + " 个（目标已有同名同大小文件）");
            if (failed > 0)
            {
                sb.AppendLine("失败 " + failed + " 个：");
                int shown = 0;
                foreach (var r in results)
                {
                    if (r.Status != "失败") continue;
                    sb.AppendLine("· " + System.IO.Path.GetFileName(r.Src) + "：" + r.Message);
                    if (++shown >= 5) break;
                }
            }
            if (!string.IsNullOrEmpty(log)) sb.AppendLine("\n日志已保存，可点「撤销上次归类」还原。");
            sb.AppendLine("\n要打开目标文件夹看看吗？");

            if (MessageBox.Show(this, sb.ToString(), "归类完成", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                OpenFolder(_txtDst.Text.Trim());
        }

        private void DoUndo()
        {
            if (_busy) return;
            var logs = new List<string>();
            try
            {
                if (Directory.Exists(_logDir))
                    logs.AddRange(Directory.GetFiles(_logDir, "归类日志_*.csv"));
            }
            catch { }
            if (logs.Count == 0)
            {
                MessageBox.Show(this, "还没有可撤销的记录。", "没有记录", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            logs.Sort();
            string latest = logs[logs.Count - 1];
            string stamp = System.IO.Path.GetFileNameWithoutExtension(latest).Replace("归类日志_", "");
            if (MessageBox.Show(this, "将按最近一次记录（" + stamp + "）把文件搬回原处。\n\n继续吗？",
                "撤销归类", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            SetBusy(true);
            _lblStatus.Text = "正在撤销…";
            var thread = new Thread(delegate()
            {
                int[] r = Core.UndoLog(latest);
                Ui(delegate
                {
                    SetBusy(false);
                    _progress.Style = ProgressBarStyle.Continuous;
                    _progress.Value = 0;
                    _lblStatus.Text = "已撤销最近一次归类：还原 " + r[0] + " 个文件";
                    string m = "已还原 " + r[0] + " 个文件" +
                               (r[1] > 0 ? "，" + r[1] + " 个未能还原（文件可能已被移动或删除）。" : "。");
                    MessageBox.Show(this, m, "撤销完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        private void ShowError(Exception ex)
        {
            SetBusy(false);
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = 0;
            _lblStatus.Text = "出错了";
            try
            {
                File.AppendAllText(System.IO.Path.Combine(_appDir, "错误日志.txt"),
                    "\n==== " + DateTime.Now + " ====\n" + ex + "\n", Encoding.UTF8);
            }
            catch { }
            MessageBox.Show(this, ex.Message + "\n\n详细信息已写入 错误日志.txt", "出错了",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // =================================================================== 规则窗口
    internal class RulesForm : Form
    {
        private readonly List<Core.Rule> _rules;
        private readonly ListBox _listBox;
        private readonly TextBox _text;
        private readonly Label _label;
        private int _current = -1;
        private readonly float _scale = 1f;

        public List<Core.Rule> ResultRules { get { return _rules; } }

        public RulesForm(List<Core.Rule> rules)
        {
            _rules = new List<Core.Rule>();
            foreach (var r in rules)
            {
                var copy = new Core.Rule(r.Name);
                copy.Keywords.AddRange(r.Keywords);
                _rules.Add(copy);
            }

            Text = "规则设置";
            BackColor = Color.FromArgb(243, 245, 249);
            Font = new Font("Microsoft YaHei UI", 9.5f);
            _scale = Core.SystemScale();
            ClientSize = new Size(S(760), S(540));
            MinimumSize = new Size(S(640), S(440));
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Icon = SystemIcons.Application;

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = P(16, 16, 16, 16);
            root.BackColor = BackColor;
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(40)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(28)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(48)));
            Controls.Add(root);

            var title = new Label();
            title.Text = "科目与关键词";
            title.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(27, 36, 48);
            title.AutoSize = true;
            root.Controls.Add(title, 0, 0);

            var sub = new Label();
            sub.Text = "文件名或正文中出现这些词，就会被归到该科目。一行一个关键词。";
            sub.ForeColor = Color.FromArgb(107, 118, 134);
            sub.AutoSize = true;
            root.Controls.Add(sub, 0, 1);

            var body = new TableLayoutPanel();
            body.Dock = DockStyle.Fill;
            body.BackColor = Color.White;
            body.Padding = P(12, 12, 12, 12);
            body.ColumnCount = 2;
            body.RowCount = 1;
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(150)));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.Controls.Add(body, 0, 2);

            var left = new TableLayoutPanel();
            left.Dock = DockStyle.Fill;
            left.BackColor = Color.White;
            left.ColumnCount = 1;
            left.RowCount = 2;
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, S(36)));
            body.Controls.Add(left, 0, 0);

            _listBox = new ListBox();
            _listBox.Dock = DockStyle.Fill;
            _listBox.BorderStyle = BorderStyle.FixedSingle;
            _listBox.Font = new Font("Microsoft YaHei UI", 10f);
            _listBox.SelectedIndexChanged += delegate { OnSelect(); };
            left.Controls.Add(_listBox, 0, 0);

            var btns = new FlowLayoutPanel();
            btns.Dock = DockStyle.Fill;
            btns.WrapContents = false;
            btns.BackColor = Color.White;
            left.Controls.Add(btns, 0, 1);

            var btnAdd = new Button();
            btnAdd.Text = "新增";
            btnAdd.FlatStyle = FlatStyle.Flat;
            btnAdd.FlatAppearance.BorderSize = 0;
            btnAdd.BackColor = Color.FromArgb(231, 235, 243);
            btnAdd.Size = new Size(S(62), S(28));
            btnAdd.Margin = P(0, 4, 6, 0);
            btnAdd.Click += delegate { AddSubject(); };
            btns.Controls.Add(btnAdd);

            var btnDel = new Button();
            btnDel.Text = "删除";
            btnDel.FlatStyle = FlatStyle.Flat;
            btnDel.FlatAppearance.BorderSize = 0;
            btnDel.BackColor = Color.FromArgb(231, 235, 243);
            btnDel.Size = new Size(S(62), S(28));
            btnDel.Margin = P(0, 4, 0, 0);
            btnDel.Click += delegate { DelSubject(); };
            btns.Controls.Add(btnDel);

            var right = new TableLayoutPanel();
            right.Dock = DockStyle.Fill;
            right.BackColor = Color.White;
            right.ColumnCount = 1;
            right.RowCount = 2;
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, S(28)));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            body.Controls.Add(right, 1, 0);

            _label = new Label();
            _label.Text = "关键词";
            _label.AutoSize = true;
            _label.ForeColor = Color.FromArgb(27, 36, 48);
            right.Controls.Add(_label, 0, 0);

            _text = new TextBox();
            _text.Multiline = true;
            _text.ScrollBars = ScrollBars.Vertical;
            _text.BorderStyle = BorderStyle.FixedSingle;
            _text.Font = new Font("Microsoft YaHei UI", 10f);
            _text.Dock = DockStyle.Fill;
            _text.AcceptsReturn = true;
            right.Controls.Add(_text, 0, 1);

            var foot = new FlowLayoutPanel();
            foot.Dock = DockStyle.Fill;
            foot.FlowDirection = FlowDirection.RightToLeft;
            foot.WrapContents = false;
            foot.BackColor = BackColor;
            foot.Padding = P(0, 8, 0, 0);
            root.Controls.Add(foot, 0, 3);

            var btnSave = new Button();
            btnSave.Text = "保存";
            btnSave.FlatStyle = FlatStyle.Flat;
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.BackColor = Color.FromArgb(47, 107, 255);
            btnSave.ForeColor = Color.White;
            btnSave.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            btnSave.Size = new Size(S(92), S(34));
            btnSave.Margin = P(8, 0, 0, 0);
            btnSave.Click += delegate { Save(); };
            foot.Controls.Add(btnSave);

            var btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.FlatStyle = FlatStyle.Flat;
            btnCancel.FlatAppearance.BorderSize = 0;
            btnCancel.BackColor = Color.FromArgb(231, 235, 243);
            btnCancel.Size = new Size(S(92), S(34));
            btnCancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            foot.Controls.Add(btnCancel);

            var btnDefault = new Button();
            btnDefault.Text = "恢复默认";
            btnDefault.FlatStyle = FlatStyle.Flat;
            btnDefault.FlatAppearance.BorderSize = 0;
            btnDefault.BackColor = Color.FromArgb(243, 245, 249);
            btnDefault.ForeColor = Color.FromArgb(107, 118, 134);
            btnDefault.Size = new Size(S(96), S(34));
            btnDefault.Click += delegate { RestoreDefault(); };
            foot.Controls.Add(btnDefault);

            FillList();
            if (_listBox.Items.Count > 0) _listBox.SelectedIndex = 0;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(Width, wa.Width - 40), Math.Min(Height, wa.Height - 40));
            Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2),
                                 wa.Top + Math.Max(0, (wa.Height - Height) / 2));
        }

        private int S(double v)
        {
            return (int)Math.Round(v * _scale);
        }

        private Padding P(double l, double t, double r, double b)
        {
            return new Padding(S(l), S(t), S(r), S(b));
        }

        private void FillList()
        {
            _listBox.Items.Clear();
            foreach (var r in _rules) _listBox.Items.Add(r.Name);
        }

        private void Commit()
        {
            if (_current < 0 || _current >= _rules.Count) return;
            var kws = new List<string>();
            string[] lines = _text.Text.Split(new string[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            foreach (var line in lines)
            {
                string k = line.Trim();
                if (k.Length > 0 && !kws.Contains(k)) kws.Add(k);
            }
            _rules[_current].Keywords = kws;
        }

        private void OnSelect()
        {
            Commit();
            int idx = _listBox.SelectedIndex;
            if (idx < 0) return;
            _current = idx;
            var rule = _rules[_current];
            _text.Text = string.Join(Environment.NewLine, rule.Keywords.ToArray());
            _label.Text = "「" + rule.Name + "」的关键词";
        }

        private void AddSubject()
        {
            using (var dlg = new InputForm("新增科目", "科目名称（比如：信息技术）"))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string name = dlg.Value;
                if (name.Length == 0) return;
                foreach (var r in _rules)
                {
                    if (r.Name == name)
                    {
                        MessageBox.Show(this, "已经有这个科目了。", "重复", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                }
                Commit();
                _rules.Add(new Core.Rule(name));
                FillList();
                _listBox.SelectedIndex = _rules.Count - 1;
                _text.Focus();
            }
        }

        private void DelSubject()
        {
            int idx = _listBox.SelectedIndex;
            if (idx < 0) return;
            string name = _rules[idx].Name;
            if (MessageBox.Show(this, "确定删除「" + name + "」和它的关键词？", "删除科目",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            _current = -1;
            _rules.RemoveAt(idx);
            _text.Text = "";
            FillList();
            if (_listBox.Items.Count > 0)
            {
                _listBox.SelectedIndex = Math.Min(idx, _listBox.Items.Count - 1);
            }
            else
            {
                _label.Text = "关键词";
            }
        }

        private void RestoreDefault()
        {
            if (MessageBox.Show(this, "将丢弃当前修改，恢复初始关键词规则。继续吗？", "恢复默认",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _rules.Clear();
            _rules.AddRange(Core.DefaultRules());
            _current = -1;
            FillList();
            _listBox.SelectedIndex = 0;
        }

        private void Save()
        {
            Commit();
            bool empty = _rules.Count == 0;
            if (empty)
            {
                MessageBox.Show(this, "至少要保留一个科目。", "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    // =================================================================== 输入框
    internal class InputForm : Form
    {
        private readonly TextBox _box;
        private readonly float _scale = 1f;
        public string Value { get { return _box.Text.Trim(); } }

        private int S(double v)
        {
            return (int)Math.Round(v * _scale);
        }

        public InputForm(string title, string label)
        {
            Text = title;
            BackColor = Color.FromArgb(243, 245, 249);
            Font = new Font("Microsoft YaHei UI", 9.5f);
            _scale = Core.SystemScale();
            ClientSize = new Size(S(360), S(150));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;

            var lbl = new Label();
            lbl.Text = label;
            lbl.AutoSize = true;
            lbl.ForeColor = Color.FromArgb(107, 118, 134);
            lbl.Location = new Point(S(18), S(18));
            Controls.Add(lbl);

            _box = new TextBox();
            _box.BorderStyle = BorderStyle.FixedSingle;
            _box.Font = new Font("Microsoft YaHei UI", 10f);
            _box.Location = new Point(S(18), S(46));
            _box.Width = S(324);
            Controls.Add(_box);

            var ok = new Button();
            ok.Text = "确定";
            ok.FlatStyle = FlatStyle.Flat;
            ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = Color.FromArgb(47, 107, 255);
            ok.ForeColor = Color.White;
            ok.Size = new Size(S(88), S(32));
            ok.Location = new Point(S(254), S(96));
            ok.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(ok);

            var cancel = new Button();
            cancel.Text = "取消";
            cancel.FlatStyle = FlatStyle.Flat;
            cancel.FlatAppearance.BorderSize = 0;
            cancel.BackColor = Color.FromArgb(231, 235, 243);
            cancel.Size = new Size(S(88), S(32));
            cancel.Location = new Point(S(158), S(96));
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
            Shown += delegate { _box.Focus(); };
        }
    }

    // =================================================================== 在线找卷
    internal class FindForm : Form
    {
        private readonly string _srcDir;
        private readonly string _dstDir;
        private readonly List<Core.Rule> _rules;
        private readonly bool _useType;
        public int DownloadedCount;

        private ComboBox _cmbSubject;
        private ComboBox _cmbKind;
        private ComboBox _cmbYear;
        private TextBox _txtKeyword;
        private TextBox _txtUrl;
        private ListView _list;
        private Label _lblStatus;
        private ProgressBar _progress;
        private Button _btnSearch;
        private Button _btnDownload;
        private CheckBox _chkAuto;
        private bool _busy;
        private readonly float _scale = 1f;

        private static readonly Color Bg = Color.FromArgb(243, 245, 249);
        private static readonly Color Txt = Color.FromArgb(27, 36, 48);
        private static readonly Color Muted = Color.FromArgb(107, 118, 134);
        private static readonly Color Accent = Color.FromArgb(47, 107, 255);

        public FindForm(string srcDir, string dstDir, List<Core.Rule> rules, bool useType)
        {
            _srcDir = srcDir;
            _dstDir = dstDir;
            _rules = rules;
            _useType = useType;

            Text = "在线找卷";
            BackColor = Bg;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            _scale = Core.SystemScale();
            ClientSize = new Size(S(940), S(680));
            MinimumSize = new Size(S(780), S(540));
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Icon = SystemIcons.Application;

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Bg;
            root.Padding = P(18, 12, 18, 10);
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(70)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(118)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(100)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(32)));
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildQuery(), 0, 1);
            root.Controls.Add(BuildResults(), 0, 2);
            root.Controls.Add(BuildDownload(), 0, 3);
            root.Controls.Add(BuildFooter(), 0, 4);
        }

        // ------------------------------------------------------ 布局

        private Control BuildHeader()
        {
            var p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Bg;
            p.Margin = P(0, 0, 0, 0);

            var title = new Label();
            title.Text = "在线找卷";
            title.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
            title.ForeColor = Txt;
            title.AutoSize = true;
            title.Location = new Point(S(2), S(10));
            p.Controls.Add(title);

            var sub = new Label();
            sub.Text = "搜浙江高考真题 / 模拟卷 · 直链可一键下载并自动归类";
            sub.Font = new Font("Microsoft YaHei UI", 9f);
            sub.ForeColor = Muted;
            sub.AutoSize = true;
            int tw = TextRenderer.MeasureText(title.Text, title.Font).Width;
            sub.Location = new Point(S(2) + tw + S(16), S(26));
            p.Controls.Add(sub);

            return p;
        }

        private Control BuildQuery()
        {
            var card = new Panel();
            card.Dock = DockStyle.Fill;
            card.BackColor = Color.White;
            card.Margin = P(0, 0, 0, 8);
            card.Padding = P(14, 8, 14, 8);

            var g = new TableLayoutPanel();
            g.Dock = DockStyle.Fill;
            g.BackColor = Color.White;
            g.ColumnCount = 1;
            g.RowCount = 2;
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, S(46)));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            card.Controls.Add(g);

            var row1 = new FlowLayoutPanel();
            row1.Dock = DockStyle.Fill;
            row1.WrapContents = false;
            row1.BackColor = Color.White;
            row1.Margin = P(0, 0, 0, 0);
            g.Controls.Add(row1, 0, 0);

            _cmbSubject = MakeCombo(new string[] { "数学", "语文", "英语", "物理", "化学", "生物", "政治", "历史", "地理", "技术", "综合" }, S(84));
            _cmbKind = MakeCombo(new string[] { "真题", "模拟卷", "不限" }, S(96));
            _cmbYear = MakeCombo(new string[] { "不限", "2026", "2025", "2024", "2023", "2022", "2021", "2020", "2019" }, S(80));
            _cmbSubject.SelectedIndex = 0;
            _cmbKind.SelectedIndex = 0;
            _cmbYear.SelectedIndex = 0;

            row1.Controls.Add(MakeLabel("科目", 0));
            row1.Controls.Add(_cmbSubject);
            row1.Controls.Add(MakeLabel("类别", S(8)));
            row1.Controls.Add(_cmbKind);
            row1.Controls.Add(MakeLabel("年份", S(8)));
            row1.Controls.Add(_cmbYear);
            row1.Controls.Add(MakeLabel("关键词", S(8)));

            _txtKeyword = new TextBox();
            _txtKeyword.BorderStyle = BorderStyle.FixedSingle;
            _txtKeyword.Font = new Font("Microsoft YaHei UI", 9.5f);
            _txtKeyword.Width = S(240);
            _txtKeyword.Margin = P(0, 8, 8, 0);
            _txtKeyword.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { DoSearch(); e.Handled = true; }
            };
            row1.Controls.Add(_txtKeyword);

            _btnSearch = MakeButton("搜索", true);
            _btnSearch.Size = new Size(S(92), S(32));
            _btnSearch.Margin = P(0, 7, 0, 0);
            _btnSearch.Click += delegate { DoSearch(); };
            row1.Controls.Add(_btnSearch);

            var row2 = new FlowLayoutPanel();
            row2.Dock = DockStyle.Fill;
            row2.WrapContents = false;
            row2.BackColor = Color.White;
            row2.Margin = P(0, 0, 0, 0);
            g.Controls.Add(row2, 0, 1);

            var tip = new Label();
            tip.Text = "也能直接去这些站找：";
            tip.AutoSize = true;
            tip.ForeColor = Muted;
            tip.Font = new Font("Microsoft YaHei UI", 8.5f);
            tip.Margin = P(0, 8, 6, 0);
            row2.Controls.Add(tip);

            row2.Controls.Add(MakeSiteButton("学科网", delegate { OpenSite("https://www.zxxk.com/search/?keyword=" + Uri.EscapeDataString(Query())); }));
            row2.Controls.Add(MakeSiteButton("21世纪教育网", delegate { OpenSite("https://www.21cnjy.com/search?keyword=" + Uri.EscapeDataString(Query())); }));
            row2.Controls.Add(MakeSiteButton("浙江教育考试院", delegate { OpenSite("https://www.zjzs.net/"); }));
            row2.Controls.Add(MakeSiteButton("百度", delegate { OpenSite("https://www.baidu.com/s?wd=" + Uri.EscapeDataString(Query())); }));

            var note = new Label();
            note.Text = "带登录/付费的站点无法自动下载，点按钮去浏览器里下，存回待整理文件夹就会自动归类。";
            note.AutoSize = true;
            note.ForeColor = Muted;
            note.Font = new Font("Microsoft YaHei UI", 8.5f);
            note.Margin = P(10, 9, 0, 0);
            row2.Controls.Add(note);

            return card;
        }

        private Control BuildResults()
        {
            var frame = new Panel();
            frame.Dock = DockStyle.Fill;
            frame.BackColor = Color.FromArgb(227, 232, 240);
            frame.Padding = P(1, 1, 1, 1);
            frame.Margin = P(0, 0, 0, 8);

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.BorderStyle = BorderStyle.None;
            _list.BackColor = Color.White;
            _list.ForeColor = Txt;
            _list.Font = new Font("Microsoft YaHei UI", 9.5f);
            _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _list.MultiSelect = false;

            var iml = new ImageList();
            iml.ImageSize = new Size(1, S(28));
            iml.ColorDepth = ColorDepth.Depth32Bit;
            _list.SmallImageList = iml;

            _list.Columns.Add("标题", S(520));
            _list.Columns.Add("来源", S(130));
            _list.Columns.Add("链接", S(280));
            _list.DoubleClick += delegate { OpenSelected(); };
            _list.SelectedIndexChanged += delegate
            {
                if (_list.SelectedItems.Count > 0)
                {
                    var hit = (Core.PaperHit)_list.SelectedItems[0].Tag;
                    if (hit != null) _txtUrl.Text = hit.Url;
                }
            };
            _list.Resize += delegate
            {
                int rest = _list.ClientSize.Width - S(130) - S(4);
                if (rest > S(500))
                {
                    _list.Columns[0].Width = (int)(rest * 0.55);
                    _list.Columns[2].Width = rest - _list.Columns[0].Width;
                }
            };

            frame.Controls.Add(_list);
            return frame;
        }

        private Control BuildDownload()
        {
            var card = new Panel();
            card.Dock = DockStyle.Fill;
            card.BackColor = Color.White;
            card.Margin = P(0, 0, 0, 6);
            card.Padding = P(14, 8, 14, 8);

            var g = new TableLayoutPanel();
            g.Dock = DockStyle.Fill;
            g.BackColor = Color.White;
            g.ColumnCount = 2;
            g.RowCount = 2;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(150)));
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, S(34)));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            card.Controls.Add(g);

            _txtUrl = new TextBox();
            _txtUrl.BorderStyle = BorderStyle.FixedSingle;
            _txtUrl.Font = new Font("Microsoft YaHei UI", 9.5f);
            _txtUrl.Dock = DockStyle.Fill;
            _txtUrl.Margin = P(0, 2, 8, 2);
            g.Controls.Add(_txtUrl, 0, 0);

            _btnDownload = MakeButton("下载并归类", true);
            _btnDownload.Dock = DockStyle.Fill;
            _btnDownload.Margin = P(0, 2, 0, 2);
            _btnDownload.Click += delegate { DoDownload(); };
            g.Controls.Add(_btnDownload, 1, 0);

            var opts = new FlowLayoutPanel();
            opts.Dock = DockStyle.Fill;
            opts.WrapContents = false;
            opts.BackColor = Color.White;
            opts.Margin = P(0, 0, 0, 0);
            g.Controls.Add(opts, 0, 1);
            g.SetColumnSpan(opts, 2);

            _chkAuto = new CheckBox();
            _chkAuto.Text = "下载后自动归到对应科目文件夹";
            _chkAuto.Checked = true;
            _chkAuto.AutoSize = true;
            _chkAuto.ForeColor = Txt;
            _chkAuto.Margin = P(0, 4, 18, 0);
            opts.Controls.Add(_chkAuto);

            var hint = new Label();
            hint.Text = "下载先存到：" + _srcDir + "　（找不到科目就留在这里）";
            hint.AutoSize = true;
            hint.ForeColor = Muted;
            hint.Font = new Font("Microsoft YaHei UI", 8.5f);
            hint.Margin = P(0, 6, 0, 0);
            opts.Controls.Add(hint);

            return card;
        }

        private Control BuildFooter()
        {
            var p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Bg;
            p.Margin = P(0, 0, 0, 0);

            _lblStatus = new Label();
            _lblStatus.AutoSize = false;
            _lblStatus.Dock = DockStyle.Left;
            _lblStatus.Width = S(760);
            _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblStatus.ForeColor = Muted;
            _lblStatus.Font = new Font("Microsoft YaHei UI", 8.5f);
            _lblStatus.Text = "选好条件点「搜索」，双击结果可在浏览器打开";
            p.Controls.Add(_lblStatus);

            _progress = new ProgressBar();
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Width = S(180);
            _progress.Height = S(12);
            var wrap = new Panel();
            wrap.Dock = DockStyle.Right;
            wrap.Width = S(190);
            wrap.BackColor = Bg;
            wrap.Controls.Add(_progress);
            _progress.Location = new Point(0, S(8));
            p.Controls.Add(wrap);

            return p;
        }

        private Label MakeLabel(string text, int leftMargin)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.ForeColor = Txt;
            l.Margin = new Padding(S(leftMargin), S(10), S(6), 0);
            return l;
        }

        private ComboBox MakeCombo(string[] items, int width)
        {
            var c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Font = new Font("Microsoft YaHei UI", 9.5f);
            c.Width = width;
            c.Margin = P(0, 8, 0, 0);
            c.Items.AddRange(items);
            return c;
        }

        private Button MakeButton(string text, bool primary)
        {
            var b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.Font = new Font("Microsoft YaHei UI", 9.5f, primary ? FontStyle.Bold : FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            if (primary)
            {
                b.BackColor = Accent;
                b.ForeColor = Color.White;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(31, 85, 224);
            }
            else
            {
                b.BackColor = Color.FromArgb(231, 235, 243);
                b.ForeColor = Txt;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 226, 238);
            }
            return b;
        }

        private Button MakeSiteButton(string text, EventHandler onClick)
        {
            var b = MakeButton(text, false);
            b.AutoSize = false;
            b.Size = new Size(S(112), S(26));
            b.Font = new Font("Microsoft YaHei UI", 8.5f);
            b.Margin = P(0, 4, 6, 0);
            b.Click += onClick;
            return b;
        }

        private int S(double v)
        {
            return (int)Math.Round(v * _scale);
        }

        private Padding P(double l, double t, double r, double b)
        {
            return new Padding(S(l), S(t), S(r), S(b));
        }

        // ------------------------------------------------------ 搜索

        private string Query()
        {
            var parts = new List<string>();
            parts.Add("浙江");
            string year = _cmbYear.SelectedItem as string;
            if (year != null && year != "不限") parts.Add(year);
            parts.Add("高考");
            string kind = _cmbKind.SelectedItem as string;
            if (kind == "真题") parts.Add("真题");
            else if (kind == "模拟卷") { parts.Add("高三"); parts.Add("模拟卷"); }
            string subject = _cmbSubject.SelectedItem as string;
            if (!string.IsNullOrEmpty(subject) && subject != "综合") parts.Add(subject);
            string kw = _txtKeyword.Text.Trim();
            if (kw.Length > 0) parts.Add(kw);
            return string.Join(" ", parts.ToArray());
        }

        private void DoSearch()
        {
            if (_busy) return;
            string subject = _cmbSubject.SelectedItem as string;
            string kind = _cmbKind.SelectedItem as string;
            string year = _cmbYear.SelectedItem as string;
            string kw = _txtKeyword.Text.Trim();

            SetBusy(true);
            _list.Items.Clear();
            _lblStatus.Text = "正在搜索浙江" + subject + "…";
            _progress.Style = ProgressBarStyle.Marquee;

            var t = new Thread(delegate()
            {
                var hits = Core.SearchShijuan1(subject, kind, year, kw);
                var jx = Core.SearchJiaoxi(subject, kind, year, kw);
                hits.AddRange(jx);
                Ui(delegate { FillResults(hits); });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void FillResults(List<Core.PaperHit> hits)
        {
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = 0;
            SetBusy(false);
            _list.BeginUpdate();
            _list.Items.Clear();
            int added = 0;
            foreach (var h in hits)
            {
                string t = h.Title;
                if (t.Length > 100) t = t.Substring(0, 100) + "…";
                var it = new ListViewItem((h.Downloadable ? "⬇ " : "") + t);
                it.SubItems.Add(h.Source);
                it.SubItems.Add(h.Url.Length > 90 ? h.Url.Substring(0, 90) + "…" : h.Url);
                it.Tag = h;
                _list.Items.Add(it);
                added++;
            }
            _list.EndUpdate();

            _lblStatus.Text = added == 0
                ? "没搜到，换个年份或把关键词改短一点试试"
                : "找到 " + added + " 条 · 带⬇的可直接下载并自动归类，其余点开网页下载";
        }

        // ------------------------------------------------------ 下载

        private void DoDownload()
        {
            if (_busy) return;

            Core.PaperHit hit = null;
            if (_list.SelectedItems.Count > 0) hit = _list.SelectedItems[0].Tag as Core.PaperHit;

            if (hit != null && !hit.Downloadable)
            {
                OpenSite(hit.Url);
                MessageBox.Show(this,
                    "「" + hit.Source + "」的资料要登录或下载券才能下。\n已经帮你打开网页，下好后把文件放进待整理文件夹，程序会自动归类。",
                    "需要在网页里下载", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string url = _txtUrl.Text.Trim();
            if (hit == null && url.Length == 0)
            {
                MessageBox.Show(this, "先在上面选中一条结果，或粘贴以 http 开头的文件链接。", "没有链接",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (hit == null && !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "链接要以 http:// 或 https:// 开头。", "链接不对",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SetBusy(true);
            _lblStatus.Text = "正在下载…";
            _progress.Style = ProgressBarStyle.Marquee;

            var rules = _rules;
            string src = _srcDir;
            string dst = _dstDir;
            bool auto = _chkAuto.Checked;
            bool useType = _useType;

            Core.DownloadProgress = delegate(long bytes)
            {
                Ui(delegate
                {
                    if (!IsDisposed)
                        _lblStatus.Text = "正在下载… " + (bytes / 1024) + " KB（站点限速，请耐心等）";
                });
            };

            var t = new Thread(delegate()
            {
                var r = hit != null
                    ? Core.DownloadPaper(hit, src, dst, rules, auto, useType)
                    : Core.DownloadFile(url, src, dst, rules, auto, useType);
                Ui(delegate { FinishDownload(r); });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void FinishDownload(Core.DownloadResult r)
        {
            Core.DownloadProgress = null;
            SetBusy(false);
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = 0;

            if (!r.Ok)
            {
                _lblStatus.Text = "下载失败";
                MessageBox.Show(this, r.Message, "没能下载", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DownloadedCount++;
            _lblStatus.Text = "已下载：" + Path.GetFileName(r.FilePath);
            string msg = "已保存到：\n" + r.FilePath;
            if (r.Subject.Length > 0) msg += "\n\n已自动放进「" + r.Subject + "」文件夹。";
            else msg += "\n\n没能判断科目，文件先留在待整理文件夹。";

            if (MessageBox.Show(this, msg + "\n\n要打开文件所在位置吗？", "下载完成",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                try { Process.Start("explorer.exe", "/select,\"" + r.FilePath + "\""); }
                catch { }
            }
        }

        private void OpenSelected()
        {
            if (_list.SelectedItems.Count == 0) return;
            var hit = (Core.PaperHit)_list.SelectedItems[0].Tag;
            if (hit != null) OpenSite(hit.Url);
        }

        private void OpenSite(string url)
        {
            try { Process.Start(url); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "打不开浏览器", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnSearch.Enabled = !busy;
            _btnDownload.Enabled = !busy;
            _cmbSubject.Enabled = !busy;
            _cmbKind.Enabled = !busy;
            _cmbYear.Enabled = !busy;
            _txtKeyword.Enabled = !busy;
            _txtUrl.Enabled = !busy;
            UseWaitCursor = busy;
        }

        private void Ui(MethodInvoker action)
        {
            try
            {
                if (!IsDisposed) BeginInvoke(action);
            }
            catch { }
        }
    }

    // =================================================================== 英语翻译
    internal class TranslateForm : Form
    {
        private ComboBox _cmbMode;
        private TextBox _txtSrc;
        private TextBox _txtDst;
        private Label _lblStatus;
        private Button _btnGo;
        private Button _btnFile;
        private Button _btnPaste;
        private Button _btnCopy;
        private bool _busy;
        private readonly float _scale = 1f;

        private static readonly Color Bg = Color.FromArgb(243, 245, 249);
        private static readonly Color Txt = Color.FromArgb(27, 36, 48);
        private static readonly Color Muted = Color.FromArgb(107, 118, 134);
        private static readonly Color Accent = Color.FromArgb(47, 107, 255);

        public TranslateForm()
        {
            Text = "英语翻译";
            BackColor = Bg;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            _scale = Core.SystemScale();
            ClientSize = new Size(S(1020), S(690));
            MinimumSize = new Size(S(840), S(540));
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Icon = SystemIcons.Application;
            AllowDrop = true;
            DragEnter += delegate(object s, DragEventArgs e)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0) LoadFile(files[0]);
            };

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = Bg;
            root.Padding = P(18, 12, 18, 10);
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(62)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(48)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(28)));
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildToolbar(), 0, 1);
            root.Controls.Add(BuildBody(), 0, 2);
            root.Controls.Add(BuildStatus(), 0, 3);
        }

        private Control BuildHeader()
        {
            var p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Bg;

            var title = new Label();
            title.Text = "英语翻译";
            title.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
            title.ForeColor = Txt;
            title.AutoSize = true;
            title.Location = new Point(S(2), S(4));
            p.Controls.Add(title);

            var sub = new Label();
            sub.Text = "扫文档 / 图片 → 中文；离线词库 " + Core.DictCount() + " 条（高考 3500 词）";
            sub.Font = new Font("Microsoft YaHei UI", 9f);
            sub.ForeColor = Muted;
            sub.AutoSize = true;
            int tw = TextRenderer.MeasureText(title.Text, title.Font).Width;
            sub.Location = new Point(S(2) + tw + S(16), S(18));
            p.Controls.Add(sub);
            return p;
        }

        private Control BuildToolbar()
        {
            var card = new Panel();
            card.Dock = DockStyle.Fill;
            card.BackColor = Color.White;
            card.Margin = P(0, 0, 0, 8);
            card.Padding = P(12, 7, 12, 7);

            var g = new TableLayoutPanel();
            g.Dock = DockStyle.Fill;
            g.BackColor = Color.White;
            g.ColumnCount = 2;
            g.RowCount = 1;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(312)));
            card.Controls.Add(g);

            var left = new FlowLayoutPanel();
            left.Dock = DockStyle.Fill;
            left.WrapContents = false;
            left.BackColor = Color.White;
            left.Margin = new Padding(0);
            g.Controls.Add(left, 0, 0);

            var modeLabel = new Label();
            modeLabel.Text = "模式";
            modeLabel.AutoSize = true;
            modeLabel.ForeColor = Txt;
            modeLabel.Margin = P(0, 10, 6, 0);
            left.Controls.Add(modeLabel);

            _cmbMode = new ComboBox();
            _cmbMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbMode.Font = new Font("Microsoft YaHei UI", 9.5f);
            _cmbMode.Width = S(190);
            _cmbMode.Margin = P(0, 7, 12, 0);
            _cmbMode.Items.AddRange(new object[] { "整句翻译（联网）", "逐词释义（离线词库）" });
            _cmbMode.SelectedIndex = 0;
            left.Controls.Add(_cmbMode);

            _btnFile = MakeButton("选择文件…", false);
            _btnFile.Size = new Size(S(100), S(30));
            _btnFile.Margin = P(0, 4, 8, 0);
            _btnFile.Click += delegate { PickFile(); };
            left.Controls.Add(_btnFile);

            _btnPaste = MakeButton("粘贴", false);
            _btnPaste.Size = new Size(S(68), S(30));
            _btnPaste.Margin = P(0, 4, 8, 0);
            _btnPaste.Click += delegate
            {
                if (Clipboard.ContainsText()) _txtSrc.Text = Clipboard.GetText();
                _lblStatus.Text = "已粘贴 " + _txtSrc.Text.Length + " 个字符";
            };
            left.Controls.Add(_btnPaste);

            var clear = MakeButton("清空", false);
            clear.Size = new Size(S(68), S(30));
            clear.Margin = P(0, 4, 0, 0);
            clear.Click += delegate { _txtSrc.Text = ""; _txtDst.Text = ""; _lblStatus.Text = "已清空"; };
            left.Controls.Add(clear);

            var right = new FlowLayoutPanel();
            right.Dock = DockStyle.Fill;
            right.WrapContents = false;
            right.BackColor = Color.White;
            right.Margin = new Padding(0);
            g.Controls.Add(right, 1, 0);

            _btnGo = MakeButton("翻译", true);
            _btnGo.Size = new Size(S(92), S(30));
            _btnGo.Margin = P(0, 4, 8, 0);
            _btnGo.Click += delegate { DoTranslate(); };
            right.Controls.Add(_btnGo);

            _btnCopy = MakeButton("复制译文", false);
            _btnCopy.Size = new Size(S(96), S(30));
            _btnCopy.Margin = P(0, 4, 8, 0);
            _btnCopy.Click += delegate
            {
                if (_txtDst.Text.Length > 0)
                {
                    Clipboard.SetText(_txtDst.Text);
                    _lblStatus.Text = "译文已复制";
                }
            };
            right.Controls.Add(_btnCopy);

            var save = MakeButton("保存译文", false);
            save.Size = new Size(S(96), S(30));
            save.Margin = P(0, 4, 0, 0);
            save.Click += delegate
            {
                if (_txtDst.Text.Length == 0) return;
                using (var dlg = new SaveFileDialog())
                {
                    dlg.Filter = "文本文件|*.txt";
                    dlg.FileName = "译文.txt";
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        File.WriteAllText(dlg.FileName, _txtDst.Text, new UTF8Encoding(false));
                        _lblStatus.Text = "已保存：" + dlg.FileName;
                    }
                }
            };
            right.Controls.Add(save);

            return card;
        }

        private Control BuildBody()
        {
            var g = new TableLayoutPanel();
            g.Dock = DockStyle.Fill;
            g.BackColor = Bg;
            g.ColumnCount = 2;
            g.RowCount = 1;
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            g.Margin = P(0, 0, 0, 6);

            _txtSrc = new TextBox();
            _txtSrc.Multiline = true;
            _txtSrc.ScrollBars = ScrollBars.Both;
            _txtSrc.BorderStyle = BorderStyle.None;
            _txtSrc.Font = new Font("Segoe UI", 10f);
            _txtSrc.BackColor = Color.White;
            _txtSrc.ForeColor = Txt;

            _txtDst = new TextBox();
            _txtDst.Multiline = true;
            _txtDst.ScrollBars = ScrollBars.Both;
            _txtDst.BorderStyle = BorderStyle.None;
            _txtDst.Font = new Font("Microsoft YaHei UI", 10f);
            _txtDst.BackColor = Color.FromArgb(250, 251, 253);
            _txtDst.ForeColor = Txt;
            _txtDst.ReadOnly = true;

            g.Controls.Add(MakePane("原文（可直接粘贴，或拖一个文件进来）", _txtSrc), 0, 0);
            g.Controls.Add(MakePane("译文", _txtDst), 1, 0);
            return g;
        }

        private Control MakePane(string caption, TextBox box)
        {
            var frame = new Panel();
            frame.Dock = DockStyle.Fill;
            frame.BackColor = Color.FromArgb(227, 232, 240);
            frame.Padding = P(1, 1, 1, 1);
            frame.Margin = P(0, 0, S(8), 0);

            var card = new Panel();
            card.Dock = DockStyle.Fill;
            card.BackColor = Color.White;
            frame.Controls.Add(card);

            var lbl = new Label();
            lbl.Text = caption;
            lbl.Dock = DockStyle.Top;
            lbl.Height = S(26);
            lbl.ForeColor = Muted;
            lbl.Font = new Font("Microsoft YaHei UI", 8.5f);
            lbl.Padding = P(10, 6, 0, 0);
            card.Controls.Add(lbl);

            var wrap = new Panel();
            wrap.Dock = DockStyle.Fill;
            wrap.Padding = P(10, 2, 10, 10);
            wrap.BackColor = Color.White;
            box.Dock = DockStyle.Fill;
            wrap.Controls.Add(box);
            card.Controls.Add(wrap);
            wrap.BringToFront();
            return frame;
        }

        private Control BuildStatus()
        {
            _lblStatus = new Label();
            _lblStatus.Dock = DockStyle.Fill;
            _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblStatus.ForeColor = Muted;
            _lblStatus.Font = new Font("Microsoft YaHei UI", 8.5f);
            _lblStatus.Text = "支持 txt / md / docx / pdf / 图片；图片和 PDF 会先自动识别文字";
            return _lblStatus;
        }

        private Button MakeButton(string text, bool primary)
        {
            var b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.Font = new Font("Microsoft YaHei UI", 9.5f, primary ? FontStyle.Bold : FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            if (primary)
            {
                b.BackColor = Accent;
                b.ForeColor = Color.White;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(31, 85, 224);
            }
            else
            {
                b.BackColor = Color.FromArgb(231, 235, 243);
                b.ForeColor = Txt;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 226, 238);
            }
            return b;
        }

        private int S(double v) { return (int)Math.Round(v * _scale); }
        private Padding P(double l, double t, double r, double b) { return new Padding(S(l), S(t), S(r), S(b)); }

        // 演示 / 自检入口：加载文件后自动翻一次
        public void Demo(string path)
        {
            LoadFile(path);
            int tries = 0;
            var timer = new System.Windows.Forms.Timer();
            timer.Interval = 800;
            timer.Tick += delegate
            {
                tries++;
                if (_busy || tries > 90) return;
                if (_txtSrc.Text.Length > 0 && _txtDst.Text.Length == 0)
                {
                    timer.Stop();
                    DoTranslate();
                }
            };
            timer.Start();
        }

        // ------------------------------------------------------ 文件 / 翻译

        private void PickFile()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "文档和图片|*.txt;*.md;*.csv;*.docx;*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.webp|所有文件|*.*";
                if (dlg.ShowDialog(this) == DialogResult.OK) LoadFile(dlg.FileName);
            }
        }

        private void LoadFile(string path)
        {
            if (_busy) return;
            SetBusy(true);
            _lblStatus.Text = "正在读取 " + Path.GetFileName(path) + "…";
            var t = new Thread(delegate()
            {
                string text = "";
                string err = "";
                try
                {
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    if (ext == ".txt" || ext == ".md" || ext == ".csv")
                        text = File.ReadAllText(path, Encoding.UTF8);
                    else if (ext == ".docx")
                        text = Core.ExtractText(path);
                    else if (ext == ".pdf" || ext == ".jpg" || ext == ".jpeg"
                             || ext == ".png" || ext == ".bmp" || ext == ".webp")
                        text = Core.FixOcrEnglish(Core.OcrText(new FileInfo(path)));
                    else
                        err = "这个格式暂时不支持，试试 txt / docx / pdf / 图片。";
                }
                catch (Exception ex) { err = ex.Message; }

                Ui(delegate
                {
                    SetBusy(false);
                    if (text.Length == 0 && err.Length == 0) err = "没读到文字（图片可能太模糊，或 PDF 是空白的）。";
                    if (err.Length > 0)
                    {
                        _lblStatus.Text = err;
                        MessageBox.Show(this, err, "读取失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    _txtSrc.Text = text;
                    _lblStatus.Text = "已读取 " + text.Length + " 个字符，点「翻译」开始";
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void DoTranslate()
        {
            if (_busy) return;
            string text = _txtSrc.Text.Trim();
            if (text.Length == 0)
            {
                MessageBox.Show(this, "先粘贴英文，或选一个文件。", "没有内容",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (Regex.IsMatch(text, "[\\u4e00-\\u9fa5]{8,}") && _cmbMode.SelectedIndex == 0)
            {
                if (MessageBox.Show(this, "这段里中文不少，确定是英文原文吗？继续翻译？", "确认",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            }

            bool online = _cmbMode.SelectedIndex == 0;
            SetBusy(true);
            _lblStatus.Text = online ? "正在联网翻译…（长文要等一会儿）" : "正在查词库…";
            _txtDst.Text = "";

            var t = new Thread(delegate()
            {
                string result = "";
                string status = "";
                if (online)
                {
                    string note;
                    result = Core.TranslateText(text, out note);
                    status = note.Length > 0 ? note : "翻译完成（免费接口，单次别太长）";
                    if (result.Length == 0 || result.IndexOf("[这段没翻成]") >= 0)
                    {
                        int total, found;
                        string gloss = Core.GlossText(text, out total, out found);
                        if (gloss.Length > 0 && result.Length == 0)
                        {
                            result = gloss;
                            status = "联网翻译不可用，已改用本地词库逐词释义（命中 " + found + "/" + total + " 词）";
                        }
                    }
                }
                else
                {
                    int total, found;
                    result = Core.GlossText(text, out total, out found);
                    if (result.Length == 0)
                        status = "词库里没找到这些词，或者没加载到词库文件。";
                    else
                        status = "共 " + total + " 个不同单词，词库命中 " + found + " 个";
                }

                Ui(delegate
                {
                    SetBusy(false);
                    _txtDst.Text = result;
                    _lblStatus.Text = status;
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnGo.Enabled = !busy;
            _btnFile.Enabled = !busy;
            _btnPaste.Enabled = !busy;
            _cmbMode.Enabled = !busy;
            UseWaitCursor = busy;
        }

        private void Ui(MethodInvoker action)
        {
            try { if (!IsDisposed) BeginInvoke(action); }
            catch { }
        }
    }

    // =================================================================== 入口
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
#if CLI
            CliMain(args);
#else
            try { SetProcessDPIAware(); }
            catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Fatal(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Fatal(e.ExceptionObject as Exception); };
            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                Fatal(ex);
            }
#endif
        }

#if CLI
        private static void CliMain(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            if (args.Length > 0 && args[0] == "search")
            {
                string q = args.Length > 1 ? args[1] : "浙江 高考 数学 真题 pdf";
                var hits = Core.SearchBing(q, 20);
                foreach (var h in hits) Console.WriteLine(h.Title + "\n    " + h.Link);
                Console.WriteLine("count=" + hits.Count);
                return;
            }

            if (args.Length > 0 && args[0] == "probe")
            {
                string appDir0 = AppDomain.CurrentDomain.BaseDirectory;
                Core.OcrScriptPath = Path.Combine(appDir0, "ocr.ps1");
                Core.OcrCacheDir = Path.Combine(appDir0, "OCR缓存");
                Core.OcrEnabled = true;
                var fi0 = new FileInfo(args[1]);
                string ocr0 = Core.OcrText(fi0);
                Console.WriteLine("ocrlen=" + ocr0.Length);
                if (ocr0.Length > 0) Console.WriteLine(ocr0.Substring(0, Math.Min(160, ocr0.Length)));
                var rs0 = Core.LoadRules(Path.Combine(appDir0, "规则.txt"));
                var fd0 = Core.DetectSubject(Path.GetFileNameWithoutExtension(fi0.Name), fi0.Directory.Name, ocr0, rs0, true);
                Console.WriteLine("subject=" + fd0.Subject + " score=" + fd0.Score + " ev=" + fd0.Evidence);
                return;
            }

            if (args.Length > 0 && args[0] == "ui")
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                Core.DictPath = Path.Combine(dir, "词库", "ecdict.tsv");
                Core.OcrScriptPath = Path.Combine(dir, "ocr.ps1");
                Core.OcrCacheDir = Path.Combine(dir, "OCR缓存");
                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var tf = new TranslateForm();
                if (args.Length > 1) tf.Demo(args[1]);
                Application.Run(tf);
                return;
            }

            if (args.Length > 0 && args[0] == "dict")
            {
                Core.DictPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "词库", "ecdict.tsv");
                Console.WriteLine(Core.Lookup(args.Length > 1 ? args[1] : "hello"));
                return;
            }

            if (args.Length > 0 && args[0] == "gloss")
            {
                Core.DictPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "词库", "ecdict.tsv");
                int total, found;
                Console.WriteLine(Core.GlossText(args.Length > 1 ? args[1] : "hello world", out total, out found));
                Console.WriteLine("total=" + total + " found=" + found);
                return;
            }

            if (args.Length > 0 && args[0] == "translate")
            {
                string note;
                Console.WriteLine(Core.TranslateText(args.Length > 1 ? args[1] : "hello world", out note));
                Console.WriteLine("note=" + note);
                return;
            }

            if (args.Length > 0 && args[0] == "ocr")
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                Core.OcrScriptPath = Path.Combine(dir, "ocr.ps1");
                Core.OcrCacheDir = Path.Combine(dir, "OCR缓存");
                Core.DictPath = Path.Combine(dir, "词库", "ecdict.tsv");
                string raw = Core.OcrText(new FileInfo(args[1]));
                string fixedText = Core.FixOcrEnglish(raw);
                Console.WriteLine("--- RAW ---");
                Console.WriteLine(raw);
                Console.WriteLine("--- FIXED ---");
                Console.WriteLine(fixedText);
                string note;
                Console.WriteLine("--- ZH ---");
                Console.WriteLine(Core.TranslateText(fixedText, out note));
                Console.WriteLine("note=" + note);
                return;
            }

            if (args.Length > 0 && args[0] == "papers")
            {
                string subject = args.Length > 1 ? args[1] : "数学";
                string kind = args.Length > 2 ? args[2] : "真题";
                string year = args.Length > 3 ? args[3] : "不限";
                string kw = args.Length > 4 ? args[4] : "";
                var list = Core.SearchShijuan1(subject, kind, year, kw);
                var jx = Core.SearchJiaoxi(subject, kind, year, kw);
                list.AddRange(jx);
                foreach (var h in list) Console.WriteLine("[" + h.Source + "] " + h.Title + "\n    " + h.Url);
                Console.WriteLine("total=" + list.Count);
                return;
            }

            if (args.Length > 0 && args[0] == "getpaper")
            {
                string pageUrl = args.Length > 1 ? args[1] : "";
                string save = args.Length > 2 ? args[2] : Path.Combine(Path.GetTempPath(), "paper_test");
                string dst2 = args.Length > 3 ? args[3] : Path.Combine(Path.GetTempPath(), "paper_dst");
                var ph = new Core.PaperHit();
                ph.Title = "测试试卷";
                ph.Url = pageUrl;
                ph.Source = "第一试卷网";
                ph.Downloadable = true;
                var rules3 = Core.LoadRules(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "规则.txt"));
                var dr2 = Core.DownloadPaper(ph, save, dst2, rules3, false, false);
                Console.WriteLine("ok=" + dr2.Ok + " subject=" + dr2.Subject + " path=" + dr2.FilePath);
                Console.WriteLine("msg=" + dr2.Message);
                return;
            }

            if (args.Length > 0 && args[0] == "download")
            {
                string url = args.Length > 1 ? args[1] : "";
                string save = args.Length > 2 ? args[2] : Path.Combine(Path.GetTempPath(), "dl_test");
                bool auto = args.Length > 3 && args[3] == "auto";
                var dlRules = Core.LoadRules(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "规则.txt"));
                var dr = Core.DownloadFile(url, save, Path.Combine(Path.GetTempPath(), "dl_dst"), dlRules, auto, false);
                Console.WriteLine("ok=" + dr.Ok + " subject=" + dr.Subject + " path=" + dr.FilePath);
                Console.WriteLine("msg=" + dr.Message);
                return;
            }

            string src = args.Length > 1 ? args[1] : "";
            string dst = args.Length > 2 ? args[2] : "";
            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            Core.OcrScriptPath = Path.Combine(appDir, "ocr.ps1");
            Core.OcrCacheDir = Path.Combine(appDir, "OCR缓存");
            Core.OcrEnabled = true;
            var rules = Core.LoadRules(Path.Combine(appDir, "规则.txt"));

            var files = Core.EnumerateFiles(src, true, new string[] { dst });
            Console.WriteLine("=== 扫描到 " + files.Count + " 个文件 ===");
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (var f in files)
            {
                Core.Finding r = Core.ScanOne(f, rules, true);
                Console.WriteLine(Pad(f.Name, 44) + Pad(r.Subject, 8) + Pad(r.Confidence, 5) + Pad(r.Type, 5) + r.Evidence);
                if (r.Subject != Core.Unknown)
                    pairs.Add(new KeyValuePair<string, string>(f.FullName,
                        Core.BuildTarget(dst, r.Subject, r.Type, f.Name, false)));
            }

            var results = Core.Execute(pairs, "move");
            Console.WriteLine("\n=== 移动成功 " + results.Count(x => x.Status == "成功") + " / " + pairs.Count + " ===");
            if (Directory.Exists(dst))
            {
                foreach (var d in Directory.GetDirectories(dst))
                {
                    var names = Directory.GetFiles(d).Select(Path.GetFileName).ToArray();
                    Console.WriteLine("[" + Path.GetFileName(d) + "] " + string.Join(" | ", names));
                }
            }

            string log = Core.WriteLog(results, Path.Combine(appDir, "归类日志"));
            int[] undo = Core.UndoLog(log);
            Console.WriteLine("\n=== 撤销：还原 " + undo[0] + " 个，失败 " + undo[1] + " 个 ===");
            Console.WriteLine("待整理剩余：" + Directory.GetFiles(src).Length + " 个");
        }

        private static string Pad(string s, int width)
        {
            int len = 0;
            foreach (char c in s) len += (c > 127 ? 2 : 1);
            int pad = width - len;
            return s + new string(' ', pad > 0 ? pad : 1);
        }
#endif

        private static void Fatal(Exception ex)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "错误日志.txt"),
                    "\n" + DateTime.Now + "\n" + ex + "\n", Encoding.UTF8);
            }
            catch { }
            try
            {
                MessageBox.Show(ex == null ? "未知错误" : ex.Message, "文件归类助手 启动失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }
}
