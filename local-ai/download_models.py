"""Fetch the pinned try-on, pose, and clothing segmentation models."""
from __future__ import annotations

import argparse
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory

from huggingface_hub import hf_hub_download

LOCAL_DIR = Path(__file__).resolve().parent
FASHN_REVISION = "0a14430cd7336bad63b6cfa45ae25f894759b60d"
DWPOSE_REVISION = "5b3fae5b7f8e4338f78dedcbd425be72707fdf17"
SELFIE_MULTICLASS_NAME = "selfie_multiclass_256x256.tflite"
# Google's Image Segmenter documentation links to this mirror of its /1/ artifact.
SELFIE_MULTICLASS_REPO = "litert-community/MediaPipe-ImageSegmenter-Selfie-Multiclass"
SELFIE_MULTICLASS_REVISION = "c7b7e9e0f1e73c10a12114379077b5257e60c25c"
SELFIE_MULTICLASS_SIZE = 16_371_837
SELFIE_MULTICLASS_SHA256 = "c6748b1253a99067ef71f7e26ca71096cd449baefa8f101900ea23016507e0e0"


def _valid_clothing_segmenter(path: Path) -> bool:
    return (
        path.is_file()
        and path.stat().st_size == SELFIE_MULTICLASS_SIZE
        and sha256(path.read_bytes()).hexdigest() == SELFIE_MULTICLASS_SHA256
    )


def download_clothing_segmenter(weights_dir: Path) -> None:
    path = weights_dir / SELFIE_MULTICLASS_NAME
    if _valid_clothing_segmenter(path):
        return

    print(f"Downloading Google MediaPipe {SELFIE_MULTICLASS_NAME}...", flush=True)
    weights_dir.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=weights_dir) as directory:
        downloaded_model = Path(hf_hub_download(
            SELFIE_MULTICLASS_REPO, SELFIE_MULTICLASS_NAME,
            revision=SELFIE_MULTICLASS_REVISION, local_dir=directory,
        ))
        if not _valid_clothing_segmenter(downloaded_model):
            raise RuntimeError(f"Downloaded {SELFIE_MULTICLASS_NAME} does not match the pinned model.")
        downloaded_model.replace(path)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--weights-dir", type=Path, default=LOCAL_DIR / "weights")
    args = parser.parse_args()

    hf_hub_download(
        "fashn-ai/fashn-vton-1.5", "model.safetensors",
        revision=FASHN_REVISION, local_dir=args.weights_dir,
    )
    for filename in ("yolox_l.onnx", "dw-ll_ucoco_384.onnx"):
        hf_hub_download(
            "fashn-ai/DWPose", filename,
            revision=DWPOSE_REVISION, local_dir=args.weights_dir / "dwpose",
        )
    download_clothing_segmenter(args.weights_dir)


if __name__ == "__main__":
    main()
