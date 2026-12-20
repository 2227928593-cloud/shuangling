# -*- coding: utf-8 -*-
"""Local offline RapidOCR worker communicating over stdin/stdout JSON lines."""

import base64
import json
import math
import sys
from typing import Any, Dict, List, Optional, Tuple

import cv2
import numpy as np
from rapidocr import RapidOCR

PAD_PX = 24
DET_MAX_SIDE = 1920
MAX_WORK_SIDE = 3200
MIN_TEXT_SCORE = 0.35

_OCR_ENGINE: Optional[RapidOCR] = None


def get_engine() -> RapidOCR:
    """Lazily construct the local RapidOCR engine with bundled ONNX models."""
    global _OCR_ENGINE
    if _OCR_ENGINE is None:
        _OCR_ENGINE = RapidOCR(
            params={
                "Global.use_cls": False,
                "Global.text_score": 0.0,
                "Global.max_side_len": MAX_WORK_SIDE,
                "Global.log_level": "error",
                "Det.limit_side_len": DET_MAX_SIDE,
                "Det.limit_type": "max",
                "Det.thresh": 0.15,
                "Det.box_thresh": 0.18,
                "Det.unclip_ratio": 1.65,
                "Det.use_dilation": False,
                "Det.score_mode": "slow",
                "EngineConfig.onnxruntime.intra_op_num_threads": 2,
                "EngineConfig.onnxruntime.inter_op_num_threads": 1,
            }
        )
    return _OCR_ENGINE


def _is_cjk_or_fullwidth(ch: str) -> bool:
    code = ord(ch)
    return (
        (0x4E00 <= code <= 0x9FFF)
        or (0x3400 <= code <= 0x4DBF)
        or (0x3000 <= code <= 0x303F)
        or (0xFF00 <= code <= 0xFFEF)
    )


def _preprocess_image(bgr: np.ndarray) -> Tuple[np.ndarray, float, int]:
    """Upscale small/medium captures within Det.limit_side_len, normalize dark backgrounds, and pad."""
    orig_h, orig_w = bgr.shape[:2]
    avail = DET_MAX_SIDE - PAD_PX * 2
    max_side = max(orig_w, orig_h)
    min_side = min(orig_w, orig_h)

    scale = 1.0
    if min_side < 160 and max_side * 3 <= avail:
        scale = 3.0
    elif (orig_w < 1200 or orig_h < 960) and max_side * 2 <= avail:
        scale = 2.0

    if scale > 1.01:
        work = cv2.resize(
            bgr,
            (int(round(orig_w * scale)), int(round(orig_h * scale))),
            interpolation=cv2.INTER_CUBIC,
        )
    else:
        work = bgr

    gray = cv2.cvtColor(work, cv2.COLOR_BGR2GRAY)
    if float(np.median(gray)) < 112.0:
        work = 255 - work

    border_samples = np.concatenate(
        [work[0, :, :], work[-1, :, :], work[:, 0, :], work[:, -1, :]],
        axis=0,
    )
    bg_color = tuple(int(v) for v in np.median(border_samples, axis=0))
    padded = cv2.copyMakeBorder(
        work,
        PAD_PX,
        PAD_PX,
        PAD_PX,
        PAD_PX,
        cv2.BORDER_CONSTANT,
        value=bg_color,
    )
    return padded, scale, PAD_PX


def _poly_to_bounds(poly: Any, pad: int, scale: float, orig_w: int, orig_h: int) -> Tuple[float, float, float, float]:
    xs = [float(pt[0]) for pt in poly]
    ys = [float(pt[1]) for pt in poly]
    x0 = max(0.0, min(float(orig_w), (min(xs) - pad) / scale))
    y0 = max(0.0, min(float(orig_h), (min(ys) - pad) / scale))
    x1 = max(x0 + 1.0, min(float(orig_w), (max(xs) - pad) / scale))
    y1 = max(y0 + 1.0, min(float(orig_h), (max(ys) - pad) / scale))
    return x0, y0, x1, y1


