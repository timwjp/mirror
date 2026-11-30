"""Run pinned FASHN VTON with a MirrorX upper-garment edit mask."""

from __future__ import annotations

import argparse
from importlib import import_module
from pathlib import Path
import sys
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from PIL.Image import Image as PillowImage


UPSTREAM_REVISION = "7c0f10af3f91ad4048fe9729c470a13ef905d25a"
UPSTREAM_DIR = Path(__file__).resolve().parent / "vendor" / "fashn-vton-1.5"
PATCH_HEADER = f"# MirrorX flat-lay preparation of upstream {UPSTREAM_REVISION}\n"
MASKED_PATCH_HEADER = f"# MirrorX mask-aware flat-lay preparation of upstream {UPSTREAM_REVISION}\n"


def _replace_once(source: str, old: str, new: str) -> str:
    if source.count(old) != 1:
        raise RuntimeError(
            f"Expected source from FASHN VTON commit {UPSTREAM_REVISION}. "
            f"Could not identify this code uniquely: {old.splitlines()[0]}"
        )
    return source.replace(old, new, 1)


def prepare_upstream(source_dir: Path) -> None:
    """Prepare an installer-owned copy of the pinned upstream source tree."""
    package = source_dir / "src" / "fashn_vton"
    pipeline_path = package / "pipeline.py"
    preprocessing_path = package / "preprocessing" / "__init__.py"
    pipeline = pipeline_path.read_text(encoding="utf-8")
    preprocessing = preprocessing_path.read_text(encoding="utf-8")

    if not pipeline.startswith((PATCH_HEADER, MASKED_PATCH_HEADER)):
        pipeline = _replace_once(
            pipeline,
            "from fashn_human_parser import CATEGORY_TO_BODY_COVERAGE, FashnHumanParser\n",
            "",
        )
        imports_start = pipeline.index("from .preprocessing import (")
        imports_end = pipeline.index("from .tryon_mmdit import ", imports_start)
        pipeline = (
            pipeline[:imports_start]
            + "from .preprocessing import AspectPreserveResize, ResizePad\n"
            + pipeline[imports_end:]
        )
        pipeline = _replace_once(pipeline, "        self._setup_hp_model()\n", "")
        method_start = pipeline.index("    def _setup_hp_model(self):")
        method_end = pipeline.index("    @torch.inference_mode()", method_start)
        pipeline = pipeline[:method_start] + pipeline[method_end:]
        pipeline = _replace_once(
            pipeline,
            '        garment_photo_type: Literal["model", "flat-lay"] = "model",\n',
            '        garment_photo_type: Literal["model", "flat-lay"] = "flat-lay",\n',
        )
        pipeline = _replace_once(
            pipeline,
            "        # Set seed\n",
            '        if garment_photo_type != "flat-lay" or not segmentation_free:\n'
            '            raise ValueError("MirrorX expects a flat-lay garment and segmentation_free=True.")\n'
            "\n"
            "        # Set seed\n",
        )
        mask_start = pipeline.index("        # Human parsing\n")
        mask_end = pipeline.index("        # Resize/pad for model input\n", mask_start)
        # The original no-masking branches return the unmasked arrays.
        pipeline = (
            pipeline[:mask_start]
            + "        ca_image = person_image_np.copy()\n"
            + "        garment_image_processed = garment_image_np\n"
            + pipeline[mask_end:]
        )
        pipeline = _replace_once(
            pipeline,
            '+ f"\\n\\nPlease run:\\n  python scripts/download_weights.py --weights-dir {self.weights_dir}"',
            '+ "\\n\\nRun the MirrorX local inference setup to fetch these three model files."',
        )
        pipeline = PATCH_HEADER + pipeline

    # Setup also runs against installs that already have the original flat-lay patch.
    if pipeline.startswith(PATCH_HEADER):
        pipeline = _replace_once(
            pipeline,
            "        segmentation_free: bool = True,\n",
            "        segmentation_free: bool = True,\n"
            "        person_mask_provider=None,\n",
        )
        pipeline = _replace_once(
            pipeline,
            '        if garment_photo_type != "flat-lay" or not segmentation_free:\n'
            '            raise ValueError("MirrorX expects a flat-lay garment and segmentation_free=True.")\n',
            '        if garment_photo_type != "flat-lay" or segmentation_free != (person_mask_provider is None):\n'
            '            raise ValueError("MirrorX expects a flat-lay garment and a matching mask mode.")\n',
        )
        pipeline = _replace_once(
            pipeline,
            "        ca_image = person_image_np.copy()\n",
            "        ca_image = person_image_np.copy()\n"
            "        if person_mask_provider is not None:\n"
            "            edit_mask = np.asarray(person_mask_provider(person_image, person_pose))\n"
            "            if edit_mask.shape != ca_image.shape[:2]:\n"
            '                raise ValueError("Garment edit mask does not match the person image.")\n'
            "            ca_image[edit_mask > 0] = 127\n",
        )
        pipeline = MASKED_PATCH_HEADER + pipeline[len(PATCH_HEADER):]

    if not preprocessing.startswith(PATCH_HEADER):
        transform_import = "from .transforms import AspectPreserveResize, PadToShape, ResizePad"
        if transform_import not in preprocessing or "from .agnostic import (" not in preprocessing:
            raise RuntimeError(f"Expected preprocessing from FASHN VTON commit {UPSTREAM_REVISION}.")
        preprocessing = (
            PATCH_HEADER
            + f"{transform_import}\n"
            + '__all__ = ["AspectPreserveResize", "PadToShape", "ResizePad"]\n'
        )

    # Check the resulting code before writing either file.
    compile(pipeline, str(pipeline_path), "exec")
    compile(preprocessing, str(preprocessing_path), "exec")
    pipeline_path.write_text(pipeline, encoding="utf-8")
    preprocessing_path.write_text(preprocessing, encoding="utf-8")


