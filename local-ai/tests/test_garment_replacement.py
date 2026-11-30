import io
import json
from pathlib import Path
import sys
import tempfile
import threading
from types import SimpleNamespace
import unittest
from urllib.error import HTTPError
from urllib.request import Request, urlopen

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from fashn_flat_lay import MASKED_PATCH_HEADER, PATCH_HEADER, FlatLayTryOn, prepare_upstream
from garment_mask import GarmentMaskError, build_garment_edit
from server import TryOnServer


WIDTH, HEIGHT = 160, 180


def person_pose():
    points = {
        0: (80, 32), 1: (80, 50),
        2: (58, 52), 3: (42, 80), 4: (30, 111),
        5: (102, 52), 6: (118, 80), 7: (130, 111),
        8: (65, 107), 11: (95, 107),
    }
    candidate = np.full((18, 2), -1.0)
    subset = np.full((1, 18), -1)
    for joint, point in points.items():
        candidate[joint] = np.asarray(point) / (WIDTH, HEIGHT)
        subset[0, joint] = joint
    return {"bodies": {"candidate": candidate, "subset": subset}, "hands": []}


def labels_for(long_sleeve=False):
    labels = np.zeros((HEIGHT, WIDTH), dtype=np.uint8)
    labels[17:48, 68:92] = 3
    labels[52:112, 55:106] = 4
    labels[113:163, 61:101] = 4  # trousers use the same MediaPipe class
    # The contrasting sleeve color here is the semantic label, independent of RGB.
    sleeve_label = 4 if long_sleeve else 2
    labels[74:95, 38:48] = sleeve_label
    labels[74:95, 113:124] = sleeve_label
    return labels


class GarmentMaskTests(unittest.TestCase):
    def test_same_size_and_protected_pixels(self):
        labels = labels_for()
        labels[66, 70] = 1  # hair crossing the garment
        pose = person_pose()
        hand = np.full((21, 2), -1.0)
        hand[8] = np.asarray((83, 75)) / (WIDTH - 1, HEIGHT - 1)
        pose["hands"] = [hand]
        alpha = np.asarray(build_garment_edit(labels, pose, "polo").alpha)
        self.assertEqual(alpha[85, 80], 255)
        self.assertEqual(alpha[66, 70], 0)
        self.assertEqual(alpha[75, 83], 0)
        self.assertEqual(alpha[33, 80], 0)
        self.assertEqual(alpha[151, 80], 0)
        self.assertEqual(alpha[90, 4], 0)

    def test_short_to_long_expands_beyond_source(self):
        labels = labels_for()
        short = np.asarray(build_garment_edit(labels, person_pose(), "polo").alpha)
        long = np.asarray(build_garment_edit(labels, person_pose(), "crewneck").alpha)
        self.assertGreater(np.count_nonzero((short == 0) & (long == 255) & (labels == 2)), 40)

    def test_long_to_short_does_not_restore_old_sleeve(self):
        edit = build_garment_edit(labels_for(long_sleeve=True), person_pose(), "polo")
        alpha = np.asarray(edit.alpha)
        self.assertEqual(alpha[83, 42], 255)
        self.assertEqual(alpha[83, 118], 255)
        self.assertIsNotNone(edit.exposed_area)

    def test_shorter_hem_removes_the_disconnected_original_hem(self):
        labels = labels_for()
        labels[110:132, 58:103] = 4
        labels[132:142, :] = 0
        edit = build_garment_edit(labels, person_pose(), "polo")
        self.assertEqual(edit.alpha.getpixel((80, 130)), 255)
        self.assertEqual(edit.alpha.getpixel((80, 151)), 0)
        self.assertTrue(edit.exposed_area[130, 80])
        with self.assertRaises(GarmentMaskError):
            edit.check_exposed_area(labels)
        exposed_labels = labels.copy()
        exposed_labels[edit.exposed_area] = 2
        edit.check_exposed_area(exposed_labels)

    def test_missing_pose_or_clothes_reports_a_retake(self):
        with self.assertRaises(GarmentMaskError):
            build_garment_edit(labels_for(), {"bodies": {"candidate": [], "subset": []}}, "polo")
        with self.assertRaises(GarmentMaskError):
            build_garment_edit(np.zeros((HEIGHT, WIDTH), dtype=np.uint8), person_pose(), "polo")

    def test_adapter_matches_mask_to_generated_and_camera_sizes(self):
        engine = FlatLayTryOn.__new__(FlatLayTryOn)
        def person_labels(image):
            if image.getpixel((0, 0)) == (201, 25, 77):
                return labels_for(long_sleeve=True)
            return np.full((HEIGHT, WIDTH), 2, dtype=np.uint8)

        engine._person_labels = person_labels
        observed_mask = []

        def fake_pipeline(**options):
            self.assertFalse(options["segmentation_free"])
            resized = options["person_image"].resize((WIDTH, HEIGHT))
            self.assertEqual(resized.getpixel((42, 83)), (201, 25, 77))
            alpha = options["person_mask_provider"](resized, person_pose())
            self.assertEqual(alpha.getpixel((42, 83)), 255)
            observed_mask.append(alpha)
            return SimpleNamespace(images=[Image.new("RGB", (80, 90), (43, 174, 142))])

        engine._pipeline = fake_pipeline
        original = Image.new("RGB", (WIDTH * 2, HEIGHT * 2), (201, 25, 77))
        result = engine.generate(original, original, 20, 42, garment_id="polo")
        self.assertEqual(len(observed_mask), 1)
        self.assertEqual(result.size, original.size)
        self.assertEqual(result.getpixel((84, 166)), (43, 174, 142))
        self.assertEqual(result.getpixel((8, 180)), (201, 25, 77))


