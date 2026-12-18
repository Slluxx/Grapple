"""Generate MinGW .def forwarders for the Grapple shim DLLs."""
from __future__ import annotations

import os
import struct
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ARTIFACTS = os.path.join(ROOT, "native", "artifacts")
SOURCE = os.path.join(ROOT, "native", "Grapple.Shim", "shim.c")
SYSTEM32 = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32")
TARGETS = ["version.dll", "dwmapi.dll", "winmm.dll"]


def read_exports(path: str) -> list[str]:
    data = open(path, "rb").read()
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    if data[pe:pe + 4] != b"PE\0\0":
        raise ValueError("not a PE file: " + path)
    coff = pe + 4
    sections = struct.unpack_from("<H", data, coff + 2)[0]
    opt_size = struct.unpack_from("<H", data, coff + 16)[0]
    opt = coff + 20
    magic = struct.unpack_from("<H", data, opt)[0]
    dd = opt + (112 if magic == 0x20B else 96)
    export_rva, export_size = struct.unpack_from("<II", data, dd)
    if export_rva == 0:
        return []

    section_table = opt + opt_size
    def rva_to_offset(rva: int) -> int:
        for i in range(sections):
            off = section_table + i * 40
            vsize, vaddr, rawsize, rawptr = struct.unpack_from("<IIII", data, off + 8)
            size = max(vsize, rawsize)
            if vaddr <= rva < vaddr + size:
                return rawptr + (rva - vaddr)
        raise ValueError(f"RVA {rva:x} is outside sections")

    export = rva_to_offset(export_rva)
    count = struct.unpack_from("<I", data, export + 24)[0]
    names_rva = struct.unpack_from("<I", data, export + 32)[0]
    names = rva_to_offset(names_rva)
    result: list[str] = []
    for i in range(count):
        name_rva = struct.unpack_from("<I", data, names + i * 4)[0]
        start = rva_to_offset(name_rva)
        end = data.index(b"\0", start)
        name = data[start:end].decode("ascii", "replace")
        if name and name not in result:
            result.append(name)
    return result


def build(name: str) -> None:
    source = os.path.join(SYSTEM32, name)
    exports = read_exports(source)
    if not exports:
        raise RuntimeError("no exports in " + source)
    stem = os.path.splitext(name)[0]
    orig = stem + "_orig"
    def_path = os.path.join(ARTIFACTS, stem + ".def")
    with open(def_path, "w", encoding="ascii") as f:
        f.write(f"LIBRARY {stem}\nEXPORTS\n")
        for export in exports:
            f.write(f"  {export}={orig}.{export}\n")
    out = os.path.join(ARTIFACTS, name)
    cmd = [
        "gcc", "-shared", "-O2", "-DNDEBUG", "-o", out, SOURCE, def_path,
        "-lws2_32", "-Wl,--enable-stdcall-fixup",
    ]
    print(" ", name, f"({len(exports)} exports)")
    subprocess.run(cmd, check=True)


def main() -> int:
    os.makedirs(ARTIFACTS, exist_ok=True)
    for target in TARGETS:
        build(target)
    return 0


if __name__ == "__main__":
    sys.exit(main())
