# -*- coding: utf-8 -*-
"""文件归类助手 —— 图形界面"""

from __future__ import annotations

import queue
import sys
import threading
import traceback
from pathlib import Path

import tkinter as tk
from tkinter import ttk, filedialog, messagebox

APP_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(APP_DIR))

import classifier as core

SETTINGS_FILE = APP_DIR / "设置.json"
RULES_FILE = APP_DIR / "规则.json"
LOG_DIR = APP_DIR / "归类日志"
ERROR_LOG = APP_DIR / "错误日志.txt"

BG, CARD, TEXT, MUTED = "#F3F5F9", "#FFFFFF", "#1B2430", "#6B7686"
ACCENT, ACCENT_D, BORDER = "#2F6BFF", "#1F55E0", "#E3E8F0"
CONF_COLOR = {"高": "#1B2430", "中": "#B45309", "低": "#8A94A6", "未识别": "#D93F3F"}


# ------------------------------------------------------------------ 工具

def default_src() -> Path:
    home = Path.home()
    for p in (home / "Downloads", home / "Desktop"):
        if p.exists():
            return p
    return home


def preset_paths():
    home = Path.home()
    items = [("下载文件夹", home / "Downloads"), ("桌面", home / "Desktop")]
    for p in (home / "Documents" / "xwechat_files", home / "Documents" / "WeChat Files"):
        if p.exists():
            items.append(("微信接收文件", p))
            break
    return [(n, p) for n, p in items if p.exists()]


def open_in_explorer(path: Path, select_file: bool = False):
    import subprocess
    try:
        if select_file and path.exists():
            subprocess.Popen(["explorer", "/select,", str(path)])
        else:
            target = path if path.exists() else path.parent
            while not target.exists() and target.parent != target:
                target = target.parent
            subprocess.Popen(["explorer", str(target)])
    except Exception:
        pass


# ------------------------------------------------------------------ 样式

def setup_style(root: tk.Tk):
    root.option_add("*Font", ("Microsoft YaHei UI", 10))
    style = ttk.Style(root)
    style.theme_use("clam")

    style.configure(".", font=("Microsoft YaHei UI", 10), background=BG, foreground=TEXT)
    style.configure("TFrame", background=BG)
    style.configure("Card.TFrame", background=CARD)
    style.configure("Title.TLabel", background=BG, foreground=TEXT,
                    font=("Microsoft YaHei UI", 17, "bold"))
    style.configure("Sub.TLabel", background=BG, foreground=MUTED,
                    font=("Microsoft YaHei UI", 10))
    style.configure("Field.TLabel", background=CARD, foreground=TEXT)
    style.configure("Hint.TLabel", background=CARD, foreground=MUTED,
                    font=("Microsoft YaHei UI", 9))
    style.configure("Status.TLabel", background=BG, foreground=MUTED,
                    font=("Microsoft YaHei UI", 9))
    style.configure("Card.TCheckbutton", background=CARD, foreground=TEXT)
    style.map("Card.TCheckbutton", background=[("active", CARD)])

    style.configure("Primary.TButton", background=ACCENT, foreground="#FFFFFF",
                    borderwidth=0, focusthickness=0, padding=(18, 8),
                    font=("Microsoft YaHei UI", 10, "bold"))
    style.map("Primary.TButton",
              background=[("pressed", ACCENT_D), ("active", ACCENT_D), ("disabled", "#AFC3F2")],
              foreground=[("disabled", "#FFFFFF")])

    style.configure("TButton", padding=(12, 6), borderwidth=0,
                    background="#E7EBF3", foreground=TEXT)
    style.map("TButton", background=[("pressed", "#D5DCEA"), ("active", "#DCE2EE")])

    style.configure("Ghost.TButton", background=BG, foreground=MUTED,
                    padding=(10, 5), borderwidth=0)
    style.map("Ghost.TButton", background=[("active", "#E7EBF3")])

    style.configure("Treeview", background=CARD, fieldbackground=CARD,
                    rowheight=28, borderwidth=0, font=("Microsoft YaHei UI", 10))
    style.configure("Treeview.Heading", background="#EDF1F7", foreground="#43506A",
                    font=("Microsoft YaHei UI", 9, "bold"), relief="flat", padding=(6, 7))
    style.map("Treeview.Heading", background=[("active", "#E3E9F3")])
    style.configure("Horizontal.TProgressbar", background=ACCENT,
                    troughcolor="#E7EBF3", borderwidth=0)