class InstallerTests(unittest.TestCase):
    def test_prepares_a_fresh_pinned_vendor_layout(self):
        upstream_pipeline = r'''
from fashn_human_parser import CATEGORY_TO_BODY_COVERAGE, FashnHumanParser
from .preprocessing import (AspectPreserveResize, ResizePad)
from .tryon_mmdit import TryOnModel

class TryOnPipeline:
    def __init__(self):
        self._setup_hp_model()
        self.ready = True

    def _setup_hp_model(self):
        self.hp_model = FashnHumanParser()

    @torch.inference_mode()
    def __call__(
        self,
        garment_photo_type: Literal["model", "flat-lay"] = "model",
        segmentation_free: bool = True,
    ):
        # Set seed
        # Human parsing
        self.hp_model.predict(person_image_np)
        # Resize/pad for model input
        return ca_image

    def validate(self):
        notice = "Missing" + f"\n\nPlease run:\n  python scripts/download_weights.py --weights-dir {self.weights_dir}"
        raise FileNotFoundError(notice)
'''
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            package = root / "src" / "fashn_vton"
            preprocessing = package / "preprocessing"
            preprocessing.mkdir(parents=True)
            pipeline_path = package / "pipeline.py"
            pipeline_path.write_text(upstream_pipeline, encoding="utf-8")
            preprocessing_path = preprocessing / "__init__.py"
            preprocessing_path.write_text(
                "from .agnostic import (create_garment_image)\n"
                "from .transforms import AspectPreserveResize, PadToShape, ResizePad\n",
                encoding="utf-8",
            )
            prepare_upstream(root)
            patched = pipeline_path.read_text(encoding="utf-8")
            self.assertTrue(patched.startswith(MASKED_PATCH_HEADER))
            self.assertNotIn("FashnHumanParser", patched)
            self.assertNotIn(".agnostic", preprocessing_path.read_text(encoding="utf-8"))

    def test_upgrades_the_existing_flat_lay_vendor_patch_idempotently(self):
        old_pipeline = PATCH_HEADER + '''
def prepare(
        segmentation_free: bool = True,
        garment_photo_type="flat-lay", person_image=None, person_pose=None,
):
        if garment_photo_type != "flat-lay" or not segmentation_free:
            raise ValueError("MirrorX expects a flat-lay garment and segmentation_free=True.")
        person_image_np = np.asarray(person_image)
        ca_image = person_image_np.copy()
        return ca_image
'''
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            package = root / "src" / "fashn_vton"
            preprocessing = package / "preprocessing"
            preprocessing.mkdir(parents=True)
            pipeline_path = package / "pipeline.py"
            pipeline_path.write_text(old_pipeline, encoding="utf-8")
            (preprocessing / "__init__.py").write_text(PATCH_HEADER, encoding="utf-8")
            prepare_upstream(root)
            patched = pipeline_path.read_text(encoding="utf-8")
            self.assertTrue(patched.startswith(MASKED_PATCH_HEADER))
            prepare_upstream(root)
            self.assertEqual(patched, pipeline_path.read_text(encoding="utf-8"))

        namespace = {"np": np}
        exec(patched, namespace)
        person = Image.new("RGB", (8, 5), (1, 2, 3))
        mask = Image.new("L", person.size)
        mask.putpixel((2, 3), 255)
        sampled = namespace["prepare"](
            segmentation_free=False, person_image=person,
            person_mask_provider=lambda image, pose: mask,
        )
        self.assertEqual(tuple(sampled[3, 2]), (127, 127, 127))
        self.assertEqual(tuple(sampled[2, 3]), (1, 2, 3))
        self.assertEqual(person.getpixel((2, 3)), (1, 2, 3))


class EndpointTests(unittest.TestCase):
    def test_existing_unity_request_uses_masked_route_and_reports_retake(self):
        seen = []

        def generate(person, garment, steps, seed, *, garment_id):
            seen.append((garment_id, steps, seed))
            if garment_id == "crewneck":
                raise GarmentMaskError("Please retake with both shoulders visible.")
            return person

        engine = SimpleNamespace(generate=generate)
        with tempfile.TemporaryDirectory() as directory:
            with TryOnServer(("127.0.0.1", 0), engine, Path(directory), 20, 42) as server:
                worker = threading.Thread(target=server.serve_forever)
                worker.start()
                self.addCleanup(worker.join, 5)
                base_url = f"http://127.0.0.1:{server.server_port}"
                with io.BytesIO() as buffer:
                    Image.new("RGB", (32, 24)).save(buffer, "JPEG")
                    jpeg = buffer.getvalue()

                def request(garment_id):
                    return Request(base_url + "/try-on", data=jpeg, headers={
                        "Content-Type": "image/jpeg", "X-Garment-Id": garment_id,
                    })

                try:
                    with urlopen(request("polo"), timeout=5) as response:
                        self.assertEqual(response.headers.get_content_type(), "image/png")
                        self.assertEqual(Image.open(io.BytesIO(response.read())).size, (32, 24))
                    with self.assertRaises(HTTPError) as rejected:
                        urlopen(request("crewneck"), timeout=5)
                    with rejected.exception as response:
                        self.assertEqual(response.code, 422)
                        self.assertIn("retake", json.load(response)["detail"])
                    with urlopen(base_url + "/health", timeout=5) as response:
                        self.assertEqual(json.load(response), {"ready": True, "busy": False})
                finally:
                    server.shutdown()
        self.assertEqual(seen, [("polo", 20, 42), ("crewneck", 20, 42)])


if __name__ == "__main__":
    unittest.main()
