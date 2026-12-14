"""Build the Shogun Executioner override from the user's own Steam installation."""
from __future__ import annotations

import argparse
import os
import struct
import tempfile
from pathlib import Path

from extract_csf_names import refpack_decompress


ROW = struct.Struct("<12I")
HEADER = struct.Struct("<11I")
PAIR = struct.Struct("<II")
SUFFIXES = (".bin", ".relo", ".imp")
PACK = "TrainerMechaKing.big"
MOUNT = ("add-big Data\\" + PACK).encode("ascii")
MARKER = r"data\trainer_mechaking.id"
IDENTITY = b"RA3 Trainer / JapanMechaKing / 1"


class Big:
    def __init__(self, path):
        self.path = path
        self.entries = {}
        with path.open("rb") as f:
            magic, size, count, end = struct.unpack(">4sIII", f.read(16))
            if magic not in (b"BIG4", b"BIGF"):
                raise ValueError(f"Unexpected BIG signature in {path}")
            index = f.read(end - 16)
            cursor = 0
            for _ in range(count):
                offset, length = struct.unpack_from(">II", index, cursor)
                stop = index.index(0, cursor + 8)
                name = index[cursor + 8:stop].decode("ascii").lower()
                self.entries[name] = (offset, length)
                cursor = stop + 1

    def read(self, name):
        start, size = self.entries[name]
        with self.path.open("rb") as f:
            f.seek(start)
            raw = f.read(size)
        if raw[:2] in (b"\x10\xfb", b"\x90\xfb"):
            width = 4 if raw[0] & 128 else 3
            expected = int.from_bytes(raw[2:2 + width], "big")
            raw = refpack_decompress(raw)
            if len(raw) != expected:
                raise ValueError(f"Truncated compressed entry {name}")
        return raw


class Manifest:
    def __init__(self, raw, ep):
        prefix = 8 if ep else 4
        self.prefix = raw[:prefix]
        self.fields = list(HEADER.unpack_from(raw, prefix))
        cursor = prefix + HEADER.size
        end = cursor + self.fields[2] * ROW.size
        self.rows = list(ROW.iter_unpack(raw[cursor:end]))
        cursor = end
        sections = []
        for size in self.fields[7:]:
            sections.append(raw[cursor:cursor + size])
            cursor += size
        if cursor != len(raw):
            raise ValueError("Manifest section sizes do not match")
        self.refs, self.streams, self.names, self.sources = sections
        self.keys = {row[:2] for row in self.rows}

    def dependencies(self, row):
        start, count = row[4:6]
        return PAIR.iter_unpack(self.refs[start:start + 8 * count])

    def encode(self):
        sections = (self.refs, self.streams, self.names, self.sources)
        self.fields[2] = len(self.rows)
        self.fields[7:] = map(len, sections)
        return (self.prefix + HEADER.pack(*self.fields)
                + b"".join(ROW.pack(*r) for r in self.rows) + b"".join(sections))


def cstring(table, offset):
    return table[offset:table.index(0, offset) + 1]


def additions(donor, available):
    rows = {row[:2]: row for row in donor.rows}
    roots = {b"GameObject:JapanMechaKing\0", b"GameObject:JapanMechaKing_Collapse\0"}
    pending = [r[:2] for r in donor.rows if cstring(donor.names, r[6]) in roots]
    if not any(key[1] == 0x450BD734 for key in pending):
        raise ValueError("Missing JapanMechaKing donor")
    needed = set()
    while pending:
        key = pending.pop()
        if key in available or key in needed:
            continue
        needed.add(key)
        pending.extend(donor.dependencies(rows[key]))
    return needed


def payload_header(checksum, ep, index):
    tag = (0xBABB0000, 0xBABE0000, 0xBAB10000)[index]
    return (struct.pack("<I", tag) if ep else b"") + struct.pack("<I", checksum)


def append_assets(base, donor, wb, needed, ep):
    extra = [bytearray() for _ in SUFFIXES]
    rows = []
    starts = []
    for i, suffix in enumerate(SUFFIXES):
        name = "data\\worldbuilder" + suffix
        pos, length = wb.entries[name]
        head = payload_header(donor.fields[0], ep, i)
        with wb.path.open("rb") as f:
            f.seek(pos)
            if f.read(len(head)) != head or length != len(head) + sum(r[8+i] for r in donor.rows):
                raise ValueError(f"Unrecognized donor payload {name}")
        starts.append(pos + len(head))
    with wb.path.open("rb") as f:
        for row in donor.rows:
            sizes = row[8:11]
            if row[:2] in needed:
                if not sizes[0]:
                    raise ValueError("Donor contains an inherited asset without data")
                r = list(row)
                r[4] = len(base.refs)
                base.refs += donor.refs[row[4]:row[4] + 8 * row[5]]
                r[6], r[7] = len(base.names), len(base.sources)
                base.names += cstring(donor.names, row[6])
                base.sources += cstring(donor.sources, row[7])
                rows.append(r)
                for i, size in enumerate(sizes):
                    f.seek(starts[i])
                    extra[i].extend(f.read(size))
                    base.fields[4+i] = max(base.fields[4+i], size)
            for i, size in enumerate(sizes):
                starts[i] += size
    base.fields[3] += len(extra[0])
    base.rows.extend(rows)
    return extra


