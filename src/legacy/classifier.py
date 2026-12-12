# -*- coding: utf-8 -*-
"""文件归类助手 —— 识别与执行内核（不依赖界面，可单独测试）"""

from __future__ import annotations

import csv
import json
import os
import shutil
import warnings
from collections import defaultdict
from datetime import datetime
from pathlib import Path

warnings.filterwarnings("ignore")

SUBJECTS = ["语文", "数学", "英语", "物理", "化学", "生物", "政治", "历史", "地理", "技术"]
UNKNOWN = "未分类"

# ---------------------------------------------------------------- 默认规则

DEFAULT_RULES = {
    "语文": ["语文", "作文", "文言文", "古诗", "默写", "语言文字运用", "现代文阅读",
             "诗歌鉴赏", "红楼梦", "论语", "小说阅读", "散文", "议论文"],
    "数学": ["数学", "函数", "导数", "圆锥曲线", "数列", "三角函数", "立体几何",
             "解析几何", "向量", "不等式", "排列组合", "概率", "复数", "集合",
             "二项式", "极坐标", "参数方程"],
    "英语": ["英语", "English", "听力", "完形", "七选五", "语法填空", "读后续写",
             "应用文", "阅读理解", "词汇", "续写", "写作批改", "听说"],
    "物理": ["物理", "力学", "电磁", "热力学", "光学", "动量", "电场", "磁场",
             "机械波", "牛顿", "能量守恒", "恒定电流", "交变电流", "圆周运动",
             "万有引力", "原子物理"],
    "化学": ["化学", "有机合成", "无机", "元素周期", "电化学", "水解", "氧化还原",
             "化学方程式", "物质结构", "实验", "烃", "卤素", "溶液", "反应原理"],
    "生物": ["生物", "细胞", "遗传", "光合", "呼吸作用", "生态系统", "基因",
             "蛋白质", "酶", "神经调节", "免疫", "种群", "群落", "发酵"],
    "政治": ["政治", "思想政治", "经济生活", "哲学", "文化生活", "法治", "时政",
             "矛盾", "人大", "政府", "国际社会", "价值观"],
    "历史": ["历史", "史料", "朝代", "编年", "世界史", "中国史", "变法", "革命",
             "战争", "王朝", "民国", "古代史", "近代史", "人物贡献", "考点预测"],
    "地理": ["地理", "地图", "气候", "地形", "洋流", "等高线", "区域", "人口",
             "城市化", "农业区位", "工业区位", "地球运动", "大气环流", "地貌"],
    "技术": ["技术", "信息技术", "通用技术", "算法", "python", "编程", "三视图",
             "设计图", "流程图", "电路", "数据结构"],
}

# 类型判定：顺序有意义，「答案」优先于「试题」
DEFAULT_TYPES = {
    "答案": ["参考答案", "答案", "解析", "评分标准", "评分细则", "详解", "阅卷"],
    "试题": ["试题", "试卷", "模拟", "联考", "检测", "诊断", "真题", "考试",
             "考生须知", "答题卡", "期中", "期末", "一模", "二模"],
    "笔记": ["笔记", "错题", "思维导图", "总结", "梳理", "提纲", "手写", "整理"],
    "教材": ["教材", "课本", "必修", "选修", "人教版", "湘教版", "部编版", "外研版"],
    "作业": ["作业", "练习", "限时训练", "课后", "周练"],
}

TEXT_EXT = {".txt", ".md", ".csv", ".log", ".json"}
DOC_EXT = {".pdf", ".docx"}

SKIP_DIRS = {"$recycle.bin", "system volume information", "__pycache__", ".git",
             ".idea", ".vs", "node_modules", "归类日志"}
SKIP_FILES = {"desktop.ini", "thumbs.db", ".ds_store"}


# ---------------------------------------------------------------- 配置读写

def load_json(path: Path, default=None):
    try:
        with open(path, "r", encoding="utf-8") as f:
            return json.load(f)
    except Exception:
        return {} if default is None else default


def save_json(path: Path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)


def load_rules(path: Path) -> dict:
    data = load_json(path, {})
    if not isinstance(data, dict) or not data:
        data = {k: list(v) for k, v in DEFAULT_RULES.items()}
        save_json(path, data)
    return {str(k): [str(x) for x in v if str(x).strip()] for k, v in data.items()}


