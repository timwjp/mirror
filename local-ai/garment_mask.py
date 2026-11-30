"""Find the pixels that the local try-on model may replace."""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np
from PIL import Image, ImageDraw, ImageFilter


class GarmentMaskError(ValueError):
    """Ask the user for a new capture when the upper body is not visible."""


@dataclass(frozen=True)
class GarmentEdit:
    alpha: Image.Image
    exposed_area: np.ndarray | None

    def check_exposed_area(self, labels: np.ndarray) -> None:
        if self.exposed_area is None:
            return
        still_clothed = np.count_nonzero(self.exposed_area & (labels == 4))
        if still_clothed * 2 > np.count_nonzero(self.exposed_area):
            raise GarmentMaskError("The result still covers the expected exposed area. Retake facing the camera.")


def _point(point: np.ndarray, size: tuple[int, int]) -> np.ndarray | None:
    if len(point) >= 2 and np.all((point[:2] >= 0) & (point[:2] <= 1)):
        return point[:2] * (np.asarray(size) - 1)
    return None


def _body_points(pose: dict, size: tuple[int, int]) -> list[np.ndarray | None]:
    try:
        body = pose["bodies"]
        candidates = np.asarray(body["candidate"], dtype=float)
        subset = np.atleast_2d(np.asarray(body["subset"], dtype=float))
        if candidates.ndim != 2 or subset.shape != (1, 18):
            raise ValueError("Expected a single body.")
        return [
            _point(candidates[int(index)], size) if 0 <= index < len(candidates) else None
            for index in subset[0]
        ]
    except (IndexError, KeyError, TypeError, ValueError) as exc:
        raise GarmentMaskError("Stand alone with both shoulders and hips in view.") from exc


def _disk(draw: ImageDraw.ImageDraw, center: np.ndarray, radius: float) -> None:
    x, y = center
    draw.ellipse((x - radius, y - radius, x + radius, y + radius), fill=255)


def _capsule(draw: ImageDraw.ImageDraw, start: np.ndarray, end: np.ndarray, radius: float) -> None:
    draw.line([tuple(start), tuple(end)], fill=255, width=max(1, round(2 * radius)))
    _disk(draw, start, radius)
    _disk(draw, end, radius)


def _attached_hem(clothes: np.ndarray, chest: np.ndarray) -> np.ndarray:
    """Allow cloth below the hips only when connected to visible upper cloth."""
    region = Image.fromarray(clothes.astype(np.uint8)).copy()
    pixels = region.load()
    for y, x in np.argwhere(clothes & chest):
        if pixels[int(x), int(y)] == 1:
            ImageDraw.floodfill(region, (int(x), int(y)), 2)
    return np.asarray(region) == 2