def _ink_mask(gray_patch: np.ndarray, bg_luma: float, thresh: float = 32.0) -> np.ndarray:
    return np.abs(gray_patch.astype(np.float32) - bg_luma) > thresh


def _count_runs(mask_1d: np.ndarray) -> int:
    if mask_1d.size == 0:
        return 0
    arr = mask_1d.astype(np.int8)
    return int(np.sum(np.diff(np.concatenate(([0], arr, [0]))) == 1))


def _gap_has_ink(padded_gray: np.ndarray, bg_luma: float, gx0: float, gx1: float, gy0: float, gy1: float) -> bool:
    """Return True when a horizontal gap between same-line boxes contains stroke ink (e.g. ——, _, -)."""
    ph, pw = padded_gray.shape[:2]
    x0 = max(0, int(math.floor(gx0)))
    x1 = min(pw, int(math.ceil(gx1)))
    y0 = max(0, int(math.floor(gy0)))
    y1 = min(ph, int(math.ceil(gy1)))
    if x1 <= x0 or y1 <= y0:
        return False
    patch = _ink_mask(padded_gray[y0:y1, x0:x1], bg_luma, 28.0)
    col_has = np.any(patch, axis=0)
    return float(np.mean(col_has)) >= 0.22 and int(np.sum(col_has)) >= 3


def _is_clipped_edge_line(
    line_items: List[Dict[str, Any]],
    orig_gray: np.ndarray,
    bg_luma: float,
    ref_ink_h: float,
    ref_box_h: float,
    has_complete_line: bool,
) -> bool:
    """Detect partial lines sliced horizontally at the top or bottom border of a capture."""
    orig_h, orig_w = orig_gray.shape[:2]
    x0 = max(0, int(math.floor(min(it["x0"] for it in line_items))))
    x1 = min(orig_w, int(math.ceil(max(it["x1"] for it in line_items))))
    y0 = max(0, int(math.floor(min(it["y0"] for it in line_items))))
    y1 = min(orig_h, int(math.ceil(max(it["y1"] for it in line_items))))
    if x1 <= x0 or y1 <= y0:
        return False

    patch = _ink_mask(orig_gray[y0:y1, x0:x1], bg_luma, 32.0)
    row_dens = np.mean(patch, axis=1)
    ink_rows = np.where(row_dens > 0.015)[0]
    if len(ink_rows) == 0:
        return True
    ink_top = y0 + int(ink_rows[0])
    ink_bot = y0 + int(ink_rows[-1])
    ink_h = max(1, ink_bot - ink_top + 1)
    box_h = max(1.0, max(it["y1"] for it in line_items) - min(it["y0"] for it in line_items))
    peak_dens = float(np.max(row_dens))
    mean_sc = sum(it["sc"] for it in line_items) / len(line_items)

    for is_top in (True, False):
        touches = (ink_top <= 1) if is_top else (ink_bot >= orig_h - 2)
        if not touches:
            continue
        edge_y = 0 if is_top else (orig_h - 1)
        edge_mask = _ink_mask(orig_gray[edge_y, x0:x1], bg_luma, 32.0)
        edge_dens = float(np.mean(edge_mask))
        runs = _count_runs(edge_mask)

        # Ignore a solid full-width UI border line on the outermost 1px row.
        if runs == 1 and edge_dens > 0.92 and (x1 - x0) > orig_w * 0.5:
            inner_y = 1 if is_top else (orig_h - 2)
            if 0 <= inner_y < orig_h:
                edge_mask = _ink_mask(orig_gray[inner_y, x0:x1], bg_luma, 32.0)
                edge_dens = float(np.mean(edge_mask))
                runs = _count_runs(edge_mask)

        if edge_dens < 0.20:
            alt_y = 1 if is_top else (orig_h - 2)
            if 0 <= alt_y < orig_h and ((is_top and ink_top == 1) or (not is_top and ink_bot == orig_h - 2)):
                alt_mask = _ink_mask(orig_gray[alt_y, x0:x1], bg_luma, 32.0)
                alt_dens = float(np.mean(alt_mask))
                alt_runs = _count_runs(alt_mask)
                if not (alt_runs == 1 and alt_dens > 0.92):
                    edge_dens, runs = alt_dens, alt_runs

        ratio = edge_dens / max(peak_dens, 1e-4)
        if has_complete_line:
            if edge_dens >= 0.24 and ratio >= 0.52 and (ink_h <= ref_ink_h * 0.88 or box_h <= ref_box_h * 0.84):
                return True
            if edge_dens >= 0.14 and (ink_h <= ref_ink_h * 0.68 or box_h <= ref_box_h * 0.62):
                return True
            if edge_dens >= 0.22 and ratio >= 0.45 and mean_sc < 0.88:
                return True
        else:
            # Conservative threshold for single-line captures so tight complete lines are preserved.
            if edge_dens >= 0.35 and ratio >= 0.70 and runs >= 3 and ink_h < 11 and mean_sc < 0.82:
                return True
    return False