# ---------------------------------------------------------------- 文本提取

def extract_text(path: Path, max_chars: int = 8000) -> str:
    """尽力读取文件正文，失败一律返回空串。"""
    ext = path.suffix.lower()
    try:
        if ext in TEXT_EXT:
            with open(path, "r", encoding="utf-8", errors="ignore") as f:
                return f.read(max_chars)
        if ext == ".pdf":
            import fitz  # PyMuPDF
            parts = []
            with fitz.open(str(path)) as doc:
                for i, page in enumerate(doc):
                    if i >= 3:
                        break
                    parts.append(page.get_text())
            return "\n".join(parts)[:max_chars]
        if ext == ".docx":
            import docx
            parts = [p.text for p in docx.Document(str(path)).paragraphs[:250]]
            return "\n".join(parts)[:max_chars]
    except Exception:
        return ""
    return ""


# ---------------------------------------------------------------- 识别

def _evidence_limit(items, n=3):
    return "；".join(items[:n])


def detect_subject(name: str, folder_text: str = "", content: str = "", rules=None) -> dict:
    """根据文件名 / 所在文件夹 / 正文，判断科目。"""
    rules = rules or DEFAULT_RULES
    scores: dict[str, float] = defaultdict(float)
    evid: dict[str, list] = defaultdict(list)

    lname = name.lower()
    lfolder = folder_text.lower()
    lcontent = content.lower() if content else ""

    for subj, kws in rules.items():
        for kw in kws:
            kw = kw.strip()
            if not kw:
                continue
            k = kw.lower()
            w = 10 + min(len(kw), 4) * 1.5
            hit = False
            if k in lname:
                scores[subj] += w + 2
                evid[subj].append(f"文件名含「{kw}」")
                hit = True
            elif k in lfolder:
                scores[subj] += 6
                evid[subj].append(f"文件夹含「{kw}」")
                hit = True
            if lcontent and k in lcontent:
                c = min(lcontent.count(k), 3)
                scores[subj] += min(1.5 * c, 6)
                if not hit:
                    evid[subj].append(f"正文出现「{kw}」")

    # 正文英文占比高 —— 英语卷的典型特征
    if content:
        letters = sum(1 for ch in content if ch.isascii() and ch.isalpha())
        if letters > 200 and letters > len(content) * 0.5:
            scores["英语"] += 9
            evid["英语"].append("正文以英文为主")

    if not scores:
        return {"subject": UNKNOWN, "score": 0.0, "confidence": "未识别",
                "evidence": "文件名和正文都没找到科目关键词", "scores": {}}

    ranked = sorted(scores.items(), key=lambda kv: -kv[1])
    best, bs = ranked[0]
    second, ss = ranked[1] if len(ranked) > 1 else ("", 0.0)

    conf = "高" if bs >= 12 else ("中" if bs >= 6 else "低")
    if ss >= 6 and (bs - ss) < 4:
        conf = "中"
        evid[best].append(f"与{second}分数接近，建议人工确认")

    return {
        "subject": best,
        "score": round(bs, 1),
        "confidence": conf,
        "evidence": _evidence_limit(evid[best]),
        "scores": {k: round(v, 1) for k, v in ranked},
    }


def detect_type(text: str) -> str:
    """判断文件类型：答案 / 试题 / 笔记 / 教材 / 作业 / 其他"""
    if not text:
        return "其他"
    best, best_score = "其他", 0.0
    for tname, kws in DEFAULT_TYPES.items():
        s = 0.0
        for kw in kws:
            if kw in text:
                s += 10 + min(len(kw), 4) * 1.5
        if s > best_score:
            best, best_score = tname, s
    return best


def scan_one(path: Path, rules=None, use_content: bool = True) -> tuple[dict, str]:
    """识别单个文件，返回 (科目结果, 类型)。文件名足够明确时不再读正文，保证速度。"""
    parent_parts = []
    p = path.parent
    for _ in range(2):
        parent_parts.append(p.name)
        p = p.parent
    folder_text = " ".join(parent_parts)

    name = path.stem
    result = detect_subject(name, folder_text, "", rules)
    if use_content and result["score"] < 12 and path.suffix.lower() in DOC_EXT | TEXT_EXT:
        content = extract_text(path)
        if content:
            deeper = detect_subject(name, folder_text, content, rules)
            if deeper["score"] > result["score"]:
                result = deeper
                result["evidence"] = result["evidence"]
    return result, detect_type(name)