def build_garment_edit(labels: np.ndarray, pose: dict, garment_id: str) -> GarmentEdit:
    """Return edit alpha and clear old-only regions for one visible person.

    MediaPipe groups shirts and trousers in one class. A disconnected lower
    region stays protected. If the two touch, the upper body geometry bounds
    how far into the waist the source region can extend.
    """
    if garment_id not in ("polo", "crewneck"):
        raise GarmentMaskError("Choose a supported top.")
    if labels.ndim != 2 or min(labels.shape) < 2:
        raise GarmentMaskError("The camera frame could not be segmented. Try again.")
    size = (labels.shape[1], labels.shape[0])
    joints = _body_points(pose, size)
    neck, rs, ls, rh, lh = (joints[i] for i in (1, 2, 5, 8, 11))
    if any(point is None for point in (neck, rs, ls, rh, lh)):
        raise GarmentMaskError("Stand with your neck, shoulders and hips in view.")

    shoulders = (rs + ls) / 2
    hips = (rh + lh) / 2
    down = hips - shoulders
    span = float(np.linalg.norm(ls - rs))
    length = float(np.linalg.norm(down))
    if min(span, length) < 6:
        raise GarmentMaskError("Move closer and face the camera so your upper body is visible.")
    down /= length
    side = np.array([down[1], -down[0]])
    if np.dot(ls - rs, side) < 0:
        side *= -1

    def torso(margin: float, hem: float) -> Image.Image:
        canvas = Image.new("L", size)
        top = down * (0.08 * length)
        bottom = down * (hem * length)
        edge = side * (margin * span)
        corners = (rs - edge - top, neck - top * 0.3, ls + edge - top,
                   lh + edge + bottom, rh - edge + bottom)
        ImageDraw.Draw(canvas).polygon([tuple(point) for point in corners], fill=255)
        return canvas

    long = garment_id == "crewneck"
    target = torso(0.18 if long else 0.12, 0.12 if long else 0.05)
    source_arm = Image.new("L", size)
    hand = Image.new("L", size)
    target_draw, arm_draw, hand_draw = map(ImageDraw.Draw, (target, source_arm, hand))
    for shoulder, elbow, wrist in ((rs, joints[3], joints[4]), (ls, joints[6], joints[7])):
        if elbow is None and wrist is not None:
            elbow = (shoulder + wrist) / 2
        if elbow is not None:
            _capsule(arm_draw, shoulder, elbow, span * 0.24)
            end = elbow if long else shoulder + (elbow - shoulder) * 0.57
            _capsule(target_draw, shoulder, end, span * 0.16)
            if wrist is not None:
                _capsule(arm_draw, elbow, wrist, span * 0.21)
                if long:
                    cuff = elbow + (wrist - elbow) * 0.9
                    _capsule(target_draw, elbow, cuff, span * 0.11)
                # Preserve visible skin at the wrist when no fingers are tracked.
                _disk(hand_draw, wrist, span * 0.067)

    wrists = np.asarray(hand, dtype=bool) & (labels == 2)
    hand = Image.new("L", size)
    hand_draw = ImageDraw.Draw(hand)
    hand_points = np.asarray(pose.get("hands", []), dtype=float)
    if hand_points.ndim == 2:
        hand_points = hand_points[np.newaxis, ...]
    if hand_points.ndim == 3:
        for landmarks in hand_points:
            points = [_point(point, size) for point in landmarks]
            palm = [tuple(points[i]) for i in (0, 1, 5, 9, 13, 17) if i < len(points) and points[i] is not None]
            if len(palm) >= 3:
                hand_draw.polygon(palm, fill=255)
            for i, point in enumerate(points):
                if point is None:
                    continue
                _disk(hand_draw, point, span * 0.028)
                if i > 0 and i % 4 != 1 and points[i - 1] is not None:
                    _capsule(hand_draw, points[i - 1], point, span * 0.028)

    y, x = np.ogrid[:size[1], :size[0]]
    from_hips = (x - hips[0]) * down[0] + (y - hips[1]) * down[1]
    lower = from_hips >= -0.08 * length
    hip_width = abs(np.dot(lh - rh, side)) * 0.5
    central = np.abs((x - hips[0]) * side[0] + (y - hips[1]) * side[1]) < hip_width
    clothes = labels == 4
    chest = clothes & np.asarray(torso(0.26, 0.0), dtype=bool) & ~lower
    if int(chest.sum()) < max(8, int(span * length * 0.012)):
        raise GarmentMaskError("No clear upper garment was detected. Face the camera and try again.")
    connected = _attached_hem(clothes, chest)
    # Separate shirt components can retain their full hem. A component reaching
    # far below the hips may include trousers, so limit it to the waist region.
    touches_lower_body = np.any(connected & central & (from_hips > 0.50 * length))
    source = connected.copy()
    if touches_lower_body:
        source &= np.asarray(torso(0.26, 0.24), dtype=bool)
    source |= clothes & np.asarray(source_arm, dtype=bool) & ~(lower & central)
    protected = (labels == 1) | (labels == 3) | wrists | np.asarray(hand, dtype=bool)
    protected |= clothes & lower & ~source
    core = Image.fromarray(((source | np.asarray(target, dtype=bool)) & ~protected).astype(np.uint8) * 255)
    feather = np.asarray(core.filter(ImageFilter.GaussianBlur(min(2.0, max(0.6, span * 0.008)))))
    alpha = Image.fromarray(np.where(protected, 0, np.maximum(np.asarray(core), feather)).astype(np.uint8))

    # Leave room for the new hem and cuffs to move relative to the fit estimate.
    margin = max(1, round(span * 0.10))
    target_with_margin = np.asarray(target.filter(ImageFilter.BoxBlur(margin)), dtype=bool)
    exposed = source & ~protected & ~target_with_margin
    if np.count_nonzero(exposed) < max(32, 0.04 * np.count_nonzero(source)):
        exposed = None
    return GarmentEdit(alpha, exposed)