def _is_clipped_horiz_fragment(
    seg_item: Dict[str, Any],
    line_segments: List[Dict[str, Any]],
    orig_gray: np.ndarray,
    bg_luma: float,
    ref_ink_h: float,
) -> bool:
    """Drop isolated tiny fragments sliced vertically at the left or right image border."""
    if len(line_segments) <= 1:
        return False
    orig_h, orig_w = orig_gray.shape[:2]
    x0 = max(0, int(math.floor(seg_item["x0"])))
    x1 = min(orig_w, int(math.ceil(seg_item["x1"])))
    y0 = max(0, int(math.floor(seg_item["y0"])))
    y1 = min(orig_h, int(math.ceil(seg_item["y1"])))
    w = x1 - x0
    h = y1 - y0
    if w <= 0 or h <= 0:
        return True
    touches_left = x0 <= 1
    touches_right = x1 >= orig_w - 2
    if not (touches_left or touches_right):
        return False

    edge_x = 0 if touches_left else (orig_w - 1)
    edge_col = _ink_mask(orig_gray[y0:y1, edge_x], bg_luma, 32.0)
    if float(np.mean(edge_col)) < 0.30:
        return False

    txt = seg_item["text"].strip()
    sc = seg_item["sc"]
    if sc < 0.84 and (w <= max(14.0, ref_ink_h * 1.1) or len(txt) <= 2):
        return True
    if w <= max(8.0, ref_ink_h * 0.55) and sc < 0.92 and txt not in ("{", "}", "[", "]", "(", ")", "|", "1", "I", "l"):
        return True
    return False


