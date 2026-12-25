#!/usr/bin/env python3
"""从 MorphDump 产物生成静态站点（motion2 / motion3 / motion4 ...）。

用法:
  python tools/build_site.py --src <解包目录> --out <站点目录> --title <标题> \
      --max-bytes 900000000 --template .github/pages/morph-viewer.html
"""
from __future__ import annotations

import argparse
import json
import os
import shutil
import sys


def fmt(n: float) -> str:
    for unit, div in (("GB", 1024 ** 3), ("MB", 1024 ** 2), ("KB", 1024)):
        if n >= div:
            return f"{n/div:.1f}{unit}"
    return f"{n:.0f}B"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--title", default="Emilia's PLAYROOM · MorphTarget")
    ap.add_argument("--max-bytes", type=int, default=900_000_000)
    ap.add_argument("--template", default=".github/pages/morph-viewer.html")
    args = ap.parse_args()

    src = os.path.abspath(args.src)
    out = os.path.abspath(args.out)
    idx_path = os.path.join(src, "morph_index.json")
    if not os.path.isfile(idx_path):
        print(f"[fatal] morph_index.json 不存在: {idx_path}", file=sys.stderr)
        return 2

    raw = json.load(open(idx_path, encoding="utf-8"))
    counts = raw.get("counts", {})
    data_src = os.path.join(src, "data")
    data_dst = os.path.join(out, "data")
    os.makedirs(data_dst, exist_ok=True)

    meshes = []
    for m in raw.get("meshes", []):
        base = [b for b in (m.get("base") or []) if b.get("file")]
        morphs = []
        for mo in (m.get("morphs") or []):
            files = [f for f in (mo.get("files") or []) if f.get("count", 0) > 0 and f.get("file")]
            if files:
                morphs.append({"name": mo.get("name") or f"morph_{mo.get('index')}", "files": files})
        if not base or not morphs:
            continue
        size = sum(os.path.getsize(os.path.join(data_src, b["file"])) for b in base if os.path.isfile(os.path.join(data_src, b["file"])))
        size += sum(
            os.path.getsize(os.path.join(data_src, f["file"]))
            for mo in morphs for f in mo["files"] if os.path.isfile(os.path.join(data_src, f["file"]))
        )
        meshes.append({
            "slug": m.get("slug"),
            "path": m.get("path"),
            "label": (m.get("path") or "").split("/")[-1].replace(".uasset", ""),
            "base": base,
            "baseCount": base[0].get("count", 0),
            "morphs": morphs,
            "morphNames": [mo["name"] for mo in morphs],
            "bytes": size,
        })

    meshes.sort(key=lambda x: x["label"].lower())

    selected, used, skipped = [], 0, 0
    for m in meshes:
        if used + m["bytes"] <= args.max_bytes:
            selected.append(m)
            used += m["bytes"]
        else:
            skipped += 1

    for m in selected:
        for b in m["base"]:
            s = os.path.join(data_src, b["file"])
            if os.path.isfile(s):
                shutil.copy2(s, os.path.join(data_dst, b["file"]))
        for mo in m["morphs"]:
            for f in mo["files"]:
                s = os.path.join(data_src, f["file"])
                if os.path.isfile(s):
                    shutil.copy2(s, os.path.join(data_dst, f["file"]))
        meta = {
            "slug": m["slug"],
            "path": m["path"],
            "base": m["base"],
            "morphs": [{"index": i, "name": mo["name"], "files": mo["files"]} for i, mo in enumerate(m["morphs"])],
        }
        json.dump(meta, open(os.path.join(data_dst, m["slug"] + ".json"), "w", encoding="utf-8"),
                  ensure_ascii=False, separators=(",", ":"))

    site_index = {
        "generatedAt": raw.get("generatedAt"),
        "counts": counts,
        "selected": len(selected),
        "skipped": skipped,
        "meshes": [
            {k: m[k] for k in ("slug", "path", "label", "base", "baseCount", "morphs", "morphNames")}
            for m in selected
        ],
    }
    json.dump(site_index, open(os.path.join(out, "index.json"), "w", encoding="utf-8"),
              ensure_ascii=False, separators=(",", ":"))

    tpl = open(args.template, encoding="utf-8").read()
    stat = (f"{counts.get('meshesWithData', 0)}/{counts.get('meshes', 0)} 网格 · "
            f"{counts.get('morphsWithData', 0)} 形态键 · {counts.get('deltas', 0):,} delta")
    html = tpl.replace("__TITLE__", args.title).replace("__COUNT__", stat)
    open(os.path.join(out, "index.html"), "w", encoding="utf-8").write(html)
    open(os.path.join(out, ".nojekyll"), "w").write("")

    total = 0
    for root, _dirs, files in os.walk(out):
        for f in files:
            total += os.path.getsize(os.path.join(root, f))

    print(f"[site] meshes={len(selected)} skipped={skipped} bytes={total} ({fmt(total)})")
    print(f"[site] morphs={sum(len(m['morphs']) for m in selected)} dataFiles={len(os.listdir(data_dst))}")
    if skipped:
        open(os.path.join(out, "SHARD_NOTICE.txt"), "w", encoding="utf-8").write(
            f"{skipped} 个网格因超出单站预算未纳入本仓库，请用剩余额度部署到 motion3 / motion4 等新站点。\n")
        print(f"[site] 警告: {skipped} 个网格未纳入，需拆分到下一个站点")
    if total > 1_000_000_000:
        print("[site] 错误: 站点总量已超过 GitHub Pages 1GB 限制", file=sys.stderr)
        return 3
    return 0


if __name__ == "__main__":
    sys.exit(main())
