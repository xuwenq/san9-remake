#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""三国志9重制版「有背景立绘」自动裁剪工具。

用途：把大图按人脸构图裁剪成 502×800（头像立绘标准尺寸），供「头像编辑器 → 导入图片 / 替换大图立绘」使用。
规则：以人脸框高度为比例尺（默认人脸高度约占画面 17%，与现有 502×800 立绘的构图一致），
      人脸水平居中、面部中心落在画面上方约 25% 处；可配合 --exclude 避开原图上的姓名题字/竖幅；
      若同目录存在配对抠图（*_抠图_* 或「无背景」目录同名文件），用抠图透明区域校验头顶不被裁掉。

依赖：Python 3.10+、Pillow、numpy、opencv-python（cv2.FaceDetectorYN，OpenCV ≥ 4.7）。
用法示例：
  python tools/portrait-autocrop/autocrop.py --input <候选图目录> --output <输出目录> --exclude tools/portrait-autocrop/exclude.json --overview
输入文件配对规则（任选其一，也可处理单张图片）：
  1) 同目录文件名：<名字>_原图_xxx.jpg 与 <名字>_抠图_xxx.png 成对；
  2) 单张图片：同级/上级「无背景」目录下有同名文件时自动配对作抠图；
  3) 单张图片无抠图也可处理（仅用脸框构图）。