def _load_pipeline_class():
    src = UPSTREAM_DIR / "src"
    package = src / "fashn_vton"
    for relative_path, header in (
        ("pipeline.py", MASKED_PATCH_HEADER),
        ("preprocessing/__init__.py", PATCH_HEADER),
    ):
        source = package / relative_path
        if not source.is_file():
            raise RuntimeError("FASHN source is missing. Run the MirrorX local inference setup.")
        with source.open(encoding="utf-8") as stream:
            if stream.readline() != header:
                raise RuntimeError("FASHN source was not prepared. Rerun the MirrorX local inference setup.")

    # The pinned copy uses the same FASHN sampling code with MirrorX's mask provider.
    sys.path.insert(0, str(src))
    try:
        module = import_module("fashn_vton")
    finally:
        sys.path.remove(str(src))
    if Path(module.__file__).resolve().parent != package.resolve():
        raise RuntimeError("A different copy of FASHN VTON is loaded in this Python process.")
    return module.TryOnPipeline


class FlatLayTryOn:
    """Keep one GPU model loaded for the local worker's serial job queue."""

    def __init__(self, weights_dir: Path):
        import torch

        if not torch.cuda.is_available():
            raise RuntimeError("CUDA GPU unavailable. Check the NVIDIA driver and CUDA PyTorch installation.")
        if not torch.cuda.is_bf16_supported(including_emulation=False):
            raise RuntimeError("The CUDA GPU does not support native BF16 inference.")
        # is_available() can pass even when installed kernels do not support the GPU.
        torch.ones(1, device="cuda", dtype=torch.bfloat16).add_(1).item()

        import onnxruntime

        onnxruntime.preload_dlls()
        self._segmenter = self._load_segmenter(weights_dir)
        pipeline_class = _load_pipeline_class()
        self._pipeline = pipeline_class(weights_dir=str(Path(weights_dir).resolve()), device="cuda:0")
        pose = self._pipeline.pose_model.pose_estimation
        for session in (pose.session_det, pose.session_pose):
            if "CUDAExecutionProvider" not in session.get_providers():
                raise RuntimeError(
                    "DWPose could not start its CUDA provider. Check the ONNX Runtime CUDA/cuDNN dependencies."
                )
            session.disable_fallback()

    @staticmethod
    def _load_segmenter(weights_dir: Path):
        import mediapipe as mp

        model_path = Path(weights_dir) / "selfie_multiclass_256x256.tflite"
        if not model_path.is_file():
            raise FileNotFoundError(f"Missing {model_path}. Rerun MirrorX local inference setup.")
        options = mp.tasks.vision.ImageSegmenterOptions(
            base_options=mp.tasks.BaseOptions(model_asset_path=str(model_path.resolve())),
            output_category_mask=True,
            output_confidence_masks=False,
        )
        return mp.tasks.vision.ImageSegmenter.create_from_options(options)

    def _person_labels(self, person: PillowImage):
        import mediapipe as mp
        import numpy as np
        from PIL import Image

        image = mp.Image(image_format=mp.ImageFormat.SRGB, data=np.array(person))
        result = self._segmenter.segment(image)
        labels = result.category_mask.numpy_view()
        # MediaPipe may expose a single-channel mask as H×W or H×W×1.
        label_image = Image.fromarray(labels.reshape(labels.shape[:2]))
        return np.asarray(label_image.resize(person.size, Image.Resampling.NEAREST))

    def generate(
        self,
        person: PillowImage,
        garment: PillowImage,
        steps: int,
        seed: int,
        *,
        garment_id: str | None = None,
    ) -> PillowImage:
        from PIL import Image
        from garment_mask import build_garment_edit

        person = person.convert("RGB")
        edit = None

        def plan_mask(resized_person, pose):
            nonlocal edit
            edit = build_garment_edit(self._person_labels(resized_person), pose, garment_id)
            return edit.alpha

        result = self._pipeline(
            person_image=person,
            garment_image=garment.convert("RGB"),
            category="tops",
            garment_photo_type="flat-lay",
            num_timesteps=steps,
            seed=seed,
            segmentation_free=garment_id is None,
            person_mask_provider=plan_mask if garment_id is not None else None,
        )
        generated = result.images[0]
        if garment_id is None:
            return generated
        if edit is None:
            raise RuntimeError("FASHN did not apply the requested garment edit mask.")
        generated = generated.convert("RGB")
        if edit.exposed_area is not None:
            edit.check_exposed_area(self._person_labels(generated.resize(edit.alpha.size, Image.Resampling.BILINEAR)))
        # The model emits an unpadded image at its own resolution. Composite into
        # the camera frame without resampling any of the preserved source pixels.
        generated = generated.resize(person.size, Image.Resampling.LANCZOS)
        alpha = edit.alpha.resize(person.size, Image.Resampling.NEAREST)
        return Image.composite(generated, person, alpha)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare-upstream", required=True, type=Path)
    prepare_upstream(parser.parse_args().prepare_upstream)