def _extract_box_words(
    text: str,
    x0: float,
    y0: float,
    x1: float,
    y1: float,
    raw_entries: Optional[List[Tuple[str, float, float, float, float]]] = None,
) -> List[Dict[str, Any]]:
    """Convert a recognized box into tokens while preserving every char and exact intra-box spaces."""
    non_space = "".join(c for c in text if not c.isspace())
    if not non_space:
        return []

    space_breaks = set()
    pos = 0
    saw_space = False
    for ch in text:
        if ch.isspace():
            if pos > 0:
                saw_space = True
            continue
        if saw_space:
            space_breaks.add(pos)
            saw_space = False
        pos += 1

    if raw_entries and "".join(e[0] for e in raw_entries) == non_space:
        merged: List[Dict[str, Any]] = []
        cursor = 0
        for tok, wx0, wy0, wx1, wy1 in raw_entries:
            sp_before = cursor in space_breaks
            cursor += len(tok)
            tok_cjk = any(_is_cjk_or_fullwidth(c) for c in tok)
            if merged and not sp_before and not tok_cjk and not merged[-1]["is_cjk"]:
                prev = merged[-1]
                prev["text"] += tok
                prev["x0"] = min(prev["x0"], wx0)
                prev["y0"] = min(prev["y0"], wy0)
                prev["x1"] = max(prev["x1"], wx1)
                prev["y1"] = max(prev["y1"], wy1)
                prev["h"] = max(1.0, prev["y1"] - prev["y0"])
                prev["cy"] = (prev["y0"] + prev["y1"]) * 0.5
                continue
            merged.append(
                {
                    "text": tok,
                    "x0": wx0,
                    "y0": wy0,
                    "x1": wx1,
                    "y1": wy1,
                    "cy": (wy0 + wy1) * 0.5,
                    "h": max(1.0, wy1 - wy0),
                    "sp": sp_before,
                    "is_cjk": tok_cjk,
                }
            )
        return merged

    total_w = 0.0
    spans: List[Tuple[str, float, float, bool]] = []
    i = 0
    saw_sp = False
    while i < len(text):
        ch = text[i]
        if ch.isspace():
            total_w += 0.55
            if spans:
                saw_sp = True
            i += 1
            continue
        if _is_cjk_or_fullwidth(ch):
            spans.append((ch, total_w, total_w + 1.8, saw_sp))
            saw_sp = False
            total_w += 1.8
            i += 1
            continue
        j = i
        start_w = total_w
        while j < len(text) and not text[j].isspace() and not _is_cjk_or_fullwidth(text[j]):
            total_w += 1.0
            j += 1
        spans.append((text[i:j], start_w, total_w, saw_sp))
        saw_sp = False
        i = j

    total_w = max(1.0, total_w)
    bw = max(1.0, x1 - x0)
    bh = max(1.0, y1 - y0)
    out: List[Dict[str, Any]] = []
    for tok, s0, s1, sp in spans:
        wx0 = x0 + (s0 / total_w) * bw
        wx1 = max(wx0 + 1.0, x0 + (s1 / total_w) * bw)
        out.append(
            {
                "text": tok,
                "x0": wx0,
                "y0": y0,
                "x1": wx1,
                "y1": y1,
                "cy": (y0 + y1) * 0.5,
                "h": bh,
                "sp": sp,
            }
        )
    return out


def _group_into_lines(boxes: List[Dict[str, Any]]) -> List[List[Dict[str, Any]]]:
    """Cluster detected boxes into reading-order lines based on vertical center and overlap."""
    ordered = sorted(boxes, key=lambda item: (item["cy"], item["x0"]))
    lines: List[Dict[str, Any]] = []
    for item in ordered:
        placed = False
        for line in lines:
            max_h = max(line["h"], item["h"])
            min_h = max(1.0, min(line["y1"] - line["y0"], item["h"]))
            overlap = min(line["y1"], item["y1"]) - max(line["y0"], item["y0"])
            center_tol = max(6.0, 0.50 * max_h)
            same_row = abs(item["cy"] - line["cy"]) <= center_tol or (
                overlap >= 0.55 * min_h and abs(item["cy"] - line["cy"]) <= 0.68 * max_h
            )
            if same_row:
                line["items"].append(item)
                n = len(line["items"])
                line["cy"] = sum(it["cy"] for it in line["items"]) / n
                line["h"] = sum(it["h"] for it in line["items"]) / n
                line["y0"] = min(line["y0"], item["y0"])
                line["y1"] = max(line["y1"], item["y1"])
                placed = True
                break
        if not placed:
            lines.append(
                {
                    "cy": item["cy"],
                    "h": item["h"],
                    "y0": item["y0"],
                    "y1": item["y1"],
                    "items": [item],
                }
            )

    lines.sort(key=lambda ln: ln["cy"])
    return [sorted(ln["items"], key=lambda it: it["x0"]) for ln in lines]


