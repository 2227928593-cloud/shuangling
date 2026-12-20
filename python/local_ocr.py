# -*- coding: utf-8 -*-
"""Local offline RapidOCR worker communicating over stdin/stdout JSON lines."""

import base64
import json
import sys
from typing import Any, Dict, List, Optional, Tuple

import cv2
import numpy as np
from rapidocr import RapidOCR

PAD_PX = 16
MAX_WORK_SIDE = 2400

_OCR_ENGINE: Optional[RapidOCR] = None


def get_engine() -> RapidOCR:
    """Lazily construct the local RapidOCR engine with bundled ONNX models."""
    global _OCR_ENGINE
    if _OCR_ENGINE is None:
        _OCR_ENGINE = RapidOCR(
            params={
                "Global.use_cls": False,
                "Global.text_score": 0.45,
                "Global.log_level": "error",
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


def _is_ascii_word_token(txt: str) -> bool:
    return bool(txt) and all((ch.isascii() and (ch.isalnum() or ch == "_")) for ch in txt)


def _preprocess_image(bgr: np.ndarray) -> Tuple[np.ndarray, float, int]:
    """Optionally upscale small images and add a border matching edge tone."""
    orig_h, orig_w = bgr.shape[:2]
    scale = 1.0
    if orig_w < 1200 and orig_h < 900 and max(orig_w, orig_h) * 2 <= MAX_WORK_SIDE:
        scale = 2.0
        work = cv2.resize(
            bgr,
            (int(round(orig_w * scale)), int(round(orig_h * scale))),
            interpolation=cv2.INTER_CUBIC,
        )
    else:
        work = bgr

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


def _merge_adjacent_ascii_words(items: List[Dict[str, Any]], line_text: str) -> List[Dict[str, Any]]:
    """Merge single-char ASCII tokens only when contiguous (no space) in line_text."""
    if not items:
        return []

    # Build a set of character offsets (in space-stripped line_text) that follow whitespace.
    space_breaks = set()
    stripped_pos = 0
    saw_space = False
    for ch in line_text:
        if ch.isspace():
            if stripped_pos > 0:
                saw_space = True
            continue
        if saw_space:
            space_breaks.add(stripped_pos)
            saw_space = False
        stripped_pos += 1

    merged: List[Dict[str, Any]] = []
    cursor = 0
    for cur in items:
        tok = cur["text"]
        tok_no_space_len = sum(1 for c in tok if not c.isspace())
        at_space_break = cursor in space_breaks
        cursor += tok_no_space_len

        if (
            not at_space_break
            and merged
            and len(tok) == 1
            and _is_ascii_word_token(merged[-1]["text"])
            and _is_ascii_word_token(tok)
        ):
            prev = merged[-1]
            avg_h = max(4.0, (prev["h"] + cur["h"]) * 0.5)
            gap = cur["x0"] - prev["x1"]
            if -avg_h * 0.35 <= gap <= avg_h * 0.25:
                prev["text"] = prev["text"] + tok
                prev["x0"] = min(prev["x0"], cur["x0"])
                prev["y0"] = min(prev["y0"], cur["y0"])
                prev["x1"] = max(prev["x1"], cur["x1"])
                prev["y1"] = max(prev["y1"], cur["y1"])
                prev["h"] = max(1.0, prev["y1"] - prev["y0"])
                prev["cy"] = (prev["y0"] + prev["y1"]) * 0.5
                continue
        merged.append(dict(cur))
    return merged


def _split_line_fallback(text: str, x0: float, y0: float, x1: float, y1: float) -> List[Dict[str, Any]]:
    """Split a line box into word boxes proportionally when word_results is absent."""
    tokens: List[Tuple[str, float]] = []
    buf: List[str] = []
    weight = 0.0

    def flush() -> None:
        nonlocal weight
        if buf:
            tokens.append(("".join(buf), max(0.5, weight)))
            buf.clear()
            weight = 0.0

    raw_items: List[Tuple[str, float, bool]] = []
    for ch in text:
        if ch.isspace():
            flush()
            raw_items.append(("", 0.55, True))
            continue
        if _is_cjk_or_fullwidth(ch):
            flush()
            raw_items.append((ch, 1.8, False))
            continue
        buf.append(ch)
        weight += 1.0
    flush()

    if not raw_items and text:
        raw_items.append((text, max(1.0, float(len(text))), False))

    # Recompute token spans properly over text
    total_w = 0.0
    spans: List[Tuple[str, float, float]] = []
    i = 0
    while i < len(text):
        ch = text[i]
        if ch.isspace():
            total_w += 0.55
            i += 1
            continue
        if _is_cjk_or_fullwidth(ch):
            spans.append((ch, total_w, total_w + 1.8))
            total_w += 1.8
            i += 1
            continue
        j = i
        start_w = total_w
        while j < len(text) and not text[j].isspace() and not _is_cjk_or_fullwidth(text[j]):
            total_w += 1.0
            j += 1
        spans.append((text[i:j], start_w, total_w))
        i = j

    total_w = max(1.0, total_w)
    bw = max(1.0, x1 - x0)
    bh = max(1.0, y1 - y0)
    out: List[Dict[str, Any]] = []
    for tok, s0, s1 in spans:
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
            }
        )
    return out


