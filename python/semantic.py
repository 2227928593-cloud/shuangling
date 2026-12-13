"""Only the pinned local model is loaded. No remote downloads or note cache."""
from functools import lru_cache
from pathlib import Path
import hashlib

ROOT = Path(__file__).resolve().parents[1] / ".venv" / "bge"


@lru_cache(maxsize=1)
def load():
    if not ROOT.is_dir():
        return None
    import onnxruntime as ort
    from tokenizers import Tokenizer
    for name, digest in (
        ("tokenizer.json", "48cea5d44424912a6fd1ea647bf4fe50b55ab8b1e5879c3275f80e339e8fae26"),
        ("model_quantized.onnx", "15b717c382bcb518ba457b93ea6850ede7f4f1cd8937454aa06972366cd19bcc"),
    ):
        if hashlib.sha256((ROOT / name).read_bytes()).hexdigest() != digest:
            return None
    tokenizer = Tokenizer.from_file(str(ROOT / "tokenizer.json"))
    tokenizer.enable_truncation(max_length=384)
    tokenizer.enable_padding()
    options = ort.SessionOptions()
    options.intra_op_num_threads = 2
    session = ort.InferenceSession(str(ROOT / "model_quantized.onnx"), options, providers=["CPUExecutionProvider"])
    return tokenizer, session


def rank(goal, notes):
    if not goal.strip() or not notes or not load():
        return None
    import numpy as np
    tokenizer, session = load()
    batch = tokenizer.encode_batch([goal, *notes])
    inputs = {name: np.array([getattr(item, field) for item in batch], dtype=np.int64)
              for name, field in [("input_ids", "ids"), ("attention_mask", "attention_mask"), ("token_type_ids", "type_ids")]}
    vectors = session.run(None, inputs)[0][:, 0]
    vectors /= np.maximum(np.linalg.norm(vectors, axis=1, keepdims=True), 1e-9)
    return (vectors[1:] @ vectors[0]).tolist()