def recognize_bgr(bgr: np.ndarray, ocr: Optional[RapidOCR] = None) -> List[Dict[str, Any]]:
    """Run two-stage lossless axis-aligned detection + recognition and filter clipped edge stubs."""
    if bgr is None or bgr.size == 0:
        return []

    orig_h, orig_w = bgr.shape[:2]
    orig_gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
    orig_bg = float(np.median(orig_gray))
    engine = ocr or get_engine()
    padded, scale, pad = _preprocess_image(bgr)
    padded_gray = cv2.cvtColor(padded, cv2.COLOR_BGR2GRAY)
    padded_bg = float(np.median(padded_gray))
    ph, pw = padded.shape[:2]

    det_res = engine(
        padded,
        use_det=True,
        use_cls=False,
        use_rec=False,
        return_word_box=True,
    )
    raw_boxes: List[Dict[str, Any]] = []
    if det_res is not None and getattr(det_res, "boxes", None) is not None and len(det_res.boxes) > 0:
        for box in det_res.boxes:
            pxs = [float(pt[0]) for pt in box]
            pys = [float(pt[1]) for pt in box]
            x0, y0, x1, y1 = _poly_to_bounds(box, pad, scale, orig_w, orig_h)
            raw_boxes.append(
                {
                    "px0": min(pxs),
                    "py0": min(pys),
                    "px1": max(pxs),
                    "py1": max(pys),
                    "x0": x0,
                    "y0": y0,
                    "x1": x1,
                    "y1": y1,
                    "cy": (y0 + y1) * 0.5,
                    "h": max(1.0, y1 - y0),
                }
            )

    # Single-line strip fallback when detection misses part or all of a compact single-line capture.
    ink_all = _ink_mask(orig_gray, orig_bg, 32.0)
    ys_ink, xs_ink = np.where(ink_all)
    if len(xs_ink) > 0:
        ix0, ix1 = int(xs_ink.min()), int(xs_ink.max()) + 1
        iy0, iy1 = int(ys_ink.min()), int(ys_ink.max()) + 1
        iw, ih = ix1 - ix0, iy1 - iy0
        row_has = np.any(ink_all[iy0:iy1, ix0:ix1], axis=1)
        is_single_band = ih <= 48 and bool(np.all(row_has))
        det_cover = 0.0
        if raw_boxes:
            cov = np.zeros(orig_w, dtype=bool)
            for b in raw_boxes:
                cov[max(0, int(math.floor(b["x0"]))) : min(orig_w, int(math.ceil(b["x1"])))] = True
            det_cover = float(np.sum(cov[ix0:ix1])) / max(1, iw)
        if is_single_band and (not raw_boxes or det_cover < 0.80):
            raw_boxes = [
                {
                    "px0": pad + ix0 * scale,
                    "py0": pad + iy0 * scale,
                    "px1": pad + ix1 * scale,
                    "py1": pad + iy1 * scale,
                    "x0": float(ix0),
                    "y0": float(iy0),
                    "x1": float(ix1),
                    "y1": float(iy1),
                    "cy": (iy0 + iy1) * 0.5,
                    "h": float(ih),
                }
            ]

    if not raw_boxes:
        return []

    grouped = _group_into_lines(raw_boxes)
    horiz_phs = [b["py1"] - b["py0"] for b in raw_boxes if (b["px1"] - b["px0"]) > (b["py1"] - b["py0"])]
    median_ph = float(np.median(horiz_phs)) if horiz_phs else 32.0
    line_bounds = [(min(b["py0"] for b in ln), max(b["py1"] for b in ln)) for ln in grouped]

    segments_by_line: List[List[Dict[str, Any]]] = []
    crop_list: List[np.ndarray] = []
    dt_box_list: List[np.ndarray] = []
    seg_meta: List[Dict[str, Any]] = []

    for l_idx, ln in enumerate(grouped):
        segs: List[List[Dict[str, Any]]] = [[ln[0]]]
        for item in ln[1:]:
            prev_seg = segs[-1]
            prev_px1 = max(it["px1"] for it in prev_seg)
            prev_py0 = min(it["py0"] for it in prev_seg)
            prev_py1 = max(it["py1"] for it in prev_seg)
            seg_h = max(1.0, max(prev_py1, item["py1"]) - min(prev_py0, item["py0"]))
            pgap = item["px0"] - prev_px1
            should_merge = False
            if pgap <= max(4.0, 0.25 * seg_h):
                should_merge = True
            elif pgap <= max(seg_h * 4.5, 96.0):
                gy0 = min(prev_py0, item["py0"]) - 2.0
                gy1 = max(prev_py1, item["py1"]) + 5.0
                if _gap_has_ink(padded_gray, padded_bg, prev_px1 - 2.0, item["px0"] + 2.0, gy0, gy1):
                    should_merge = True
            if should_merge:
                prev_seg.append(item)
            else:
                segs.append([item])

        prev_line_bot = line_bounds[l_idx - 1][1] if l_idx > 0 else 0.0
        next_line_top = line_bounds[l_idx + 1][0] if l_idx + 1 < len(line_bounds) else float(ph)

        line_seg_objs: List[Dict[str, Any]] = []
        for s_idx, seg in enumerate(segs):
            px0 = min(it["px0"] for it in seg)
            px1 = max(it["px1"] for it in seg)
            py0 = min(it["py0"] for it in seg)
            py1 = max(it["py1"] for it in seg)
            pbw = max(1.0, px1 - px0)
            pbh = max(1.0, py1 - py0)

            left_limit = max(0.0, (max(it["px1"] for it in segs[s_idx - 1]) + px0) * 0.5) if s_idx > 0 else 0.0
            right_limit = (
                min(float(pw), (px1 + min(it["px0"] for it in segs[s_idx + 1])) * 0.5)
                if s_idx + 1 < len(segs)
                else float(pw)
            )

            # Axis-aligned lossless padding: compact width for normal lines, and for narrow boxes
            # (e.g. '{', '}', '],') probe just outside the box for adjacent punctuation ink (like ',')
            # and recognize narrow boxes outside long-line batches to avoid wide zero-padding distortion.
            is_narrow = (pbh / pbw >= 1.20 or pbw <= median_ph * 2.0) and pbh <= median_ph * 2.4
            top_limit = (prev_line_bot + py0) * 0.5 if l_idx > 0 else 0.0
            bot_limit = (py1 + next_line_top) * 0.5 if l_idx + 1 < len(line_bounds) else float(ph)
            if is_narrow:
                pad_x = max(18, int(math.ceil((pbh * 1.60 - pbw) * 0.5)) + 6)
                pad_top = 2
                pad_bot = 2
            else:
                pad_x = 4
                pad_top = 2
                pad_bot = 3

            cx0 = int(max(left_limit, math.floor(px0) - pad_x))
            cx1 = int(min(right_limit, math.ceil(px1) + pad_x))
            cy0 = int(max(0.0, top_limit, math.floor(py0) - pad_top))
            cy1 = int(min(float(ph), bot_limit, math.ceil(py1) + pad_bot))

            if is_narrow and cy1 > cy0:
                probe_right = int(min(right_limit, math.ceil(px1) + max(18, int(round(pbh * 0.65)))))
                if probe_right > cx1:
                    right_ink = _ink_mask(padded_gray[cy0:cy1, int(math.ceil(px1)) : probe_right], padded_bg, 28.0)
                    right_cols = np.where(np.any(right_ink, axis=0))[0]
                    if len(right_cols) > 0:
                        cx1 = int(min(right_limit, int(math.ceil(px1)) + int(right_cols[-1]) + 8))

            # If stroke ink (such as '_' in ALL_CAPS_CONST) lies just beneath py1 within bot_limit, extend cy1 cleanly.
            if not is_narrow and cx1 > cx0:
                probe_bot = int(min(float(ph), bot_limit, math.ceil(py1) + 8))
                if probe_bot > cy1:
                    below_ink = _ink_mask(padded_gray[int(math.ceil(py1)) : probe_bot, cx0:cx1], padded_bg, 28.0)
                    below_rows = np.where(np.any(below_ink, axis=1))[0]
                    if len(below_rows) > 0:
                        cy1 = int(min(float(ph), bot_limit, int(math.ceil(py1)) + int(below_rows[-1]) + 3))
            if cx1 <= cx0:
                cx0, cx1 = max(0, int(math.floor(px0))), min(pw, int(math.ceil(px1)))
            if cy1 <= cy0:
                cy0, cy1 = max(0, int(math.floor(py0))), min(ph, int(math.ceil(py1)))

            crop = padded[cy0:cy1, cx0:cx1]
            if crop.size == 0:
                continue

            crop_gray = cv2.cvtColor(crop, cv2.COLOR_BGR2GRAY)
            if float(np.median(crop_gray)) < 112.0:
                crop = 255 - crop

            dt_box = np.array([[cx0, cy0], [cx1, cy0], [cx1, cy1], [cx0, cy1]], dtype=np.float32)
            crop_idx = len(crop_list)
            crop_list.append(crop)
            dt_box_list.append(dt_box)
            obj: Dict[str, Any] = {
                "crop_idx": crop_idx,
                "is_narrow": is_narrow,
                "x0": min(it["x0"] for it in seg),
                "y0": min(it["y0"] for it in seg),
                "x1": max(it["x1"] for it in seg),
                "y1": max(it["y1"] for it in seg),
            }
            line_seg_objs.append(obj)
            seg_meta.append(obj)

        if line_seg_objs:
            segments_by_line.append(line_seg_objs)

    if not crop_list:
        return []

    engine.return_word_box = True
    normal_indices = [obj["crop_idx"] for obj in seg_meta if not obj["is_narrow"]]
    narrow_indices = [obj["crop_idx"] for obj in seg_meta if obj["is_narrow"]]

    def _run_rec_group(indices: List[int]) -> None:
        if not indices:
            return
        sub_crops = [crop_list[i] for i in indices]
        sub_dt = np.array([dt_box_list[i] for i in indices], dtype=np.float32)
        sub_rec = engine.recognize_txt(sub_crops)
        sub_wb = engine.calc_word_boxes(sub_crops, sub_dt, sub_rec)
        sub_txts = sub_rec.txts or ()
        sub_scores = sub_rec.scores or ()
        sub_aligned = len(sub_wb) == len(sub_txts)
        for local_i, global_i in enumerate(indices):
            meta = seg_meta[global_i]
            meta["text"] = sub_txts[local_i] if local_i < len(sub_txts) else ""
            meta["sc"] = float(sub_scores[local_i]) if local_i < len(sub_scores) else 0.0
            meta["word_res"] = sub_wb[local_i] if (sub_aligned and local_i < len(sub_wb)) else None

    _run_rec_group(normal_indices)
    for ni in narrow_indices:
        _run_rec_group([ni])

    complete_ink_hs: List[float] = []
    complete_box_hs: List[float] = []
    for line in segments_by_line:
        valid = [it for it in line if it["text"].strip()]
        if not valid:
            continue
        lx0 = max(0, int(math.floor(min(it["x0"] for it in valid))))
        lx1 = min(orig_w, int(math.ceil(max(it["x1"] for it in valid))))
        ly0 = max(0, int(math.floor(min(it["y0"] for it in valid))))
        ly1 = min(orig_h, int(math.ceil(max(it["y1"] for it in valid))))
        if lx1 <= lx0 or ly1 <= ly0:
            continue
        patch = _ink_mask(orig_gray[ly0:ly1, lx0:lx1], orig_bg, 32.0)
        ink_rs = np.where(np.mean(patch, axis=1) > 0.015)[0]
        if len(ink_rs) == 0:
            continue
        itop = ly0 + int(ink_rs[0])
        ibot = ly0 + int(ink_rs[-1])
        if itop > 1 and ibot < orig_h - 2:
            complete_ink_hs.append(float(ibot - itop + 1))
            complete_box_hs.append(max(it["y1"] for it in valid) - min(it["y0"] for it in valid))

    has_complete = len(complete_ink_hs) > 0
    ref_ink_h = float(np.median(complete_ink_hs)) if complete_ink_hs else 14.0
    ref_box_h = float(np.median(complete_box_hs)) if complete_box_hs else 20.0

    final_lines: List[List[Dict[str, Any]]] = []
    for line in segments_by_line:
        valid = [it for it in line if it["sc"] >= MIN_TEXT_SCORE and it["text"].strip()]
        if not valid:
            continue
        if _is_clipped_edge_line(valid, orig_gray, orig_bg, ref_ink_h, ref_box_h, has_complete):
            continue
        kept = [it for it in valid if not _is_clipped_horiz_fragment(it, valid, orig_gray, orig_bg, ref_ink_h)]
        if not kept:
            continue

        out_line_items: List[Dict[str, Any]] = []
        for it in kept:
            entries: Optional[List[Tuple[str, float, float, float, float]]] = None
            if it["word_res"]:
                entries = []
                for w_entry in it["word_res"]:
                    wt = str(w_entry[0]).strip()
                    if not wt:
                        continue
                    wx0, wy0, wx1, wy1 = _poly_to_bounds(w_entry[2], pad, scale, orig_w, orig_h)
                    entries.append((wt, wx0, wy0, wx1, wy1))
            raw_words = _extract_box_words(it["text"], it["x0"], it["y0"], it["x1"], it["y1"], entries)
            if raw_words:
                out_line_items.append({"x0": it["x0"], "words": raw_words})
        if out_line_items:
            final_lines.append(out_line_items)

    words: List[Dict[str, Any]] = []
    for line_idx, line_items in enumerate(final_lines):
        for item_idx, item in enumerate(line_items):
            for w_idx, w in enumerate(item["words"]):
                sp = True if (item_idx > 0 and w_idx == 0) else bool(w.get("sp", False))
                words.append(
                    {
                        "text": w["text"],
                        "line": line_idx,
                        "x": round(w["x0"], 2),
                        "y": round(w["y0"], 2),
                        "w": round(max(1.0, w["x1"] - w["x0"]), 2),
                        "h": round(max(1.0, w["y1"] - w["y0"]), 2),
                        "sp": sp,
                    }
                )
    return words