def _group_into_lines(boxes: List[Dict[str, Any]]) -> List[List[Dict[str, Any]]]:
    """Cluster detected boxes into reading-order lines based on vertical overlap."""
    ordered = sorted(boxes, key=lambda item: (item["cy"], item["x0"]))
    lines: List[Dict[str, Any]] = []
    for item in ordered:
        placed = False
        for line in lines:
            thresh = max(6.0, 0.55 * min(line["h"], item["h"]))
            if abs(item["cy"] - line["cy"]) <= thresh:
                line["items"].append(item)
                n = len(line["items"])
                line["cy"] = sum(it["cy"] for it in line["items"]) / n
                line["h"] = sum(it["h"] for it in line["items"]) / n
                placed = True
                break
        if not placed:
            lines.append({"cy": item["cy"], "h": item["h"], "items": [item]})

    lines.sort(key=lambda ln: ln["cy"])
    return [sorted(ln["items"], key=lambda it: it["x0"]) for ln in lines]


def recognize_bgr(bgr: np.ndarray, ocr: Optional[RapidOCR] = None) -> List[Dict[str, Any]]:
    """Run offline detection + recognition and map word boxes back to original image pixels."""
    if bgr is None or bgr.size == 0:
        return []

    orig_h, orig_w = bgr.shape[:2]
    engine = ocr or get_engine()
    padded, scale, pad = _preprocess_image(bgr)

    res = engine(padded, return_word_box=True)
    if res is None or not getattr(res, "txts", None):
        return []

    boxes = res.boxes if res.boxes is not None else []
    txts = res.txts or ()
    word_results = getattr(res, "word_results", None) or ()

    line_boxes: List[Dict[str, Any]] = []
    for idx, text in enumerate(txts):
        if not text or idx >= len(boxes):
            continue
        x0, y0, x1, y1 = _poly_to_bounds(boxes[idx], pad, scale, orig_w, orig_h)
        raw_words: List[Dict[str, Any]] = []
        if idx < len(word_results) and word_results[idx]:
            for w_entry in word_results[idx]:
                w_text = str(w_entry[0]).strip()
                if not w_text:
                    continue
                wx0, wy0, wx1, wy1 = _poly_to_bounds(w_entry[2], pad, scale, orig_w, orig_h)
                raw_words.append(
                    {
                        "text": w_text,
                        "x0": wx0,
                        "y0": wy0,
                        "x1": wx1,
                        "y1": wy1,
                        "cy": (wy0 + wy1) * 0.5,
                        "h": max(1.0, wy1 - wy0),
                    }
                )
            raw_words = _merge_adjacent_ascii_words(raw_words, text)
        else:
            raw_words = _split_line_fallback(text, x0, y0, x1, y1)

        line_boxes.append(
            {
                "x0": x0,
                "y0": y0,
                "x1": x1,
                "y1": y1,
                "cy": (y0 + y1) * 0.5,
                "h": max(1.0, y1 - y0),
                "words": raw_words,
            }
        )

    grouped_lines = _group_into_lines(line_boxes)
    words: List[Dict[str, Any]] = []
    for line_idx, line_items in enumerate(grouped_lines):
        for item in line_items:
            for w in item["words"]:
                words.append(
                    {
                        "text": w["text"],
                        "line": line_idx,
                        "x": round(w["x0"], 2),
                        "y": round(w["y0"], 2),
                        "w": round(max(1.0, w["x1"] - w["x0"]), 2),
                        "h": round(max(1.0, w["y1"] - w["y0"]), 2),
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
