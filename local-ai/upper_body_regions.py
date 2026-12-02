"""Compute the shirt replacement workspace in the camera image."""

import cv2
import numpy as np


class GarmentRegionError(ValueError):
    """The photo does not show enough of a single upper body."""


# The two catalog samples are a short-sleeve polo and a long-sleeve crewneck.
STYLES = {"polo": (0.55, 0.94, 1.08), "crewneck": (1.0, 1.03, 1.14)}
# Match the parser's class IDs. Other class IDs are protected in the workspace.
LABEL_IDS = {"background": 0, "top": 3, "arms": 12, "torso": 16}


def load_human_parser(weights_dir):
    from transformers import SegformerForSemanticSegmentation

    return SegformerForSemanticSegmentation.from_pretrained(
        weights_dir, local_files_only=True, use_safetensors=True,
    ).to("cuda:0").eval()


def parse_upper_body(parser, rgb):
    import torch
    from torch.nn.functional import interpolate

    resized = cv2.resize(rgb, (384, 576), interpolation=cv2.INTER_AREA)
    mean = np.array((0.485, 0.456, 0.406), dtype=np.float32)
    std = np.array((0.229, 0.224, 0.225), dtype=np.float32)
    normalized = (resized.astype(np.float32) / 255.0 - mean) / std
    device = next(parser.parameters()).device
    pixels = torch.from_numpy(normalized).permute(2, 0, 1).unsqueeze(0).to(device)
    with torch.inference_mode():
        logits = parser(pixel_values=pixels).logits
        return interpolate(logits, size=rgb.shape[:2], mode="bilinear",
                           align_corners=False).argmax(dim=1)[0].cpu().numpy()


def replacement_regions(labels, pose, garment_id, label_ids):
    """Return separate source, target and editable masks at native image size."""
    height, width = labels.shape
    original = labels == label_ids["top"]
    if np.count_nonzero(original) < width * height * 0.003:
        raise GarmentRegionError("原衣识别不完整。请正对镜头，让双肩、手腕和腰部入镜。")

    bodies = pose["bodies"]
    if not len(bodies["subset"]):
        raise GarmentRegionError("没有识别到上半身。请正对镜头后重拍。")
    indices = bodies["subset"][0]
    candidate = bodies["candidate"]

    def point(index):
        slot = int(indices[index])
        if slot < 0 or slot >= len(candidate):
            return None
        xy = candidate[slot, :2]
        if not np.all(np.isfinite(xy) & (xy >= 0) & (xy <= 1)):
            return None
        return xy * (width, height)

    right, left = point(2), point(5)
    right_hip, left_hip = point(8), point(11)
    if any(p is None for p in (right, left, right_hip, left_hip)):
        raise GarmentRegionError("请让双肩和腰部同时入镜，再拍一次。")

    center = (right + left) / 2
    shoulder_width = float(np.linalg.norm(right - left))
    down = (right_hip + left_hip) / 2 - center
    if shoulder_width < 0.035 * width or np.linalg.norm(down) < 0.4 * shoulder_width:
        raise GarmentRegionError("人体太远或侧转过多。请正对镜头后重拍。")

    sleeve, length, ease = STYLES[garment_id]
    target = np.zeros((height, width), dtype=np.uint8)
    top_right = center + (right - center) * ease - down * 0.13
    top_left = center + (left - center) * ease - down * 0.13
    hem_center = center + down * length
    half_hem = (left - right) * ease * 0.55
    outline = np.array((top_right, top_left, hem_center + half_hem, hem_center - half_hem))
    cv2.fillConvexPoly(target, np.rint(outline).astype(np.int32), 1)

    for shoulder, elbow_id, wrist_id in ((right, 3, 4), (left, 6, 7)):
        elbow, wrist = point(elbow_id), point(wrist_id)
        if elbow is None or (sleeve == 1.0 and wrist is None):
            raise GarmentRegionError("请让两臂和手腕入镜，与躯干略微分开后重拍。")
        end = shoulder + (elbow - shoulder) * sleeve if sleeve < 1.0 else elbow
        thickness = max(3, round(shoulder_width * 0.37))
        cv2.line(target, tuple(np.rint(shoulder).astype(int)), tuple(np.rint(end).astype(int)), 1, thickness)
        if sleeve == 1.0:
            cv2.line(target, tuple(np.rint(elbow).astype(int)), tuple(np.rint(wrist).astype(int)),
                     1, max(3, round(shoulder_width * 0.28)))

    # Keep observed identity and occluders, including hands in front of the shirt.
    editable = np.isin(labels, [label_ids[k] for k in ("background", "top", "arms", "torso")])
    target = target.astype(bool) & editable
    # The entire old garment is rewritten, even where the target is smaller.
    workspace = original | target
    margin = max(3, round(shoulder_width * 0.045) * 2 + 1)
    workspace = cv2.dilate(workspace.astype(np.uint8), np.ones((margin, margin), dtype=np.uint8)).astype(bool)
    return original, target, workspace & editable