# ------------------------------------------------------------------ 主窗口

class App(tk.Tk):
    def __init__(self):
        super().__init__()
        self.title("文件归类助手")
        self.geometry("1220x780")
        self.minsize(1020, 640)
        self.configure(bg=BG)
        setup_style(self)

        self.settings = core.load_json(SETTINGS_FILE, {})
        self.rules = core.load_rules(RULES_FILE)
        self.presets = preset_paths()

        self.items: list[dict] = []
        self.by_iid: dict[str, dict] = {}
        self.queue: queue.Queue = queue.Queue()
        self.busy = False
        self.mode = ""
        self.last_log: Path | None = None
        self.selected_iid: str | None = None

        self.var_src = tk.StringVar(value=self.settings.get("src") or str(default_src()))
        self.var_dst = tk.StringVar(value=self.settings.get("dst") or r"D:\高考资料\学习资料")
        self.var_recursive = tk.BooleanVar(value=self.settings.get("recursive", True))
        self.var_use_type = tk.BooleanVar(value=self.settings.get("use_type", False))
        self.var_preset = tk.StringVar(value="常用位置")

        self._build_ui()
        self.var_dst.trace_add("write", lambda *_: self._refresh_targets())
        self.protocol("WM_DELETE_WINDOW", self._on_close)

    # -------------------------------------------------- 布局
    def _build_ui(self):
        outer = ttk.Frame(self, padding=(20, 16, 20, 14))
        outer.pack(fill="both", expand=True)

        head = ttk.Frame(outer)
        head.pack(fill="x")
        ttk.Label(head, text="文件归类助手", style="Title.TLabel").pack(side="left")
        ttk.Label(head, text="按科目自动归到对应文件夹", style="Sub.TLabel").pack(
            side="left", padx=(12, 0), pady=(9, 0))
        ttk.Button(head, text="规则设置", style="Ghost.TButton",
                   command=self.open_rules).pack(side="right")

        # --- 设置卡片
        card = ttk.Frame(outer, style="Card.TFrame", padding=(16, 14))
        card.pack(fill="x", pady=(12, 10))
        card.columnconfigure(1, weight=1)

        ttk.Label(card, text="待整理文件夹", style="Field.TLabel").grid(
            row=0, column=0, sticky="w", padx=(0, 12), pady=5)
        ttk.Entry(card, textvariable=self.var_src).grid(row=0, column=1, sticky="ew", pady=5)
        ttk.Button(card, text="浏览…", command=self._pick_src).grid(
            row=0, column=2, padx=(8, 0), pady=5)
        combo = ttk.Combobox(card, textvariable=self.var_preset, state="readonly", width=12,
                             values=["常用位置"] + [n for n, _ in self.presets])
        combo.grid(row=0, column=3, padx=(8, 0), pady=5)
        combo.bind("<<ComboboxSelected>>", self._apply_preset)

        ttk.Label(card, text="归类到", style="Field.TLabel").grid(
            row=1, column=0, sticky="w", padx=(0, 12), pady=5)
        ttk.Entry(card, textvariable=self.var_dst).grid(row=1, column=1, sticky="ew", pady=5)
        ttk.Button(card, text="浏览…", command=self._pick_dst).grid(
            row=1, column=2, padx=(8, 0), pady=5)
        ttk.Button(card, text="打开", style="Ghost.TButton",
                   command=lambda: open_in_explorer(Path(self.var_dst.get()))).grid(
            row=1, column=3, padx=(8, 0), pady=5)

        opts = ttk.Frame(card, style="Card.TFrame")
        opts.grid(row=2, column=0, columnspan=4, sticky="w", pady=(6, 0))
        ttk.Checkbutton(opts, text="包含子文件夹", variable=self.var_recursive,
                        style="Card.TCheckbutton").pack(side="left")
        ttk.Checkbutton(opts, text="再按类型分层（答案/试题/笔记…）", variable=self.var_use_type,
                        style="Card.TCheckbutton",
                        command=self._refresh_targets).pack(side="left", padx=(16, 0))
        ttk.Label(opts, text="目标下会自动建「科目」文件夹，已有的直接沿用",
                  style="Hint.TLabel").pack(side="left", padx=(20, 0))

        # --- 操作条
        bar = ttk.Frame(outer)
        bar.pack(fill="x", pady=(2, 8))
        self.btn_scan = ttk.Button(bar, text="扫描文件", style="Primary.TButton",
                                   command=self.start_scan)
        self.btn_scan.pack(side="left")
        ttk.Button(bar, text="全选", command=lambda: self._select_all(True)).pack(
            side="left", padx=(10, 0))
        ttk.Button(bar, text="全不选", command=lambda: self._select_all(False)).pack(
            side="left", padx=(6, 0))

        ttk.Button(bar, text="撤销上次归类", style="Ghost.TButton",
                   command=self.do_undo).pack(side="right")
        self.btn_copy = ttk.Button(bar, text="复制归类", command=lambda: self.do_execute("copy"))
        self.btn_copy.pack(side="right", padx=(0, 8))
        self.btn_move = ttk.Button(bar, text="移动归类", style="Primary.TButton",
                                   command=lambda: self.do_execute("move"))
        self.btn_move.pack(side="right", padx=(0, 10))
        self.btn_move.configure(state="disabled")
        self.btn_copy.configure(state="disabled")

        # --- 列表
        table = ttk.Frame(outer, style="Card.TFrame")
        table.pack(fill="both", expand=True)
        table.rowconfigure(0, weight=1)
        table.columnconfigure(0, weight=1)

        cols = ("sel", "name", "subject", "conf", "target", "evid")
        self.tree = ttk.Treeview(table, columns=cols, show="headings", selectmode="extended")
        self.tree.heading("sel", text="")
        self.tree.heading("name", text="文件")
        self.tree.heading("subject", text="科目")
        self.tree.heading("conf", text="把握")
        self.tree.heading("target", text="归类到")
        self.tree.heading("evid", text="判断依据")
        self.tree.column("sel", width=42, anchor="center", stretch=False)
        self.tree.column("name", width=330, anchor="w")
        self.tree.column("subject", width=86, anchor="center", stretch=False)
        self.tree.column("conf", width=62, anchor="center", stretch=False)
        self.tree.column("target", width=330, anchor="w")
        self.tree.column("evid", width=320, anchor="w")
        self.tree.grid(row=0, column=0, sticky="nsew", padx=(1, 0), pady=(1, 0))

        vsb = ttk.Scrollbar(table, orient="vertical", command=self.tree.yview)
        vsb.grid(row=0, column=1, sticky="ns")
        self.tree.configure(yscrollcommand=vsb.set)

        for conf, color in CONF_COLOR.items():
            self.tree.tag_configure(conf, foreground=color)

        self.tree.bind("<Button-1>", self._on_click)
        self.tree.bind("<Double-1>", self._on_double)
        self.tree.bind("<Button-3>", self._on_right)
        self.tree.bind("<space>", self._on_space)
        self.tree.bind("<Return>", lambda e: self.do_execute("move"))

        # --- 状态栏
        foot = ttk.Frame(outer)
        foot.pack(fill="x", pady=(8, 0))
        self.lbl_status = ttk.Label(foot, text="选好文件夹后点「扫描文件」，先预览再执行", style="Status.TLabel")
        self.lbl_status.pack(side="left")
        self.progress = ttk.Progressbar(foot, mode="determinate", length=180,
                                        style="Horizontal.TProgressbar")
        self.progress.pack(side="right")

    # -------------------------------------------------- 路径选择
    def _pick_src(self):
        p = filedialog.askdirectory(initialdir=self.var_src.get() or str(default_src()),
                                    title="选择待整理文件夹")
        if p:
            self.var_src.set(str(Path(p)))
            self.var_preset.set("常用位置")

    def _pick_dst(self):
        p = filedialog.askdirectory(initialdir=self.var_dst.get() or "D:\\",
                                    title="选择归类到哪个文件夹")
        if p:
            self.var_dst.set(str(Path(p)))

    def _apply_preset(self, _evt=None):
        name = self.var_preset.get()
        for n, p in self.presets:
            if n == name:
                self.var_src.set(str(p))
                break

    # -------------------------------------------------- 扫描
    def start_scan(self):
        if self.busy:
            return
        src = Path(self.var_src.get().strip())
        dst = Path(self.var_dst.get().strip())
        if not src.exists():
            messagebox.showerror("路径不对", f"找不到这个文件夹：\n{src}")
            return
        if not self.var_dst.get().strip():
            messagebox.showerror("路径不对", "请先选择归类到哪个文件夹。")
            return
        try:
            if dst.exists() and src.resolve() == dst.resolve():
                messagebox.showwarning("路径重复", "待整理文件夹和归类目标不能是同一个。")
                return
        except OSError:
            pass

        self.tree.delete(*self.tree.get_children())
        self.items.clear()
        self.by_iid.clear()
        self._set_busy(True)
        self.mode = "scan"
        self.progress.configure(value=0, maximum=100)
        self.lbl_status.configure(text="正在扫描…")

        recursive = self.var_recursive.get()
        use_content = self.settings.get("use_content", True)
        threading.Thread(target=self._scan_worker,
                         args=(src, dst, recursive, use_content), daemon=True).start()
        self.after(60, self._poll)

    def _scan_worker(self, src: Path, dst: Path, recursive: bool, use_content: bool):
        try:
            files = list(core.iter_files(src, recursive, excludes=[dst, APP_DIR]))
            total = len(files)
            self.queue.put(("total", total))
            for path in files:
                try:
                    found, typ = core.scan_one(path, self.rules, use_content)
                except Exception as e:
                    found = {"subject": core.UNKNOWN, "confidence": "未识别",
                             "evidence": f"读取失败：{e}", "score": 0}
                    typ = "其他"
                self.queue.put(("row", (path, found, typ)))
            self.queue.put(("done", total))
        except Exception:
            self.queue.put(("error", traceback.format_exc()))

    def _add_row(self, path: Path, found: dict, typ: str):
        iid = f"r{len(self.items)}"
        subject = found["subject"]
        conf = found["confidence"]
        item = {"path": path, "subject": subject, "type": typ, "conf": conf,
                "evid": found["evidence"], "sel": subject != core.UNKNOWN, "iid": iid}
        self.items.append(item)
        self.by_iid[iid] = item
        self.tree.insert("", "end", iid=iid,
                         values=("☑" if item["sel"] else "☐", path.name, subject, conf,
                                 self._target_text(item), found["evidence"]),
                         tags=(conf,))

    def _target_text(self, item: dict) -> str:
        if item["subject"] == core.UNKNOWN:
            return "（不归类，留原处）"
        root = Path(self.var_dst.get().strip() or ".")
        dst = core.build_target(root, item["subject"], item["type"], item["path"].name,
                                self.var_use_type.get())
        try:
            return str(dst.relative_to(root))
        except ValueError:
            return str(dst)

    def _refresh_targets(self):
        root_txt = self.var_dst.get().strip()
        if not root_txt:
            return
        for iid, item in self.by_iid.items():
            self.tree.set(iid, "target", self._target_text(item))

    def _poll(self):
        drained = 0
        try:
            while drained < 60:
                kind, payload = self.queue.get_nowait()
                if kind == "total":
                    self.progress.configure(maximum=max(payload, 1), value=0)
                    self.lbl_status.configure(text=f"共找到 {payload} 个文件，正在识别…")
                elif kind == "row":
                    self._add_row(*payload)
                    self.progress.step(1)
                elif kind == "done":
                    self._finish_scan(payload)
                    return
                elif kind == "error":
                    self._set_busy(False)
                    self.lbl_status.configure(text="扫描出错")
                    self._show_error(payload)
                    return
                elif kind == "exec_done":
                    self._finish_execute(payload)
                    return
                elif kind == "exec_error":
                    self._set_busy(False)
                    self._show_error(payload)
                    return
                drained += 1
        except queue.Empty:
            pass
        self.after(50, self._poll)

    def _finish_scan(self, total: int):
        self._set_busy(False)
        self.progress.configure(value=self.progress["maximum"])
        unknown = sum(1 for it in self.items if it["subject"] == core.UNKNOWN)
        self.lbl_status.configure(
            text=f"共 {total} 个文件 · 未识别 {unknown} 个（可右键手动指定科目）· 勾选后执行归类")

    # -------------------------------------------------- 勾选 / 交互
    def _toggle(self, iid: str):
        item = self.by_iid.get(iid)
        if not item or self.busy:
            return
        item["sel"] = not item["sel"]
        self.tree.set(iid, "sel", "☑" if item["sel"] else "☐")
        self._refresh_buttons()

    def _on_click(self, event):
        if self.tree.identify("region", event.x, event.y) != "cell":
            return
        if self.tree.identify_column(event.x) == "#1":
            iid = self.tree.identify_row(event.y)
            if iid:
                self._toggle(iid)
                return "break"

    def _on_double(self, event):
        if self.tree.identify("region", event.x, event.y) != "cell":
            return
        if self.tree.identify_column(event.x) == "#1":
            return
        iid = self.tree.identify_row(event.y)
        if iid:
            self._toggle(iid)

    def _on_space(self, _event):
        for iid in self.tree.selection():
            self._toggle(iid)

    def _select_all(self, value: bool):
        if self.busy:
            return
        for iid, item in self.by_iid.items():
            item["sel"] = value
            self.tree.set(iid, "sel", "☑" if value else "☐")
        self._refresh_buttons()

    def _refresh_buttons(self):
        n = sum(1 for it in self.items if it["sel"] and it["subject"] != core.UNKNOWN)
        state = "normal" if n and not self.busy else "disabled"
        self.btn_move.configure(state=state)
        self.btn_copy.configure(state=state)
        if self.items:
            unknown = sum(1 for it in self.items if it["subject"] == core.UNKNOWN)
            self.lbl_status.configure(
                text=f"共 {len(self.items)} 个文件 · 已选 {n} 个待归类 · 未识别 {unknown} 个")

    # -------------------------------------------------- 右键菜单
    def _on_right(self, event):
        iid = self.tree.identify_row(event.y)
        if not iid:
            return
        self.tree.selection_set(iid)
        self.selected_iid = iid
        item = self.by_iid[iid]

        menu = tk.Menu(self, tearoff=0, font=("Microsoft YaHei UI", 10))
        sub = tk.Menu(menu, tearoff=0, font=("Microsoft YaHei UI", 10))
        for s in list(self.rules.keys()):
            sub.add_command(label=s, command=lambda s=s: self.set_subject(iid, s))
        sub.add_separator()
        sub.add_command(label="未分类", command=lambda: self.set_subject(iid, core.UNKNOWN))
        menu.add_cascade(label="指定科目", menu=sub)
        menu.add_separator()
        menu.add_command(label="打开文件所在位置", command=lambda: open_in_explorer(item["path"], True))
        menu.add_command(label="打开目标文件夹", command=lambda: self._open_target(item))
        menu.add_separator()
        menu.add_command(label="从列表移除", command=lambda: self._remove_row(iid))
        menu.tk_popup(event.x_root, event.y_root)

    def set_subject(self, iid: str, subject: str):
        item = self.by_iid[iid]
        item["subject"] = subject
        item["conf"] = "手动" if subject != core.UNKNOWN else "未识别"
        item["sel"] = subject != core.UNKNOWN
        self.tree.item(iid, values=("☑" if item["sel"] else "☐", item["path"].name,
                                    subject, item["conf"], self._target_text(item),
                                    "手动指定" if subject != core.UNKNOWN else item["evid"]),
                       tags=("未识别" if subject == core.UNKNOWN else "高",))
        self._refresh_buttons()

    def _open_target(self, item: dict):
        root = Path(self.var_dst.get().strip())
        if item["subject"] == core.UNKNOWN:
            open_in_explorer(root)
            return
        d = core.build_target(root, item["subject"], item["type"], item["path"].name,
                              self.var_use_type.get()).parent
        open_in_explorer(d)

    def _remove_row(self, iid: str):
        item = self.by_iid.pop(iid, None)
        if item and item in self.items:
            self.items.remove(item)
        self.tree.delete(iid)
        self._refresh_buttons()

    # -------------------------------------------------- 执行
    def do_execute(self, action: str):
        if self.busy:
            return
        root_txt = self.var_dst.get().strip()
        if not root_txt:
            messagebox.showerror("缺少目标", "请先选择归类到哪个文件夹。")
            return
        root = Path(root_txt)
        todo = [it for it in self.items if it["sel"] and it["subject"] != core.UNKNOWN]
        if not todo:
            messagebox.showinfo("没有可归类的文件", "请先扫描，并勾选要归类的文件。")
            return

        pairs = [(it["path"], core.build_target(root, it["subject"], it["type"],
                                                it["path"].name, self.var_use_type.get()))
                 for it in todo]
        verb = "移动" if action == "move" else "复制"
        if not messagebox.askyesno(
                f"确认{verb}",
                f"即将{verb} {len(pairs)} 个文件到：\n{root}\n\n"
                f"每门科目会自动放进对应子文件夹。\n"
                f"{'（原文件会离开原位置）' if action == 'move' else '（原文件保留）'}\n\n"
                f"执行后可用「撤销上次归类」还原。"):
            return

        self._set_busy(True)
        self.mode = "exec"
        self.progress.configure(mode="indeterminate")
        self.progress.start(12)
        self.lbl_status.configure(text=f"正在{verb}…")
        threading.Thread(target=self._exec_worker, args=(pairs, action), daemon=True).start()
        self.after(60, self._poll)

    def _exec_worker(self, pairs, action):
        try:
            results = core.execute(pairs, action)
            log_path = core.write_log(results, LOG_DIR) if any(
                r["status"] == "成功" for r in results) else None
            self.queue.put(("exec_done", (results, action, log_path)))
        except Exception:
            self.queue.put(("exec_error", traceback.format_exc()))

    def _finish_execute(self, payload):
        results, action, log_path = payload
        self.progress.stop()
        self.progress.configure(mode="determinate", value=0)
        self._set_busy(False)

        ok = [r for r in results if r["status"] == "成功"]
        skipped = [r for r in results if r["status"] == "跳过"]
        failed = [r for r in results if r["status"] == "失败"]
        self.last_log = log_path

        # 成功/跳过的行从列表移除
        done_src = {str(r["src"]) for r in ok + skipped}
        for iid in [iid for iid, it in self.by_iid.items() if str(it["path"]) in done_src]:
            item = self.by_iid.pop(iid, None)
            if item in self.items:
                self.items.remove(item)
            self.tree.delete(iid)

        verb = "移动" if action == "move" else "复制"
        self.lbl_status.configure(
            text=f"已{verb} {len(ok)} 个 · 跳过 {len(skipped)} 个 · 失败 {len(failed)} 个")
        self._refresh_buttons()

        msg = f"成功{verb} {len(ok)} 个文件"
        if skipped:
            msg += f"\n跳过 {len(skipped)} 个（目标已有同大小同名文件）"
        if failed:
            msg += f"\n失败 {len(failed)} 个：\n" + "\n".join(
                f"· {r['src'].name}：{r['msg']}" for r in failed[:5])
        if log_path:
            msg += "\n\n日志已保存，可用「撤销上次归类」还原。"
        answer = messagebox.askyesno("归类完成", msg + "\n\n要打开目标文件夹看看吗？")
        if answer:
            open_in_explorer(Path(self.var_dst.get().strip()))

    # -------------------------------------------------- 撤销
    def do_undo(self):
        if self.busy:
            return
        logs = sorted(LOG_DIR.glob("归类日志_*.csv")) if LOG_DIR.exists() else []
        if not logs:
            messagebox.showinfo("没有可撤销的记录", "还没有执行过归类，或日志已被清空。")
            return
        latest = logs[-1]
        if not messagebox.askyesno("撤销归类",
                                   f"将按最近一次记录（{latest.stem.replace('归类日志_', '')}）"
                                   f"把文件搬回原处。\n\n继续吗？"):
            return
        ok, fail = core.undo_log(latest)
        messagebox.showinfo("撤销完成", f"已还原 {ok} 个文件" +
                            (f"，{fail} 个未能还原（文件可能已被移动或删除）" if fail else "。"))
        self.lbl_status.configure(text=f"已撤销最近一次归类：还原 {ok} 个")
        if self.items:
            self.start_scan()

    # -------------------------------------------------- 规则设置
    def open_rules(self):
        RulesDialog(self, self.rules, self._on_rules_saved)

    def _on_rules_saved(self, rules: dict):
        self.rules = rules
        core.save_json(RULES_FILE, rules)
        self.lbl_status.configure(text="规则已保存，重新扫描后生效")

    # -------------------------------------------------- 通用
    def _set_busy(self, busy: bool):
        self.busy = busy
        self.btn_scan.configure(state="disabled" if busy else "normal")
        if busy:
            self.btn_move.configure(state="disabled")
            self.btn_copy.configure(state="disabled")
        else:
            self._refresh_buttons()

    def _show_error(self, text: str):
        try:
            with open(ERROR_LOG, "a", encoding="utf-8") as f:
                f.write(f"\n===== {Path(__file__).name} =====\n{text}\n")
        except Exception:
            pass
        messagebox.showerror("出错了", text.strip().splitlines()[-1][:300] +
                             f"\n\n详细信息已写入：{ERROR_LOG}")

    def _on_close(self):
        try:
            core.save_json(SETTINGS_FILE, {
                "src": self.var_src.get(),
                "dst": self.var_dst.get(),
                "recursive": self.var_recursive.get(),
                "use_type": self.var_use_type.get(),
                "use_content": self.settings.get("use_content", True),
            })
        except Exception:
            pass
        self.destroy()