# ---------------------------------------------------------------- 目标路径 / 执行

def iter_files(src: Path, recursive: bool = True, excludes=()):
    """遍历待整理文件，跳过系统目录、隐藏目录，以及目标文件夹自身。"""
    src = Path(src)
    excl = []
    for e in excludes:
        if not e:
            continue
        try:
            excl.append(Path(e).resolve())
        except Exception:
            pass

    def under_excluded(p: Path) -> bool:
        try:
            rp = p.resolve()
        except Exception:
            return False
        return any(rp == e or e in rp.parents for e in excl)

    for root, dirs, files in os.walk(str(src)):
        rootp = Path(root)
        keep = []
        for d in dirs:
            if d.lower() in SKIP_DIRS or d.startswith("."):
                continue
            if under_excluded(rootp / d):
                continue
            keep.append(d)
        dirs[:] = keep if recursive else []
        for f in files:
            if f.startswith("~$") or f.lower() in SKIP_FILES:
                continue
            p = rootp / f
            if under_excluded(p):
                continue
            yield p


def build_target(root: Path, subject: str, typ: str, filename: str, use_type: bool = False) -> Path:
    d = Path(root) / subject
    if use_type and typ and typ != "其他":
        d = d / typ
    return d / filename


def unique_path(dest: Path) -> Path:
    if not dest.exists():
        return dest
    stem, suffix = dest.stem, dest.suffix
    i = 2
    while True:
        cand = dest.with_name(f"{stem} ({i}){suffix}")
        if not cand.exists():
            return cand
        i += 1


def execute(pairs, action: str = "move") -> list[dict]:
    """pairs: [(源路径, 目标路径), ...]"""
    results = []
    for src, dst in pairs:
        src, dst = Path(src), Path(dst)
        rec = {"src": src, "dst": dst, "action": action, "status": "成功", "msg": ""}
        try:
            if not src.exists():
                rec.update(status="跳过", msg="源文件不存在")
                results.append(rec)
                continue
            if dst.exists() and dst.is_file() and dst.stat().st_size == src.stat().st_size:
                rec.update(status="跳过", msg="目标已有同名同大小文件")
                results.append(rec)
                continue
            dst.parent.mkdir(parents=True, exist_ok=True)
            final = unique_path(dst)
            if action == "move":
                shutil.move(str(src), str(final))
            else:
                shutil.copy2(str(src), str(final))
            rec["dst"] = final
        except Exception as e:
            rec.update(status="失败", msg=str(e)[:100])
        results.append(rec)
    return results


def write_log(results, log_dir: Path) -> Path:
    log_dir = Path(log_dir)
    log_dir.mkdir(parents=True, exist_ok=True)
    path = log_dir / f"归类日志_{datetime.now():%Y%m%d_%H%M%S}.csv"
    rows = [r for r in results if r["status"] == "成功"]
    with open(path, "w", encoding="utf-8-sig", newline="") as f:
        w = csv.writer(f)
        w.writerow(["时间", "操作", "原路径", "新路径"])
        stamp = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
        for r in rows:
            w.writerow([stamp, "移动" if r["action"] == "move" else "复制", str(r["src"]), str(r["dst"])])
    return path


def undo_log(log_path: Path) -> tuple[int, int]:
    """按日志把文件搬回原处；复制过的则删除副本。"""
    ok = fail = 0
    try:
        with open(log_path, "r", encoding="utf-8-sig", newline="") as f:
            rows = list(csv.DictReader(f))
    except Exception:
        return 0, 0

    for r in reversed(rows):
        try:
            src = Path(r["原路径"])
            dst = Path(r["新路径"])
            if r["操作"] == "移动":
                if dst.exists() and not src.exists():
                    src.parent.mkdir(parents=True, exist_ok=True)
                    shutil.move(str(dst), str(src))
                    ok += 1
                else:
                    fail += 1
            else:
                if dst.exists():
                    dst.unlink()
                    ok += 1
                else:
                    fail += 1
        except Exception:
            fail += 1

    try:
        archive = Path(log_path).parent / "已撤销"
        archive.mkdir(exist_ok=True)
        Path(log_path).rename(archive / Path(log_path).name)
    except Exception:
        pass
    return ok, fail
