"""MirrorX single-photo try-on endpoint for the Unity client."""
from __future__ import annotations

import argparse
import io
import json
import os
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from PIL import Image, ImageOps, UnidentifiedImageError

from garment_mask import GarmentMaskError


LOCAL_DIR = Path(__file__).resolve().parent
DEFAULT_REFERENCES = (
    LOCAL_DIR.parent / "unity" / "MirrorX_MVP" / "Assets"
    / "Resources" / "LocalWardrobe"
)
GARMENTS = {"polo": "PoloCard.png", "crewneck": "CrewneckCard.png"}
MAX_UPLOAD_BYTES = 8 * 1024 * 1024
MAX_PIXELS = 4096 * 4096
Image.MAX_IMAGE_PIXELS = MAX_PIXELS


class RequestError(Exception):
    def __init__(self, status: int, detail: str):
        super().__init__(detail)
        self.status = status


def decode_jpeg(payload: bytes) -> Image.Image:
    try:
        with Image.open(io.BytesIO(payload), formats=["JPEG"]) as source:
            if source.width * source.height > MAX_PIXELS:
                raise RequestError(413, "Camera image resolution exceeds the limit.")
            return ImageOps.exif_transpose(source).convert("RGB")
    except (UnidentifiedImageError, Image.DecompressionBombError, OSError) as exc:
        raise RequestError(400, "Camera image could not be decoded as a JPEG.") from exc


def load_garment(garment_id: str, garment_dir: Path) -> Image.Image:
    for extension in (".png", ".jpg", ".jpeg"):
        path = garment_dir / (garment_id + extension)
        if path.is_file():
            break
    else:
        path = DEFAULT_REFERENCES / GARMENTS[garment_id]

    try:
        with Image.open(path, formats=["PNG", "JPEG"]) as source:
            if source.width * source.height > MAX_PIXELS:
                raise RequestError(422, "Garment reference resolution exceeds the limit.")
            garment = ImageOps.exif_transpose(source).convert("RGBA")
    except (OSError, Image.DecompressionBombError) as exc:
        raise RequestError(422, "Garment reference could not be opened.") from exc

    # The wardrobe renders have transparent backgrounds. Use neutral RGB rather
    # than exposing hidden, often black, pixels by dropping the alpha channel.
    background = Image.new("RGBA", garment.size, (235, 235, 235, 255))
    background.alpha_composite(garment)
    return background.convert("RGB")


class TryOnServer(ThreadingHTTPServer):
    def __init__(self, address, engine, garment_dir: Path, steps: int, seed: int):
        super().__init__(address, TryOnHandler)
        self.engine = engine
        self.garment_dir = garment_dir
        self.steps = steps
        self.seed = seed
        self.inference_lock = threading.Lock()


class TryOnHandler(BaseHTTPRequestHandler):
    def setup(self):
        self.request.settimeout(15)
        super().setup()

    def _write(self, status: int, media_type: str, body: bytes):
        try:
            self.send_response(status)
            self.send_header("Content-Type", media_type)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError, TimeoutError):
            pass  # Unity can close a pending request when its scene closes.

    def _json(self, status: int, **values):
        self._write(status, "application/json", json.dumps(values).encode("utf-8"))

    def do_GET(self):
        if self.path != "/health":
            self._json(404, detail="Unknown route.")
            return
        self._json(200, ready=True, busy=self.server.inference_lock.locked())

    def do_POST(self):
        if self.path != "/try-on":
            self._json(404, detail="Unknown route.")
            return
        # Accept requests from the native Unity client only. A browser page
        # cannot post an image cross-origin into the loopback GPU service.
        if self.headers.get("Origin"):
            self._json(403, detail="Browser origins are not accepted.")
            return
        if not self.server.inference_lock.acquire(blocking=False):
            self._json(409, detail="The local GPU is still processing another photo.")
            return
        try:
            self._try_on()
        except RequestError as exc:
            self._json(exc.status, detail=str(exc))
        except GarmentMaskError as exc:
            self._json(422, detail=str(exc))
        except TimeoutError:
            self._json(408, detail="The camera image was not received in time.")
        except Exception as exc:
            print(f"Try-on failed: {type(exc).__name__}: {exc}", flush=True)
            self._json(500, detail="Local inference failed. Check the Python window for details.")
        finally:
            self.server.inference_lock.release()

    def _try_on(self):
        if self.headers.get_content_type() != "image/jpeg":
            raise RequestError(415, "Send a JPEG camera image.")
        garment_id = self.headers.get("X-Garment-Id", "")
        if garment_id not in GARMENTS:
            raise RequestError(400, "Choose a supported garment.")
        try:
            size = int(self.headers.get("Content-Length", ""))
        except ValueError as exc:
            raise RequestError(411, "A valid Content-Length is required.") from exc
        if size <= 0:
            raise RequestError(400, "The camera image is empty.")
        if size > MAX_UPLOAD_BYTES:
            raise RequestError(413, "The camera image exceeds 8 MiB.")
        payload = self.rfile.read(size)
        if len(payload) != size:
            raise RequestError(400, "The camera image upload was incomplete.")

        start = time.perf_counter()
        person = decode_jpeg(payload)
        garment = load_garment(garment_id, self.server.garment_dir)
        result = self.server.engine.generate(
            person, garment, self.server.steps, self.server.seed, garment_id=garment_id,
        )
        with io.BytesIO() as buffer:
            result.save(buffer, "PNG")
            self._write(200, "image/png", buffer.getvalue())
        print(f"{garment_id}: {time.perf_counter() - start:.2f} s", flush=True)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--weights-dir", type=Path, default=LOCAL_DIR / "weights")
    parser.add_argument("--garment-dir", type=Path, default=LOCAL_DIR / "garments")
    parser.add_argument("--steps", type=int, choices=(20, 30, 50), default=20)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    # Model downloads are handled by the setup script before offline inference.
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    from fashn_flat_lay import FlatLayTryOn

    print("Loading MirrorX FASHN VTON on CUDA…", flush=True)
    engine = FlatLayTryOn(args.weights_dir)
    with TryOnServer(("127.0.0.1", 8765), engine, args.garment_dir, args.steps, args.seed) as server:
        print("MirrorX local AI ready at http://127.0.0.1:8765", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            print("MirrorX local AI stopped.", flush=True)


if __name__ == "__main__":
    main()