输出文件：<名字>_502x800.<ext>；--overview 时另存 预览总览.png；--name-map 可把 <名字> 映射成指定输出前缀。
"""
import argparse
import json
import math
import os
import re
import sys

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

DEFAULT_MODEL = os.path.join(os.path.dirname(os.path.abspath(__file__)), "yunet.onnx")
IMAGE_EXTS = (".png", ".jpg", ".jpeg", ".webp")


class FaceDetector:
    def __init__(self, model_path):
        self._model = model_path
        self._det = None

    def detect(self, rgb):
        """返回最佳人脸归一化字段（Score/Left/Top/Width/Height/EyeX/...），失败返回 None。"""
        if self._det is None:
            self._det = cv2.FaceDetectorYN_create(self._model, "", (320, 320), 0.6, 0.3, 5000)
        bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)
        h, w = bgr.shape[:2]
        scale = 1.0
        if max(w, h) > 1600:
            scale = 1600.0 / max(w, h)
            bgr = cv2.resize(bgr, (max(1, int(round(w * scale))), max(1, int(round(h * scale)))),
                             interpolation=cv2.INTER_AREA)
        sh, sw = bgr.shape[:2]
        self._det.setInputSize((sw, sh))
        _, faces = self._det.detect(bgr)
        if faces is None or len(faces) == 0:
            return None
        best = max(faces, key=lambda f: float(f[14]))
        x, y, bw, bh = [float(v) for v in best[:4]]
        re_x, re_y, le_x, le_y = [float(v) for v in best[4:8]]
        nx, ny = float(best[8]), float(best[9])
        rm_x, rm_y, lm_x, lm_y = [float(v) for v in best[10:14]]
        return dict(Score=float(best[14]), Left=x / sw, Top=y / sh, Width=bw / sw, Height=bh / sh,
                    EyeX=(re_x + le_x) / 2 / sw, EyeY=(re_y + le_y) / 2 / sh,
                    NoseX=nx / sw, NoseY=ny / sh,
                    MouthX=(rm_x + lm_x) / 2 / sw, MouthY=(rm_y + lm_y) / 2 / sh)


def find_pairs(input_dir):
    """扫描目录得到 [(key, 原图路径, 抠图路径或None)]。"""
    files = sorted(f for f in os.listdir(input_dir) if f.lower().endswith(IMAGE_EXTS))
    groups = {}
    for f in files:
        m = re.match(r"^(.+?)_(原图|抠图)_(.+)$", os.path.splitext(f)[0])
        if m:
            key, kind = m.group(1), m.group(2)
            entry = groups.setdefault(key, {})
            entry["原图" if kind == "原图" else "cutout"] = os.path.join(input_dir, f)
        elif "_原图_" not in f and "_抠图_" not in f:
            key = os.path.splitext(f)[0]
            entry = groups.setdefault(key, {})
            entry.setdefault("原图", os.path.join(input_dir, f))
            cut = _find_sibling_cutout(os.path.join(input_dir, f))
            if cut:
                entry["cutout"] = cut
    result = []
    for key, e in groups.items():
        full = e.get("原图")
        if not full:
            continue
        result.append((key, full, e.get("cutout")))
    return result


def _find_sibling_cutout(path):
    directory = os.path.dirname(path)
    name = os.path.splitext(os.path.basename(path))[0]
    parent = os.path.dirname(directory)
    for folder in (os.path.join(directory, "无背景"), os.path.join(parent, "无背景")):
        if not os.path.isdir(folder):
            continue
        for ext in IMAGE_EXTS:
            candidate = os.path.join(folder, name + ext)
            if os.path.isfile(candidate):
                return candidate
    # 也识别 [IT-XIAOBIN]抠图结果 子目录（文件名形如 [IT-XIAOBIN]-<原名>_<时间戳>.png）
    for base in (directory, parent):
        cut_dir = os.path.join(base, "[IT-XIAOBIN]抠图结果")
        if not os.path.isdir(cut_dir):
            continue
        pattern = re.compile(r"^\[IT-XIAOBIN\]-" + re.escape(name) + r"(?:_\d+)?\.(?:png|webp|jpg|jpeg)$", re.IGNORECASE)
        for f in sorted(os.listdir(cut_dir)):
            if pattern.match(f):
                return os.path.join(cut_dir, f)
    return None


def compute_crop(width, height, face, exclude=None, aspect=502.0 / 800.0, face_height_frac=0.17, face_y_frac=0.25,
                 cutout_rgba=None):
    """返回 (x0, y0, cw, ch) 源图像素坐标，比例锁定 aspect。"""
    fh = face["Height"] * height
    fcx = (face["Left"] + face["Width"] / 2) * width
    fcy = (face["Top"] + face["Height"] / 2) * height
    ch = fh / face_height_frac
    cw = ch * aspect
    if ch > height:
        ch = float(height); cw = ch * aspect
    if cw > width:
        cw = float(width); ch = cw / aspect
    left = (exclude[0] * width) if exclude else 0.0
    right = (exclude[1] * width) if exclude else float(width)
    if cw > right - left:
        cw = right - left; ch = cw / aspect
    if ch > height:
        ch = float(height); cw = ch * aspect
    # 有姓名题字排除区且人脸靠近排除边界时，按可用空间缩小裁剪框以保持人脸水平居中；
    # 无排除区时不强求居中（超大特写原图强行缩到居中会过度放大）。
    max_cw = 2.0 * min(fcx - left, right - fcx)
    if (left > 0 or right < width) and max_cw >= 24 and cw > max_cw and max_cw >= 0.75 * cw:
        cw = max_cw; ch = cw / aspect
    if ch > height:
        ch = float(height); cw = ch * aspect
    # 用抠图的透明区域检查头顶：只取人脸横向附近，避免被长枪/旗帜等细长物带偏
    if cutout_rgba is not None:
        alpha = np.asarray(cutout_rgba.getchannel("A"))
        ch_, cw_ = alpha.shape
        fx0 = max(0, int(fcx - face["Width"] * width))
        fx1 = min(cw_, int(fcx + face["Width"] * width) + 1)
        if fx1 > fx0:
            rows = np.where((alpha[:, fx0:fx1] > 16).any(axis=1))[0]
            if len(rows):
                head_top = int(rows[0])
                expected_y0 = int(round(fcy - face_y_frac * ch))
                if expected_y0 > head_top:
                    ch = min(ch, height)
                    cw = min(cw, width)
                    # 只上移到刚好露出头顶，避免把人脸压得太低
                    shift = expected_y0 - head_top
                    if shift <= 0.15 * ch:
                        y0_shift = head_top - int(round(0.01 * ch))
                        # 保持比例不变，只移动 y0 由调用方处理
                        return _finish_crop(width, height, fcx, fcy, cw, ch, left, right, face_y_frac, y0_override=max(0, y0_shift))
    return _finish_crop(width, height, fcx, fcy, cw, ch, left, right, face_y_frac)


def _finish_crop(width, height, fcx, fcy, cw, ch, left, right, face_y_frac, y0_override=None):
    x0 = int(round(fcx - cw / 2))
    x0 = max(int(round(left)), min(x0, int(round(right - cw))))
    x0 = max(0, min(x0, int(round(width - cw))))
    if y0_override is not None:
        y0 = int(y0_override)
    else:
        y0 = int(round(fcy - face_y_frac * ch))
    y0 = max(0, min(y0, int(round(height - ch))))
    return x0, y0, int(round(cw)), int(round(ch))


def resize_rgb(im, w, h):
    arr = np.asarray(im.convert("RGB"))
    interp = cv2.INTER_AREA if (arr.shape[1] > w or arr.shape[0] > h) else cv2.INTER_CUBIC
    return Image.fromarray(cv2.resize(arr, (w, h), interpolation=interp), "RGB")


def load_rgb(path):
    im = Image.open(path)
    has_alpha = im.mode in ("RGBA", "LA") or "transparency" in im.info
    if has_alpha:
        rgba = im.convert("RGBA")
        alpha = np.asarray(rgba.getchannel("A"))
        if (alpha < 255).any():
            # 透明底图片：用自身模糊+压暗的柔化背景合成，避免透明区域变黑
            arr = np.asarray(rgba)
            opaque = alpha > 16
            mean = arr[:, :, :3][opaque].mean(axis=0) if opaque.any() else np.array([60, 50, 42])
            base = Image.new("RGB", rgba.size, tuple(int(c) for c in np.clip(mean * 0.85, 0, 255)))
            base.paste(rgba, (0, 0), rgba)
            radius = max(6, min(rgba.size) // 18)
            blurred = np.asarray(base.filter(ImageFilter.GaussianBlur(radius))).astype(np.float32) * 0.72
            backdrop = Image.fromarray(np.clip(blurred, 0, 255).astype(np.uint8), "RGB")
            backdrop.paste(rgba, (0, 0), rgba)
            return backdrop
    return im.convert("RGB")


def build_overview(items, out_dir, cols=8, tw=125, th=199, filename="预览总览.png"):
    font = None
    for fp in (r"C:\Windows\Fonts\msyh.ttc", r"C:\Windows\Fonts\simhei.ttf"):
        if os.path.exists(fp):
            font = ImageFont.truetype(fp, 15)
            break
    rows = (len(items) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * (tw + 4), rows * (th + 24)), (35, 35, 35))
    draw = ImageDraw.Draw(sheet)
    for i, (label, path) in enumerate(items):
        im = Image.open(path).resize((tw, th))
        x, y = (i % cols) * (tw + 4), (i // cols) * (th + 24)
        sheet.paste(im, (x + 2, y + 20))
        draw.text((x + 4, y + 2), label, fill=(255, 230, 80), font=font)
    sheet.save(os.path.join(out_dir, filename))


def main(argv=None):
    ap = argparse.ArgumentParser(description="三国志9重制版头像自动裁剪（502×800）")
    ap.add_argument("--input", required=True, help="候选图目录")
    ap.add_argument("--output", required=True, help="输出目录")
    ap.add_argument("--width", type=int, default=502)
    ap.add_argument("--height", type=int, default=800)
    ap.add_argument("--face-height", type=float, default=0.17, help="目标：人脸框高度占裁剪画面高度的比例（默认0.17）")
    ap.add_argument("--face-y", type=float, default=0.25, help="目标：人脸框中心落在裁剪画面高度的比例（默认0.25）")
    ap.add_argument("--exclude", help="姓名题字排除配置 JSON：{名字: [左边界比例, 右边界比例]}，可按完整 key 或去掉末尾_序号的名字匹配")
    ap.add_argument("--name-map", help="可选输出名前缀映射 JSON：{key: 输出前缀}")
    ap.add_argument("--full-face-height", type=float, default=0.19,
                    help="全身类原图（主体高度远大于基准裁剪高度）使用的人脸占比，默认0.19，比半身类略紧")
    ap.add_argument("--full-height-ratio", type=float, default=1.5,
                    help="主体轮廓高度超过基准裁剪高度的该倍数时按全身类处理（默认1.5）")
    ap.add_argument("--tune", help="按名字微调 JSON：{名字: {face_height, face_y, dx, dy}}（dx/dy 为裁剪框宽高比例，负dx人物右移，正dy人物上移）")
    ap.add_argument("--format", choices=["png", "jpg", "webp"], default="png")
    ap.add_argument("--overview", action="store_true", help="生成预览总览.png")
    ap.add_argument("--model", default=DEFAULT_MODEL, help="YuNet 人脸检测模型路径")
    args = ap.parse_args(argv)

    os.makedirs(args.output, exist_ok=True)
    excludes = {}
    if args.exclude:
        with open(args.exclude, encoding="utf-8") as f:
            excludes = json.load(f)
    name_map = {}
    if args.name_map:
        with open(args.name_map, encoding="utf-8") as f:
            name_map = json.load(f)
    tunes = {}
    if args.tune:
        with open(args.tune, encoding="utf-8") as f:
            tunes = json.load(f)
    detector = FaceDetector(args.model)
    aspect = args.width / args.height
    pairs = find_pairs(args.input)
    if not pairs:
        print("未找到可处理的图片。")
        return 1
    items = []
    for key, full_path, cutout_path in pairs:
        src = load_rgb(full_path)
        W, H = src.size
        face = detector.detect(np.asarray(src))
        cutout_rgba = None
        if cutout_path and os.path.exists(cutout_path):
            try:
                cutout_rgba = Image.open(cutout_path).convert("RGBA")
                if cutout_rgba.size != src.size:
                    cutout_rgba = None
            except Exception:
                cutout_rgba = None
        if face is None or face["Score"] < 0.8:
            print(f"[警告] {key}: 未检测到可用人脸（{None if face is None else round(face['Score'], 2)}），改用整图居中裁剪")
            ch = min(H, W / aspect); cw = ch * aspect
            x0 = int(round((W - cw) / 2)); y0 = int(round((H - ch) / 2))
            crop = (x0, y0, int(round(cw)), int(round(ch)))
        else:
            base = re.sub(r"_\d+$", "", key)
            ex = excludes.get(key)
            if ex is None:
                ex = excludes.get(base)
            tune = tunes.get(key) or tunes.get(base) or {}
            fh_frac = float(tune.get("face_height", args.face_height))
            fy_frac = float(tune.get("face_y", args.face_y))
            # 全身类原图（主体轮廓远高于按半身比例算出的裁剪高度）人物更修长，略微放大、少留下半身
            if cutout_rgba is not None and "face_height" not in tune:
                alpha = np.asarray(cutout_rgba.getchannel("A"))
                rows = np.where((alpha > 16).any(axis=1))[0]
                subject_h = int(rows[-1] - rows[0] + 1) if len(rows) else 0
                base_ch = face["Height"] * H / fh_frac
                if subject_h > args.full_height_ratio * base_ch:
                    fh_frac = args.full_face_height
            crop = compute_crop(W, H, face, ex, aspect, fh_frac, fy_frac, cutout_rgba)
            x0, y0, cw, ch = crop
            dx = float(tune.get("dx", 0.0)); dy = float(tune.get("dy", 0.0))
            if dx or dy:
                left = int(round((ex[0] if ex else 0.0) * W)); right = int(round((ex[1] if ex else 1.0) * W))
                x0 = max(left, min(right - cw, max(0, min(W - cw, x0 + int(round(dx * cw))))))
                y0 = max(0, min(H - ch, y0 + int(round(dy * ch))))
            crop = (x0, y0, cw, ch)
        x0, y0, cw, ch = crop
        out_img = resize_rgb(src.crop((x0, y0, x0 + cw, y0 + ch)), args.width, args.height)
        prefix = name_map.get(key) or key
        out_name = f"{prefix}_{args.width}x{args.height}.{args.format}"
        out_path = os.path.join(args.output, out_name)
        if args.format == "png":
            out_img.save(out_path)
        elif args.format == "jpg":
            out_img.save(out_path, quality=95, subsampling=0)
        else:
            out_img.save(out_path, "WEBP", quality=95, method=6)
        label = name_map.get(key) or re.sub(r"_\d+$", "", key)
        items.append((label, out_path))
        fh_frac = (face["Height"] * H / ch) if face else 0.0
        print(f"{key:<14} 源{W}x{H} -> 裁剪({x0},{y0},{cw},{ch}) 脸高占{fh_frac:.2f} -> {out_name}")
    if args.overview:
        build_overview(items, args.output)
        print("预览总览:", os.path.join(args.output, "预览总览.png"))
    print(f"完成 {len(items)} 张 -> {args.output}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
