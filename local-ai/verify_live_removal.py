"""Prepare and check a two-capture, local FBX removal verification."""

import argparse
import json
import os
from pathlib import Path

import cv2
import numpy as np
from PIL import Image

from upper_body_regions import LABEL_IDS, load_human_parser, parse_upper_body


TORSO = ("neck", "left_shoulder", "right_shoulder", "spine_navel", "left_hip", "right_hip")
ARMS = ("left_elbow", "right_elbow", "left_wrist", "right_wrist")


def image(path):
    with Image.open(path) as frame:
        return np.asarray(frame.convert("RGB"))


def save_mask(path, mask):
    Image.fromarray(mask.astype(np.uint8) * 255).save(path)


def joints(pose, names):
    result = []
    for name in names:
        joint = pose.get(name + "_2d")
        if not joint or not joint.get("valid"):
            raise ValueError(f"Capture is missing {name}. Retake with the upper body in view.")
        result.append((joint["x"], joint["y"]))
    return np.asarray(result, np.float32)


def align_body(base, labels, matrix, base_points, outer_points, support):
    """Warp the reference person with local elbow, wrist, neck and hip offsets."""
    height, width = labels.shape
    inverse = cv2.invertAffineTransform(matrix).astype(np.float32)
    offsets = base_points - cv2.transform(outer_points[None], inverse)[0]

    def kernel(distance):
        t = np.maximum(1 - distance / support, 0)
        return t**4 * (5 - 4 * t)

    distances = np.linalg.norm(outer_points[:, None] - outer_points[None], axis=2)
    weights = np.linalg.solve(kernel(distances) + 0.025 * np.eye(len(offsets)), offsets)
    ys, xs = np.ogrid[:height, :width]
    map_x = (xs * inverse[0, 0] + ys * inverse[0, 1] + inverse[0, 2]).astype(np.float32)
    map_y = (xs * inverse[1, 0] + ys * inverse[1, 1] + inverse[1, 2]).astype(np.float32)
    for (x, y), (dx, dy) in zip(outer_points, weights):
        influence = kernel(np.hypot(xs - x, ys - y))
        map_x += influence * dx
        map_y += influence * dy

    colors = cv2.remap(base, map_x, map_y, cv2.INTER_LINEAR)
    classes = cv2.remap(labels.astype(np.uint8), map_x, map_y, cv2.INTER_NEAREST)
    residual = offsets - kernel(distances) @ weights
    local_error = np.linalg.norm(residual @ matrix[:, :2].T, axis=1)
    return colors, classes, local_error


def match_visible_edges(proxy, outer, outer_labels, warped_labels, work_mask, labels,
                        torso, arms, shoulder_width):
    """Continue visible neck, hand and trouser colors across nearby edit seams."""
    height, width = outer_labels.shape
    ys, xs = np.ogrid[:height, :width]
    matched = 0

    def blend_from_visible(visible, candidates, reach):
        nonlocal matched
        if not visible.any():
            return
        distance, nearest = cv2.distanceTransformWithLabels(
            (~visible).astype(np.uint8), cv2.DIST_L2, 5, labelType=cv2.DIST_LABEL_PIXEL,
        )
        candidates = candidates & work_mask & (distance < reach)
        if not candidates.any():
            return
        colors = np.empty((int(nearest.max()) + 1, 3), dtype=np.uint8)
        colors[nearest[visible]] = outer[visible]
        weight = np.square(1.0 - distance[candidates, None] / reach)
        pixels = proxy[candidates]
        source = colors[nearest[candidates]]
        proxy[candidates] = np.rint(pixels * (1.0 - weight) + source * weight).astype(np.uint8)
        matched += int(candidates.sum())

    pants = labels["pants"]
    sleeves = warped_labels == LABEL_IDS["top"]
    hip_min, hip_max = np.sort(torso[-2:, 0])
    near_waist = ((xs > hip_min) & (xs < hip_max) &
                 (np.abs(ys - torso[-2:, 1].mean()) < shoulder_width * 0.33))
    blend_from_visible(outer_labels == pants, (warped_labels == pants) | (near_waist & ~sleeves),
                       shoulder_width * 0.11)
    neck_x, neck_y = torso[0]
    near_neck = ((np.abs(xs - neck_x) < shoulder_width * 0.16) &
                 (ys > neck_y - shoulder_width * 0.15) & (ys < neck_y + shoulder_width * 0.08))
    exposed_neck = np.isin(outer_labels, [labels["face"], labels["torso"]])
    blend_from_visible(exposed_neck & near_neck, near_neck & ~sleeves, shoulder_width * 0.075)
    # A small strip of photographed skin can bridge the real wrist to the
    # reference cuff. The current fingers stay protected by their source mask.
    skin = np.isin(outer_labels, [labels["arms"], labels["hands"]])
    radius = max(7.0, shoulder_width * 0.19)
    for x, y in arms[2:]:
        around_wrist = (xs - x) ** 2 + (ys - y) ** 2 < radius**2
        blend_from_visible(skin & around_wrist, around_wrist & ~sleeves, radius * 0.72)
    return matched