def recognize_png_bytes(png_bytes: bytes, ocr: Optional[RapidOCR] = None) -> List[Dict[str, Any]]:
    """Decode PNG bytes in memory and run OCR."""
    arr = np.frombuffer(png_bytes, dtype=np.uint8)
    bgr = cv2.imdecode(arr, cv2.IMREAD_COLOR)
    if bgr is None:
        raise ValueError("Unable to decode PNG image bytes.")
    return recognize_bgr(bgr, ocr=ocr)


def handle_request(payload: Dict[str, Any]) -> Dict[str, Any]:
    """Process one JSON request object and return a JSON-serializable response."""
    cmd = payload.get("cmd")
    if cmd == "ping":
        return {"ok": True, "pong": True, "engine": "rapidocr-ppocrv6"}
    if cmd == "quit":
        return {"ok": True, "quit": True}

    b64 = payload.get("png_base64")
    if not isinstance(b64, str) or not b64:
        return {"ok": False, "error": "Missing png_base64."}
    try:
        raw = base64.b64decode(b64)
        words = recognize_png_bytes(raw)
        return {"ok": True, "engine": "rapidocr-ppocrv6", "words": words}
    except Exception as exc:
        return {"ok": False, "error": str(exc)}


def main() -> int:
    get_engine()
    for raw_line in sys.stdin:
        line = raw_line.lstrip("\ufeff").strip()
        if not line:
            continue
        try:
            payload = json.loads(line)
        except Exception as exc:
            resp = {"ok": False, "error": f"Invalid JSON: {exc}"}
        else:
            if not isinstance(payload, dict):
                resp = {"ok": False, "error": "JSON request must be an object."}
            else:
                resp = handle_request(payload)
        sys.stdout.write(json.dumps(resp, ensure_ascii=False) + "\n")
        sys.stdout.flush()
        if isinstance(payload, dict) and payload.get("cmd") == "quit":
            break
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
