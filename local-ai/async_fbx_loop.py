"""Latest-frame removal worker and a non-blocking optical-flow display loop."""

from collections import deque
from dataclasses import dataclass
from threading import Condition, Thread
from time import perf_counter

import cv2
import numpy as np


@dataclass(frozen=True)
class Capture:
    capture_id: int
    seconds: float
    rgb: np.ndarray
    pose: dict


@dataclass(frozen=True)
class RemovalKeyframe:
    capture: Capture
    body_rgb: np.ndarray
    old_mask: np.ndarray
    protected_mask: np.ndarray


class LatestKeyframes:
    """The capture arrays are immutable. At most one pending frame is retained."""

    def __init__(self, generate):
        self._generate = generate
        self._ready = Condition()
        self._pending = None
        self._latest = None
        self._closed = False
        self._last_id = 0
        self.replaced_pending = 0
        self.generations = deque(maxlen=128)
        self.last_error = None
        self._thread = Thread(target=self._work, daemon=True)
        self._thread.start()

    def submit(self, capture):
        if (capture.capture_id <= 0 or capture.pose.get("capture_id") != capture.capture_id or
                capture.pose.get("tracked") is not True):
            return False
        with self._ready:
            if self._closed or capture.capture_id <= self._last_id:
                return False
            self._last_id = capture.capture_id
            if self._pending is not None:
                self.replaced_pending += 1
            self._pending = capture
            self._ready.notify()
            return True

    def latest(self):
        with self._ready:
            return self._latest

    def close(self):
        with self._ready:
            self._closed = True
            self._pending = None
            self._ready.notify()
        self._thread.join()

    def _work(self):
        while True:
            with self._ready:
                self._ready.wait_for(lambda: self._pending is not None or self._closed)
                if self._closed:
                    return
                capture = self._pending
                self._pending = None
            started = perf_counter()
            try:
                body, mask, protected = self._generate(capture)
                if (body.shape != capture.rgb.shape or mask.shape != capture.rgb.shape[:2] or
                        protected.shape != mask.shape or not mask.any()):
                    raise ValueError("Invalid removal keyframe.")
            except Exception as error:
                with self._ready:
                    self.last_error = str(error)
                continue
            with self._ready:
                self._latest = RemovalKeyframe(capture, body, mask.astype(bool, copy=False),
                                               protected.astype(bool, copy=False))
                self.last_error = None
                self.generations.append((capture.capture_id, (perf_counter() - started) * 1000))


class AsyncFbxDisplay:
    """Computes background layers for the current capture. FBX is rendered separately."""

    def __init__(self, max_age_seconds=0.75, fade_frames=6):
        self.max_age_seconds = max_age_seconds
        self.fade_frames = max(1, fade_frames)
        self._flow = cv2.DISOpticalFlow_create(cv2.DISOPTICAL_FLOW_PRESET_ULTRAFAST)
        self._previous = None
        self._active = None
        self._fade = 0
        self._grid_size = None
        self._grid = None

    def layers(self, current, newest, protected):
        if current.pose.get("capture_id") != current.capture_id or current.pose.get("tracked") is not True:
            return None
        if self._valid(current, newest) and (self._active is None or
                                            newest.capture.capture_id > self._active.capture.capture_id):
            self._previous = self._active
            self._active = newest
            self._fade = 0
        if not self._valid(current, self._active):
            return None

        body, mask, parsed_protection = self._warp(current, self._active)
        if not mask.any():
            return None
        self._fade += 1
        if self._fade <= self.fade_frames and self._valid(current, self._previous):
            old_body, old_mask, old_protection = self._warp(current, self._previous)
            shared = mask & old_mask & ~old_protection
            weight = self._fade / self.fade_frames
            body[shared] = np.rint(body[shared] * weight + old_body[shared] * (1.0 - weight)).astype(np.uint8)
        if self._fade >= self.fade_frames:
            self._previous = None
        # Optical flow carries parsed face, hands and adjacent clothing forward.
        # Current-frame depth and joints also protect an arm moving across the torso.
        keep = parsed_protection | protected
        return body, mask & ~keep, keep

    def _valid(self, current, keyframe):
        if keyframe is None:
            return False
        reference = keyframe.capture
        age = current.seconds - reference.seconds
        return (0 <= age <= self.max_age_seconds and reference.capture_id <= current.capture_id and
                reference.pose.get("body_id") == current.pose.get("body_id") and
                reference.rgb.shape == current.rgb.shape)

    def _warp(self, current, keyframe):
        if current.capture_id == keyframe.capture.capture_id:
            return keyframe.body_rgb.copy(), keyframe.old_mask, keyframe.protected_mask

        height, width = current.rgb.shape[:2]
        flow_width = min(width, 384)
        flow_height = max(12, round(height * flow_width / width))
        size = (flow_width, flow_height)
        now = cv2.resize(cv2.cvtColor(current.rgb, cv2.COLOR_RGB2GRAY), size, interpolation=cv2.INTER_AREA)
        then = cv2.resize(cv2.cvtColor(keyframe.capture.rgb, cv2.COLOR_RGB2GRAY), size,
                          interpolation=cv2.INTER_AREA)
        backwards = self._flow.calc(now, then, None)
        flow = cv2.resize(backwards, (width, height), interpolation=cv2.INTER_LINEAR)
        if self._grid_size != (width, height):
            self._grid_size = (width, height)
            self._grid = np.meshgrid(np.arange(width, dtype=np.float32), np.arange(height, dtype=np.float32))
        grid_x, grid_y = self._grid
        x = grid_x + flow[:, :, 0] * (width / flow_width)
        y = grid_y + flow[:, :, 1] * (height / flow_height)
        body = cv2.remap(keyframe.body_rgb, x, y, cv2.INTER_LINEAR)
        def warp_mask(mask):
            return cv2.remap(mask.astype(np.uint8), x, y, cv2.INTER_NEAREST).astype(bool)

        return body, warp_mask(keyframe.old_mask), warp_mask(keyframe.protected_mask)


def compose_replay(current, layers, fbx_rgb, fbx_coverage):
    """Reference composite for replay. Unity uses the existing GPU compositor."""
    if layers is None:
        return current.rgb.copy()
    body, removed, protected = layers
    output = current.rgb.copy()
    output[removed] = body[removed]
    new_visible = fbx_coverage & ~protected
    output[new_visible] = fbx_rgb[new_visible]
    return output