def bridge_wrist_seams(proxy, outer, outer_labels, warped_labels, work_mask, labels, wrists, shoulder_width):
    """Join nearby photographed forearm and hand pixels within the replacement mask."""
    height, width = work_mask.shape
    radius = max(12, round(shoulder_width * 0.34))
    maximum_gap = max(4, shoulder_width * 0.11)
    skin_labels = (labels["arms"], labels["hands"])
    joined = 0

    def distance_and_neighbors(mask, image):
        distance, nearest = cv2.distanceTransformWithLabels(
            (~mask).astype(np.uint8), cv2.DIST_L2, 5, labelType=cv2.DIST_LABEL_PIXEL,
        )
        colors = np.zeros((int(nearest.max()) + 1, 3), dtype=np.uint8)
        colors[nearest[mask]] = image[mask]
        return distance, colors[nearest]

    for x, y in np.rint(wrists).astype(int):
        region = np.s_[max(0, y - radius):min(height, y + radius + 1),
                       max(0, x - radius):min(width, x + radius + 1)]
        visible = np.isin(outer_labels[region], skin_labels) & ~work_mask[region]
        aligned = np.isin(warped_labels[region], skin_labels) & work_mask[region]
        if not visible.any() or not aligned.any():
            continue
        patch = proxy[region]
        old_distance, old_color = distance_and_neighbors(visible, outer[region])
        new_distance, new_color = distance_and_neighbors(aligned, patch)
        combined = old_distance + new_distance
        gap = work_mask[region] & ~aligned & (combined <= maximum_gap)
        ratio = new_distance[gap, None] / combined[gap, None]
        patch[gap] = np.rint(new_color[gap] * (1.0 - ratio) + old_color[gap] * ratio).astype(np.uint8)
        joined += int(gap.sum())
    return joined


def prepare(directory):
    base, outer = (image(directory / f"{name}.png") for name in ("base", "outer"))
    base_pose, outer_pose = (
        json.loads((directory / f"{name}.json").read_text(encoding="utf-8-sig"))
        for name in ("base", "outer")
    )
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    parser = load_human_parser(Path(__file__).resolve().parent / "weights" / "human-parser")
    proxy, work_mask, protected, metrics = build_removal_keyframe(base, outer, base_pose, outer_pose, parser)
    Image.fromarray(proxy).save(directory / "body-proxy.png")
    save_mask(directory / "old-mask.png", work_mask)
    save_mask(directory / "protected-mask.png", protected)
    write_report(directory, metrics)