# ------------------------------------------------------------------ 规则窗口

class RulesDialog(tk.Toplevel):
    def __init__(self, master: App, rules: dict, on_save):
        super().__init__(master)
        self.title("规则设置")
        self.geometry("760x560")
        self.minsize(640, 460)
        self.configure(bg=BG)
        self.transient(master)
        self.grab_set()

        self.on_save = on_save
        self.rules = {k: list(v) for k, v in rules.items()}

        outer = ttk.Frame(self, padding=16)
        outer.pack(fill="both", expand=True)

        ttk.Label(outer, text="科目与关键词", style="Title.TLabel").pack(anchor="w")
        ttk.Label(outer, text="文件名或正文里出现这些词，就会被归到该科目。一行一个关键词。",
                  style="Sub.TLabel").pack(anchor="w", pady=(2, 12))

        body = ttk.Frame(outer, style="Card.TFrame", padding=12)
        body.pack(fill="both", expand=True)
        body.rowconfigure(0, weight=1)
        body.columnconfigure(1, weight=1)

        left = ttk.Frame(body, style="Card.TFrame")
        left.grid(row=0, column=0, sticky="ns", padx=(0, 12))
        self.list_subj = tk.Listbox(left, width=12, activestyle="none",
                                    font=("Microsoft YaHei UI", 10), borderwidth=0,
                                    highlightthickness=1, highlightbackground=BORDER,
                                    selectbackground=ACCENT, selectforeground="#FFFFFF")
        self.list_subj.pack(fill="y", expand=True)
        self.list_subj.bind("<<ListboxSelect>>", self._load_keywords)

        btns = ttk.Frame(left, style="Card.TFrame")
        btns.pack(fill="x", pady=(8, 0))
        ttk.Button(btns, text="新增", width=6, command=self._add_subject).pack(side="left")
        ttk.Button(btns, text="删除", width=6, command=self._del_subject).pack(side="left", padx=(6, 0))

        right = ttk.Frame(body, style="Card.TFrame")
        right.grid(row=0, column=1, sticky="nsew")
        right.rowconfigure(1, weight=1)
        right.columnconfigure(0, weight=1)
        self.lbl_subj = ttk.Label(right, text="关键词", style="Field.TLabel")
        self.lbl_subj.grid(row=0, column=0, sticky="w", pady=(0, 6))
        self.txt = tk.Text(right, wrap="word", font=("Microsoft YaHei UI", 10),
                           borderwidth=0, highlightthickness=1,
                           highlightbackground=BORDER, padx=8, pady=8, undo=True)
        self.txt.grid(row=1, column=0, sticky="nsew")
        sbar = ttk.Scrollbar(right, orient="vertical", command=self.txt.yview)
        sbar.grid(row=1, column=1, sticky="ns")
        self.txt.configure(yscrollcommand=sbar.set)

        foot = ttk.Frame(outer)
        foot.pack(fill="x", pady=(12, 0))
        ttk.Button(foot, text="恢复默认规则", style="Ghost.TButton",
                   command=self._restore).pack(side="left")
        ttk.Button(foot, text="保存", style="Primary.TButton",
                   command=self._save).pack(side="right")
        ttk.Button(foot, text="取消", command=self.destroy).pack(side="right", padx=(0, 8))

        self._fill_list()
        if self.rules:
            self.list_subj.selection_set(0)
            self._load_keywords()

    def _fill_list(self):
        self.list_subj.delete(0, "end")
        for s in self.rules:
            self.list_subj.insert("end", s)

    def _current(self):
        sel = self.list_subj.curselection()
        return self.list_subj.get(sel[0]) if sel else None

    def _load_keywords(self, _evt=None):
        s = self._current()
        if not s:
            return
        self.lbl_subj.configure(text=f"「{s}」的关键词")
        self.txt.delete("1.0", "end")
        self.txt.insert("1.0", "\n".join(self.rules.get(s, [])))

    def _commit_current(self):
        s = self._current()
        if s:
            self.rules[s] = [ln.strip() for ln in self.txt.get("1.0", "end").splitlines() if ln.strip()]

    def _add_subject(self):
        self._commit_current()
        name = SimplePrompt(self, "新增科目", "科目名称（如：信息技术）").result
        if name and name not in self.rules:
            self.rules[name] = []
            self._fill_list()
            idx = list(self.rules).index(name)
            self.list_subj.selection_clear(0, "end")
            self.list_subj.selection_set(idx)
            self._load_keywords()
            self.txt.focus_set()

    def _del_subject(self):
        s = self._current()
        if not s:
            return
        if messagebox.askyesno("删除科目", f"确定删除「{s}」及其关键词？"):
            self.rules.pop(s, None)
            self._fill_list()
            self.txt.delete("1.0", "end")
            self.lbl_subj.configure(text="关键词")

    def _restore(self):
        if messagebox.askyesno("恢复默认", "将丢弃当前修改，恢复初始关键词规则。继续吗？"):
            self.rules = {k: list(v) for k, v in core.DEFAULT_RULES.items()}
            self._fill_list()
            self.list_subj.selection_set(0)
            self._load_keywords()

    def _save(self):
        self._commit_current()
        self.on_save(self.rules)
        self.destroy()


