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


VR_PAGE = """<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>__TITLE__</title>
<style>
:root{color-scheme:dark}
body{margin:0;background:#0d1117;color:#c9d1d9;font:13px/1.6 -apple-system,"Segoe UI",Helvetica,Arial,"PingFang SC","Microsoft YaHei",sans-serif}
header{padding:18px 22px;border-bottom:1px solid #21262d}
h1{font-size:16px;margin:0 0 6px;font-weight:600}
.stat{color:#8b949e}
a{color:#58a6ff;text-decoration:none}
a:hover{text-decoration:underline}
.wrap{padding:16px 22px}
table{border-collapse:collapse;width:100%;font-size:12px}
th,td{border-bottom:1px solid #21262d;padding:7px 8px;text-align:left;vertical-align:top}
th{color:#8b949e;font-weight:500;position:sticky;top:0;background:#0d1117}
td.n{text-align:right;white-space:nowrap;color:#8b949e}
.tag{display:inline-block;padding:1px 6px;border-radius:10px;background:#1f6feb33;color:#79c0ff;font-size:11px;margin-left:6px}
.release{margin:10px 0 16px;padding:10px 12px;border:1px solid #21262d;border-radius:8px;background:#161b22}
code{font-family:ui-monospace,SFMono-Regular,Menlo,monospace;font-size:11px;color:#7ee787}
</style></head><body>
<header>
  <h1>__TITLE__</h1>
  <div class="stat" id="sub">__SUB__</div>
</header>
<div class="wrap">
  <div class="release">
    Release：<a id="rel" href="__RELEASE__">__TAG__</a>　
    <a href="https://github.com/__REPO__/releases/tag/__TAG__">查看全部分卷资产</a>
    <div class="stat" style="margin-top:6px" id="assets">分卷清单加载中…</div>
  </div>
  <table><thead><tr><th>pak 容器</th><th>原始路径</th><th class="n">大小</th></tr></thead>
  <tbody>__ROWS__</tbody></table>
</div>
<script>
const TAG="__TAG__",REPO="__REPO__";
(async()=>{try{
  const r=await fetch(`https://api.github.com/repos/${REPO}/releases/tags/${TAG}`);
  if(!r.ok) throw new Error(r.status);
  const d=await r.json();
  const a=(d.assets||[]).filter(x=>x.name!==`VR_PAK_MANIFEST.tsv`);
  document.getElementById('assets').innerHTML=a.length
    ? '分卷：'+a.map(x=>`<a href="${x.browser_download_url}">${x.name}</a> (${(x.size/1048576).toFixed(1)}MB)`).join('　')
    : '该 Release 暂无分卷资产';
}catch(e){document.getElementById('assets').textContent='分卷清单需联网查询，请直接打开 Release 页面';}})();
</script>
</body></html>
"""