def build_removal_keyframe(base, outer, base_pose, outer_pose, parser, base_labels=None):
    if base.shape != outer.shape:
        raise ValueError("Reference and outer garment must have the same capture dimensions.")
    height, width, _ = base.shape
    base_torso = joints(base_pose, TORSO)
    outer_torso = joints(outer_pose, TORSO)
    shoulder_width = float(np.linalg.norm(outer_torso[1] - outer_torso[2]))
    if not np.isfinite(shoulder_width) or shoulder_width < 12:
        raise ValueError("The shoulders are not separated enough to register the reference.")
    matrix, _ = cv2.estimateAffinePartial2D(base_torso, outer_torso, method=cv2.LMEDS)
    if matrix is None:
        raise ValueError("The torso could not be aligned. Use the same stance for both captures.")
    torso_error = np.linalg.norm(cv2.transform(base_torso[None], matrix)[0] - outer_torso, axis=1)
    base_arms, outer_arms = joints(base_pose, ARMS), joints(outer_pose, ARMS)
    arm_error = np.linalg.norm(cv2.transform(base_arms[None], matrix)[0] - outer_arms, axis=1)
    if torso_error.max() > height * 0.035 or arm_error.max() > height * 0.052:
        raise ValueError(
            f"Different poses: torso error {torso_error.max():.1f}px, arm error "
            f"{arm_error.max():.1f}px. Retake the outer frame in the reference pose."
        )

    if base_labels is None:
        base_labels = parse_upper_body(parser, base)
    outer_labels = parse_upper_body(parser, outer)
    body_mask = base_labels != LABEL_IDS["background"]
    original = outer_labels == LABEL_IDS["top"]
    protected = ~np.isin(outer_labels, list(LABEL_IDS.values()))
    if np.count_nonzero(original) < height * width * 0.003:
        raise ValueError("The parser did not identify a usable upper garment.")

    # Reuse actual room pixels from either frame before filling areas hidden in both.
    boundary_kernel = np.ones((5, 5), np.uint8)
    base_background = cv2.erode((~body_mask).astype(np.uint8), boundary_kernel).astype(bool)
    outer_background = cv2.erode((outer_labels == LABEL_IDS["background"]).astype(np.uint8),
                                 boundary_kernel).astype(bool)
    unknown_background = ~(base_background | outer_background)
    known_background = np.where(outer_background[:, :, None], outer, base)
    background = cv2.inpaint(known_background, unknown_background.astype(np.uint8), 3, cv2.INPAINT_TELEA)

    body_rgb, warped_labels, local_error = align_body(
        base, base_labels, matrix, np.vstack((base_torso, base_arms)),
        np.vstack((outer_torso, outer_arms)), shoulder_width * 0.72,
    )
    labels = parser.config.label2id
    aligned_body = warped_labels != LABEL_IDS["background"]
    # The current frame supplies identity and hands. A visible reference chin
    # or hand can otherwise appear a second time inside the coat mask.
    identity = np.isin(warped_labels, [labels[k] for k in ("face", "hair", "glasses")])
    near_wrist = np.zeros((height, width), np.uint8)
    wrist_radius = max(4, round(shoulder_width * 0.14))
    for wrist in outer_arms[2:]:
        cv2.circle(near_wrist, tuple(np.rint(wrist).astype(int)), wrist_radius, 1, -1)
    identity |= (warped_labels == labels["hands"]) & (near_wrist == 0)
    aligned_body &= ~identity
    alpha = cv2.GaussianBlur(aligned_body.astype(np.float32), (5, 5), 0.8)[:, :, None]
    proxy = np.rint(alpha * body_rgb + (1 - alpha) * background).astype(np.uint8)
    proxy_lab = cv2.cvtColor(proxy, cv2.COLOR_RGB2LAB).astype(np.float32)
    outer_lab = cv2.cvtColor(outer, cv2.COLOR_RGB2LAB).astype(np.float32)
    visible_difference = np.linalg.norm(proxy_lab - outer_lab, axis=2) >= 20
    if (visible_difference & original).sum() < original.sum() * 0.08:
        raise ValueError("The two captures show too little clothing difference for this comparison.")

    expanded = cv2.dilate(original.astype(np.uint8), boundary_kernel).astype(bool)
    edge = expanded & visible_difference & (outer_labels == LABEL_IDS["background"])
    work_mask = (original | edge) & ~protected
    matched_seam_pixels = match_visible_edges(
        proxy, outer, outer_labels, warped_labels, work_mask, labels,
        outer_torso, outer_arms, shoulder_width,
    )
    wrist_seam_pixels = bridge_wrist_seams(
        proxy, outer, outer_labels, warped_labels, work_mask, labels, outer_arms[2:], shoulder_width,
    )
    # Allow a narrow transition only beyond the identified old garment.
    edge_weight = cv2.GaussianBlur(original.astype(np.float32), (5, 5), 1.0)[edge, None]
    proxy[edge] = np.rint(edge_weight * proxy[edge] + (1 - edge_weight) * outer[edge]).astype(np.uint8)
    metrics = {
        "resolution": [width, height],
        "overlay_scale": round(float(np.hypot(matrix[0, 0], matrix[0, 1])), 3),
        "torso_max_registration_error_px": round(float(torso_error.max()), 2),
        "arms_max_registration_error_px": round(float(arm_error.max()), 2),
        "local_torso_anchor_error_px": round(float(local_error[:len(TORSO)].max()), 2),
        "local_arm_anchor_error_px": round(float(local_error[len(TORSO):].max()), 2),
        "parser_garment_px": int(original.sum()),
        "old_garment_mask_px": int(work_mask.sum()),
        "visible_edge_matched_px": matched_seam_pixels,
        "wrist_seam_px": wrist_seam_pixels,
        "work_region_needing_background_fill_px": int((work_mask & ~aligned_body & unknown_background).sum()),
    }
    return proxy, work_mask, protected, metrics


def verify(directory):
    source = image(directory / "outer.png")
    result = image(directory / "removed.png")
    proxy = image(directory / "body-proxy.png")
    mask = image(directory / "old-mask.png")[:, :, 0] >= 128
    protected = image(directory / "protected-mask.png")[:, :, 0] >= 128
    editable = mask & ~protected
    changed = (result != source).any(axis=2)
    wrong_proxy = (result != proxy).any(axis=2) & editable
    report = json.loads((directory / "metrics.json").read_text(encoding="utf-8"))
    report.update({
        "edited_px": int(changed.sum()),
        "outside_mask_changed_px": int((changed & ~editable).sum()),
        "protected_changed_px": int((changed & protected).sum()),
        "mask_pixels_different_from_proxy": int(wrong_proxy.sum()),
    })
    write_report(directory, report)
    if not changed.any() or (changed & ~editable).any() or wrong_proxy.any():
        raise ValueError("Composite did not replace exactly the permitted region.")


def write_report(directory, report):
    text = json.dumps(report, indent=2) + "\n"
    (directory / "metrics.json").write_text(text, encoding="utf-8")
    print(text, end="")


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("stage", choices=("prepare", "verify"))
    cli.add_argument("directory", type=Path)
    args = cli.parse_args()
    (prepare if args.stage == "prepare" else verify)(args.directory)