class SimplePrompt(tk.Toplevel):
    def __init__(self, master, title: str, label: str):
        super().__init__(master)
        self.title(title)
        self.configure(bg=BG)
        self.resizable(False, False)
        self.transient(master)
        self.grab_set()
        self.result = None

        frm = ttk.Frame(self, padding=18)
        frm.pack(fill="both", expand=True)
        ttk.Label(frm, text=label, style="Sub.TLabel").pack(anchor="w")
        self.var = tk.StringVar()
        ent = ttk.Entry(frm, textvariable=self.var, width=30)
        ent.pack(fill="x", pady=(8, 14))
        ent.focus_set()
        btns = ttk.Frame(frm)
        btns.pack(fill="x")
        ttk.Button(btns, text="确定", style="Primary.TButton", command=self._ok).pack(side="right")
        ttk.Button(btns, text="取消", command=self.destroy).pack(side="right", padx=(0, 8))
        self.bind("<Return>", lambda e: self._ok())
        self.bind("<Escape>", lambda e: self.destroy())
        self.wait_window()

    def _ok(self):
        self.result = self.var.get().strip() or None
        self.destroy()


# ------------------------------------------------------------------ 入口

def main():
    try:
        if sys.platform == "win32":
            import ctypes
            try:
                ctypes.windll.shcore.SetProcessDpiAwareness(1)
            except Exception:
                pass
    except Exception:
        pass

    try:
        app = App()
    except Exception:
        err = traceback.format_exc()
        try:
            with open(ERROR_LOG, "a", encoding="utf-8") as f:
                f.write(err + "\n")
        except Exception:
            pass
        try:
            root = tk.Tk()
            root.withdraw()
            messagebox.showerror("启动失败", err[-800:])
        except Exception:
            pass
        return

    app.mainloop()


if __name__ == "__main__":
    main()
