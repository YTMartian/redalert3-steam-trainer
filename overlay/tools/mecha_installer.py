"""Interactive resource installer for the single-file Windows distribution."""
import ctypes
import sys
from pathlib import Path
from queue import Queue, Empty
from threading import Thread

from mecha_king_pack import MOUNT, PACK, configure, game_version, launch_configs


def install(root):
    configure(root, root / "Data" / PACK, game_version(root), False)


def run(arguments):
    import tkinter as tk
    from tkinter import filedialog, messagebox, ttk

    window = tk.Tk()
    window.title("特殊单位资源包")
    window.withdraw()
    try:
        if arguments:
            root = Path(arguments[0])
        else:
            selected = filedialog.askdirectory(parent=window, title="选择红警 3 或起义时刻的安装目录")
            if not selected:
                return 0
            root = Path(selected)
        ep = game_version(root)
        pack = root / "Data" / PACK
        manage = sys.argv[1] == "--manage-mecha"
        window.resizable(False, False)
        frame = ttk.Frame(window, padding=18)
        frame.pack()
        status = tk.StringVar()
        ttk.Label(frame, textvariable=status).pack(anchor="w")
        ttk.Label(frame, text=str(root)).pack(anchor="w", pady=8)
        bar = ttk.Progressbar(frame, mode="indeterminate")
        actions = ttk.Frame(frame)
        actions.pack(anchor="w")
        window.deiconify()
        result = Queue()

        def build(remove):
            try:
                result.put((configure(root, pack, ep, remove), None))
            except Exception as exc:
                result.put((None, exc))

        def poll(remove):
            try:
                note, error = result.get_nowait()
            except Empty:
                window.after(150, poll, remove)
                return
            bar.stop()
            bar.pack_forget()
            window.protocol("WM_DELETE_WINDOW", window.quit)
            if error:
                messagebox.showerror("资源包操作失败", str(error), parent=window)
            elif remove:
                messagebox.showinfo("卸载特殊单位资源包", note or "已卸载。下次启动游戏时生效。", parent=window)
            else:
                messagebox.showinfo("特殊单位资源包已安装",
                                    "下次启动游戏时生效。进局后，在「召唤部队 → 特殊单位」选择将军刽子手。",
                                    parent=window)
            if manage:
                refresh()
            else:
                window.quit()

        def start(remove):
            for button in actions.winfo_children():
                button.destroy()
            status.set("正在卸载资源包…" if remove else "正在从本机游戏文件生成特殊单位资源包…")
            bar.pack(fill="x")
            bar.start()
            window.protocol("WM_DELETE_WINDOW", lambda: None)
            Thread(target=build, args=(remove,)).start()
            window.after(150, poll, remove)

        def refresh():
            configs = launch_configs(root, ep)
            mounted = sum(any(line.strip() == MOUNT for line in cfg.read_bytes().splitlines())
                          for cfg in configs)
            exists = pack.is_file()
            installed = exists and mounted == len(configs)
            if installed:
                state = "已安装"
            elif not mounted:
                state = "已停用，资源文件待清理" if exists else "未安装"
            else:
                state = "安装不完整"
            status.set(("起义时刻 1.0" if ep else "红警 3 1.12") + " · " + state)
            if not installed:
                ttk.Button(actions, text="安装资源包", command=lambda: start(False)).pack(side="left")
            if exists or mounted:
                label = "清理资源文件" if exists and not mounted else "卸载资源包"
                ttk.Button(actions, text=label, command=lambda: start(True)).pack(side="left")

        if manage:
            refresh()
        else:
            start(False)
        window.mainloop()
    finally:
        window.destroy()


def main():
    try:
        return run(sys.argv[2:])
    except Exception as exc:
        ctypes.windll.user32.MessageBoxW(None, str(exc), "资源包安装失败", 0x10)
        return 1
