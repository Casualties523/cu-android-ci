#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_case_names.py —— 消除工程里「大小写仅差一位」的同名资源。

背景：
  反导出（AssetRipper）留下了 dislocatedBone / dislocatedbone、以及对应贴图两套文件：
    Assets/Sprite/dislocatedBone.asset          guid e6d01b4a…（场景里 limbDislocatedSprite 引用）
    Assets/Sprite/dislocatedbone.asset          guid 2124ffd0…
    Assets/Texture2D/dislocatedBone.png         guid 68f61dec…
    Assets/Texture2D/dislocatedbone.png         guid 141776d4…
  CI 跑在 Windows 上（tar 解包、文件系统大小写不敏感），两套文件 + 两套 .meta 会互相覆盖，
  最后只剩一份文件配一份 meta。结果就是：
    - 场景引用的那个 guid 找不到资产 → sprite 成 null；
    - 或者 sprite 还在、但它引用的贴图 guid 已被覆盖没了 → Image 采样到空贴图，
      实机表现就是医疗面板里"骨折/错位"那格显示成一个白方块。

  这里在 Unity 导入之前把冲突消掉：保留字典序第一个，其余改名加 __ciN 后缀（.meta 一起改）。
  guid 存在 .meta 里，改名不影响任何引用；这些资产也不在 Resources 下，改名不影响加载路径。
  另外做一层兜底：sprite 引用的贴图 guid 若已经不存在，按同名贴图（忽略大小写）+
  尺寸与 m_Rect 一致这两个条件回绑。

用法： python ci/fix_case_names.py ExportedProject
"""
import os
import re
import sys
import collections

MARK = "[fix_case]"

# Windows runner 的控制台默认 cp1252，打印中文会直接 UnicodeEncodeError 把步骤打挂
try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass


def walk_files(root):
    out = []
    for dirpath, _dirnames, filenames in os.walk(root):
        for fn in filenames:
            out.append(os.path.join(dirpath, fn))
    return out


def rename_with_meta(path, new_path):
    """资产与它的 .meta 一起改名（meta 名 = 资产名 + .meta），guid 保持不变。"""
    meta = path + ".meta"
    if os.path.exists(meta):
        os.rename(meta, new_path + ".meta")
    os.rename(path, new_path)


def remove_case_collisions(project):
    assets = os.path.join(project, "Assets")
    if not os.path.isdir(assets):
        print("%s assets dir not found: %s" % (MARK, assets))
        return 0
    # 只看资产本体：.meta 跟着本体走，不单独参与分组
    files = [f for f in walk_files(assets) if not f.endswith(".meta")]
    groups = collections.defaultdict(list)
    for f in files:
        groups[f.lower()].append(f)
    renamed = 0
    for _key, paths in sorted(groups.items()):
        if len(paths) < 2:
            continue
        paths.sort()
        keep = paths[0]
        print("%s keep %s" % (MARK, os.path.relpath(keep, project)))
        for i, p in enumerate(paths[1:], start=2):
            stem, ext = os.path.splitext(p)
            new_p = "%s__ci%d%s" % (stem, i, ext)
            if os.path.exists(new_p):
                print("%s skip (target exists) %s" % (MARK, new_p))
                continue
            rename_with_meta(p, new_p)
            renamed += 1
            print("%s rename %s -> %s" % (MARK, os.path.relpath(p, project),
                                          os.path.relpath(new_p, project)))
    return renamed


def build_guid_index(project):
    idx = {}
    assets = os.path.join(project, "Assets")
    for f in walk_files(assets):
        if not f.endswith(".meta"):
            continue
        try:
            with open(f, "r", encoding="utf-8", errors="replace") as fh:
                head = fh.read(400)
        except OSError:
            continue
        m = re.search(r"^guid: (\w+)", head, re.M)
        if m:
            idx[m.group(1)] = f[:-5]
    return idx


def repair_sprite_textures(project, guid_index):
    """sprite 的贴图 guid 悬空时，按同名贴图 + 尺寸吻合回绑。"""
    tex_by_stem = collections.defaultdict(list)
    for guid, p in guid_index.items():
        if p.lower().endswith(".png"):
            tex_by_stem[os.path.basename(p)[:-4].lower()].append((guid, p))
    fixed = 0
    for guid, p in list(guid_index.items()):
        if not p.lower().endswith(".asset"):
            continue
        try:
            with open(p, "r", encoding="utf-8", errors="replace") as fh:
                txt = fh.read()
        except OSError:
            continue
        if "Sprite:" not in txt:
            continue
        m = re.search(r"texture: \{fileID: \d+, guid: (\w+)", txt)
        if not m:
            continue
        tex_guid = m.group(1)
        if tex_guid in guid_index:
            continue
        name_m = re.search(r"m_Name: (\S+)", txt)
        rect_m = re.search(r"width: ([\d.]+)\s*\n\s*height: ([\d.]+)", txt)
        cands = tex_by_stem.get((name_m.group(1) if name_m else "").lower(), [])
        pick = None
        if len(cands) == 1:
            pick = cands[0]
        elif cands and rect_m:
            want = (float(rect_m.group(1)), float(rect_m.group(2)))
            for g2, p2 in cands:
                dims = png_size(p2)
                if dims and dims == want:
                    pick = (g2, p2)
                    break
        if not pick:
            print("%s dangling texture, no rebind candidate: %s -> %s" % (MARK, os.path.basename(p), tex_guid))
            continue
        new_txt = re.sub(r"(texture: \{fileID: \d+, guid: )\w+", r"\g<1>" + pick[0], txt, count=1)
        with open(p, "w", encoding="utf-8", newline="\n") as fh:
            fh.write(new_txt)
        fixed += 1
        print("%s rebind %s: %s -> %s (%s)" % (MARK, os.path.basename(p), tex_guid, pick[0],
                                               os.path.basename(pick[1])))
    return fixed


def png_size(path):
    try:
        with open(path, "rb") as fh:
            head = fh.read(33)
        if head[:8] != b"\x89PNG\r\n\x1a\n":
            return None
        import struct
        w, h = struct.unpack(">II", head[16:24])
        return (float(w), float(h))
    except OSError:
        return None


def main():
    if len(sys.argv) < 2:
        print("usage: fix_case_names.py <ExportedProject>")
        return 2
    project = sys.argv[1]
    renamed = remove_case_collisions(project)
    idx = build_guid_index(project)
    fixed = repair_sprite_textures(project, idx)
    print("%s renamed=%d rebound=%d" % (MARK, renamed, fixed))
    return 0


if __name__ == "__main__":
    sys.exit(main())