def build_vr(out: str, args) -> str:
    """根据 VR_PAK_MANIFEST.tsv 生成 vr/ 清单页，返回首页导航片段。"""
    man = getattr(args, "vr_manifest", "") or ""
    if not man or not os.path.isfile(man):
        print("[vr] 未提供 VR 清单，跳过 vr/ 页面")
        return "VR pak 清单未生成"
    rows: list[dict] = []
    total = 0
    with open(man, encoding="utf-8", errors="replace") as f:
        for i, line in enumerate(f):
            line = line.rstrip("\r\n")
            if not line.strip():
                continue
            cols = line.split("\t")
            if i == 0 and cols[0].strip().lower() == "path":
                continue
            try:
                size = int(cols[-1].strip())
            except (ValueError, IndexError):
                continue
            path = cols[0].strip()
            name = path.replace("\\", "/").rstrip("/").split("/")[-1] or path
            rows.append({"name": name, "path": path, "bytes": size, "sizeText": fmt(size)})
            total += size
    rows.sort(key=lambda r: -r["bytes"])

    repo = args.repo or "ytpdre/motion2"
    tag = args.vr_tag
    release = f"https://github.com/{repo}/releases/tag/{tag}"
    vr_dir = os.path.join(out, "vr")
    os.makedirs(vr_dir, exist_ok=True)
    json.dump({
        "releaseTag": tag,
        "releaseUrl": release,
        "totalBytes": total,
        "totalText": fmt(total),
        "files": rows,
    }, open(os.path.join(vr_dir, "index.json"), "w", encoding="utf-8"),
        ensure_ascii=False, separators=(",", ":"))

    tr = "".join(
        "<tr><td><code>{}</code></td><td>{}</td><td class=\"n\">{}</td></tr>".format(
            r["name"], r["path"], r["sizeText"])
        for r in rows)
    html = (VR_PAGE
            .replace("__TITLE__", "Emilia's PLAYROOM · VR pak 容器")
            .replace("__SUB__", f"{len(rows)} 个 pak 容器 · 合计 {fmt(total)}（已剔除 .net/Android 等无关内容）")
            .replace("__ROWS__", tr or "<tr><td colspan=3>无数据</td></tr>")
            .replace("__RELEASE__", release)
            .replace("__TAG__", tag)
            .replace("__REPO__", repo))
    open(os.path.join(vr_dir, "index.html"), "w", encoding="utf-8").write(html)
    print(f"[vr] files={len(rows)} bytes={total} ({fmt(total)}) -> vr/")
    return f'<a href="vr/">VR pak 清单 · {len(rows)} 个 · {fmt(total)}</a>'


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--title", default="Emilia's PLAYROOM · MorphTarget")
    ap.add_argument("--max-bytes", type=int, default=900_000_000,
                    help="单站硬上限，超过即报错（GitHub Pages 限制 1GB）")
    ap.add_argument("--shard-bytes", type=int, default=0,
                    help="分片目标体积，0 表示不分片（等于 --max-bytes）")
    ap.add_argument("--part", type=int, default=1, help="只构建第 N 个分片（从 1 开始）")
    ap.add_argument("--site-count", type=int, default=0,
                    help="分片总数，用于页面提示下一站；0 表示自动")
    ap.add_argument("--list-parts", action="store_true", help="只打印分片规划，不生成站点")
    ap.add_argument("--template", default=".github/pages/morph-viewer.html")
    ap.add_argument("--vr-manifest", default="",
                    help="VR_PAK_MANIFEST.tsv 路径；提供时额外生成 vr/ 清单页")
    ap.add_argument("--vr-tag", default="vr-paks-1", help="VR pak Release 标签")
    ap.add_argument("--repo", default="", help="owner/repo，用于拼 Release 下载链接")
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

    shard_bytes = args.shard_bytes or args.max_bytes
    if shard_bytes > args.max_bytes:
        shard_bytes = args.max_bytes

    # 按体积顺序装箱，保证每次运行得到完全相同的分片划分
    parts: list[list[dict]] = [[]]
    part_bytes: list[int] = [0]
    for m in meshes:
        if part_bytes[-1] and part_bytes[-1] + m["bytes"] > shard_bytes:
            parts.append([])
            part_bytes.append(0)
        parts[-1].append(m)
        part_bytes[-1] += m["bytes"]

    total_parts = len(parts)
    if args.list_parts:
        for i, (chunk, nb) in enumerate(zip(parts, part_bytes), start=1):
            morphs = sum(len(x["morphs"]) for x in chunk)
            print(f"[shard] part{i} meshes={len(chunk)} morphs={morphs} bytes={nb} ({fmt(nb)})")
        print(f"[shard] total_parts={total_parts} meshes={len(meshes)} bytes={sum(part_bytes)}")
        return 0

    if args.part < 1 or args.part > total_parts:
        print(f"[fatal] part={args.part} 超出范围 1..{total_parts}", file=sys.stderr)
        return 4

    selected = parts[args.part - 1]
    used = part_bytes[args.part - 1]
    skipped = len(meshes) - len(selected)
    site_count = args.site_count or total_parts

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
        "part": args.part,
        "siteCount": site_count,
        "shardBytes": shard_bytes,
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
    vr_nav = build_vr(out, args)
    html = (tpl.replace("__TITLE__", args.title)
               .replace("__COUNT__", stat)
               .replace("__VR_NAV__", vr_nav))
    open(os.path.join(out, "index.html"), "w", encoding="utf-8").write(html)
    open(os.path.join(out, ".nojekyll"), "w").write("")

    total = 0
    for root, _dirs, files in os.walk(out):
        for f in files:
            total += os.path.getsize(os.path.join(root, f))

    print(f"[site] part={args.part}/{site_count} meshes={len(selected)} others={skipped} bytes={total} ({fmt(total)})")
    print(f"[site] morphs={sum(len(m['morphs']) for m in selected)} dataFiles={len(os.listdir(data_dst))}")
    if skipped:
        open(os.path.join(out, "SHARD_NOTICE.txt"), "w", encoding="utf-8").write(
            f"本页为第 {args.part}/{site_count} 个分片站点，其余 {skipped} 个网格位于其它 motionN 站点。\n")
        print(f"[site] 警告: {skipped} 个网格未纳入，需拆分到下一个站点")
    if total > 1_000_000_000:
        print("[site] 错误: 站点总量已超过 GitHub Pages 1GB 限制", file=sys.stderr)
        return 3
    return 0


if __name__ == "__main__":
    sys.exit(main())