def write_big(path, entries):
    # BIG4 uses a little-endian file length and big-endian directory fields.
    end = 16 + sum(9 + len(name) for name in entries) + 8
    pos = (end + 63) & ~63
    index = bytearray()
    with path.open("wb") as f:
        for name, data in entries.items():
            index.extend(struct.pack(">II", pos, len(data)) + name.encode("ascii") + b"\0")
            f.seek(pos)
            f.write(data)
            pos = (f.tell() + 63) & ~63
        length = f.tell()
        f.seek(0)
        f.write(b"BIG4" + struct.pack("<I", length) + struct.pack(">II", len(entries), end))
        f.write(index + bytes.fromhex("4c32383015050001"))


def generate(root, path, ep):
    data = root / "Data"
    core = Big(data / ("StaticStream.big" if ep else "Core12.big"))
    wb = Big(data / "WBData.big")
    donor = Manifest(wb.read(r"data\worldbuilder.manifest"), ep)
    glob = Big(data / "GlobalStream.big") if ep else core
    version = "" if ep else ".12"
    shared = Manifest(glob.read("data\\global" + version + ".manifest"), ep).keys
    audio = Big(data / ("EnglishAudio.big" if ep else "EnglishAudio5.big"))
    shared |= Manifest(audio.read("data\\audio" + ("" if ep else ".5") + ".manifest"), ep).keys
    entries = {MARKER: IDENTITY}
    for quality in ("", "_m", "_l"):
        name = "data\\static" + quality + version
        base = Manifest(core.read(name + ".manifest"), ep)
        if base.fields[1] != donor.fields[1]:
            raise ValueError("Donor and game asset formats differ")
        needed = additions(donor, base.keys | shared)
        sizes = [sum(r[8+i] for r in base.rows) for i in range(3)]
        extra = append_assets(base, donor, wb, needed, ep)
        entries[name + ".manifest"] = base.encode()
        for i, suffix in enumerate(SUFFIXES):
            head = payload_header(base.fields[0], ep, i)
            original = core.read(name + suffix)
            if not original.startswith(head) or len(original) != len(head) + sizes[i]:
                raise ValueError(f"Unrecognized static payload {name + suffix}")
            entries[name + suffix] = original + extra[i]
        print(f"{name}: added {len(needed)} assets", flush=True)
    write_big(path, entries)
    packed = Big(path)
    for name, expected in entries.items():
        if packed.read(name) != expected:
            raise ValueError(f"Archive readback failed for {name}")


def atomic_write(path, data):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as tmp:
        tmp.write(data)
    try:
        os.replace(tmp.name, path)
    finally:
        Path(tmp.name).unlink(missing_ok=True)


def launch_configs(root, ep):
    configs = sorted(root.glob("RA3EP1_*_1.0.SkuDef" if ep else "RA3_*_1.12.SkuDef"))
    if not configs:
        raise ValueError("No matching game launch configuration")
    return configs


def configure(root, pack, ep, remove):
    import ctypes
    import hashlib
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateMutexW.argtypes = (wintypes.LPVOID, wintypes.BOOL, wintypes.LPCWSTR)
    kernel.CreateMutexW.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
    key = hashlib.sha256(str(pack.resolve()).casefold().encode()).hexdigest()
    handle = kernel.CreateMutexW(None, False, "Local\\RA3MechaPack-" + key)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        if ctypes.get_last_error() == 183:
            raise RuntimeError("该游戏的资源包正在处理中，请稍后重试。")
        return _configure(root, pack, ep, remove)
    finally:
        kernel.CloseHandle(handle)


def _configure(root, pack, ep, remove):
    configs = launch_configs(root, ep)
    existing = pack.exists()
    if existing:
        archive = Big(pack)
        if archive.read(MARKER) != IDENTITY:
            raise ValueError(f"Unrecognized file {pack}")
        for quality in (() if remove else ("", "_m", "_l")):
            stream = "data\\static" + quality + ("" if ep else ".12")
            for suffix in (".manifest", *SUFFIXES):
                start, length = archive.entries[stream + suffix]
                if length == 0 or start + length > pack.stat().st_size:
                    raise ValueError(f"Incomplete resource pack: {pack}")
    if not remove and not existing:
        with tempfile.NamedTemporaryFile(dir=pack.parent, delete=False) as tmp:
            temp = Path(tmp.name)
        try:
            generate(root, temp, ep)
            os.replace(temp, pack)
        finally:
            temp.unlink(missing_ok=True)
    for config in configs:
        old = config.read_bytes()
        lines = [line for line in old.splitlines(keepends=True) if line.strip() != MOUNT]
        if not remove:
            index = next(i for i, line in enumerate(lines) if line.lower().startswith(b"add-big "))
            lines.insert(index, MOUNT + (b"\r\n" if b"\r\n" in old else b"\n"))
        updated = b"".join(lines)
        if updated != old:
            atomic_write(config, updated)
    if remove:
        try:
            pack.unlink(missing_ok=True)
        except PermissionError as exc:
            if getattr(exc, "winerror", None) in (32, 33):
                return "启动配置已移除。游戏正在使用资源文件，下次启动游戏后可在这里清理。"
            raise


def game_version(root):
    if (root / "Data/ra3ep1_1.0.game").is_file():
        return True
    if (root / "Data/ra3_1.12.game").is_file():
        return False
    raise ValueError("请选择包含 RA3.exe 或 RA3EP1.exe 的 Steam 游戏安装目录。")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_dir", type=Path)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--install", action="store_true")
    mode.add_argument("--uninstall", action="store_true")
    mode.add_argument("--output", type=Path)
    args = parser.parse_args()
    root = args.game_dir.resolve(strict=True)
    ep = game_version(root)
    if args.output:
        if args.output.exists():
            parser.error("Output already exists")
        generate(root, args.output, ep)
    else:
        configure(root, root / "Data" / PACK, ep, args.uninstall)
