"""Replay checks for the asynchronous FBX display path."""

import argparse
import json
import os
from pathlib import Path
from threading import Event
from time import perf_counter, sleep

import cv2
import numpy as np

from async_fbx_loop import AsyncFbxDisplay, Capture, LatestKeyframes, RemovalKeyframe, compose_replay


def shift(image, dx, mask=False):
    interpolation = cv2.INTER_NEAREST if mask else cv2.INTER_LINEAR
    return cv2.warpAffine(image, np.float32(((1, 0, dx), (0, 1, 0))),
                          image.shape[1::-1], flags=interpolation, borderMode=cv2.BORDER_REPLICATE)


def wait_for(check):
    deadline = perf_counter() + 5
    while perf_counter() < deadline:
        value = check()
        if value:
            return value
        sleep(0.005)
    raise RuntimeError("Replay producer timed out.")


def synthetic_replay():
    rng = np.random.default_rng(5080)
    rgb = cv2.GaussianBlur(rng.integers(0, 256, (144, 256, 3), np.uint8), (5, 5), 0.8)
    body = np.full_like(rgb, (185, 155, 110))
    original = np.zeros(rgb.shape[:2], np.uint8)
    original[38:126, 64:174] = 1
    started = Event()
    resume = Event()

    def frame(index):
        return Capture(index, (index - 1) / 30, shift(rgb, index - 1),
                       {"capture_id": index, "body_id": 100, "tracked": True})

    def generate(capture):
        if capture.capture_id == 1:
            started.set()
            if not resume.wait(5):
                raise RuntimeError("Replay could not resume first keyframe.")
        return (shift(body, capture.capture_id - 1), shift(original, capture.capture_id - 1, mask=True),
                np.zeros_like(original, dtype=bool))

    worker = LatestKeyframes(generate)
    try:
        assert worker.submit(frame(1))
        assert started.wait(5)
        assert worker.latest() is None
        bad_pose = Capture(2, 1 / 30, rgb, {"capture_id": 3, "body_id": 100, "tracked": True})
        assert not worker.submit(bad_pose)
        for index in range(2, 13):
            assert worker.submit(frame(index))
        assert worker.replaced_pending == 10
        resume.set()
        wait_for(lambda: worker.latest() and worker.latest().capture.capture_id == 12)
        assert [capture_id for capture_id, _ in worker.generations] == [1, 12]
    finally:
        resume.set()
        worker.close()

    key_protection = np.zeros_like(original, dtype=bool)
    key_protection[44:60, 126:146] = True
    first = RemovalKeyframe(frame(1), body, original.astype(bool), key_protection)
    current = frame(12)
    protected = np.zeros_like(original, dtype=bool)
    protected[65:82, 92:110] = True
    display = AsyncFbxDisplay()
    fbx_rgb = np.full_like(rgb, (22, 155, 85))
    fbx_coverage = np.zeros_like(protected)
    fbx_coverage[44:101, 78:179] = True
    layers = display.layers(current, first, protected)
    warped = layers[1]
    expected_protection = protected | shift(key_protection.astype(np.uint8), 11, mask=True).astype(bool)
    assert (layers[2] & fbx_coverage & ~protected).sum() > 200
    assert (layers[2] & expected_protection).sum() / expected_protection.sum() > 0.85
    expected = shift(original, 11, mask=True).astype(bool) & ~expected_protection
    overlap = (warped & expected).sum() / (warped | expected).sum()
    assert overlap > 0.9
    output = compose_replay(current, layers, fbx_rgb, fbx_coverage)
    off_limits = layers[2] | ~(warped | fbx_coverage)
    old_only = warped & ~fbx_coverage
    assert np.count_nonzero(old_only) > 1000
    assert np.array_equal(output[off_limits], current.rgb[off_limits])
    assert np.array_equal(output[old_only], layers[0][old_only])
    assert np.array_equal(output[fbx_coverage & ~layers[2]], fbx_rgb[fbx_coverage & ~layers[2]])

    second = RemovalKeyframe(frame(12), np.full_like(body, 90), expected | protected, key_protection)
    transition, _, _ = display.layers(current, second, protected)
    assert 90 < int(transition[50, 110, 0]) < 185
    for index in range(13, 18):
        transition, _, _ = display.layers(frame(index), second, protected)
    assert int(transition[50, 110, 0]) == 90
    assert display.layers(frame(60), second, protected) is None
    assert display.layers(Capture(18, 0.57, rgb, {"capture_id": 18, "body_id": 5, "tracked": True}),
                          second, protected) is None
    return {"generated_capture_ids": [1, 12], "discarded_pending_frames": worker.replaced_pending,
            "short_motion_mask_iou": round(float(overlap), 3), "protected_or_outside_changes": 0,
            "crossfade_frames": 6, "stale_and_other_person_rejected": True}


def reference_replay(directory, unity_frame=None):
    from upper_body_regions import load_human_parser, parse_upper_body
    from verify_live_removal import build_removal_keyframe, image

    base = image(directory / "base.png")
    outer = image(directory / "outer.png")
    base_pose, outer_pose = [json.loads((directory / f"{name}.json").read_text(encoding="utf-8-sig"))
                             for name in ("base", "outer")]
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    parser = load_human_parser(Path(__file__).resolve().parent / "weights" / "human-parser")
    base_labels = parse_upper_body(parser, base)
    proxy, mask, protected, _ = build_removal_keyframe(base, outer, base_pose, outer_pose, parser, base_labels)

    def capture(index, seconds):
        dx = (index % 12) - 6
        pose = json.loads(json.dumps(outer_pose))
        pose["capture_id"] = index
        for name, joint in pose.items():
            if name.endswith("_2d") and isinstance(joint, dict):
                joint["x"] += dx
        return Capture(index, seconds, shift(outer, dx), pose)

    def generate(frame):
        body, original, keep, _ = build_removal_keyframe(base, frame.rgb, base_pose, frame.pose, parser, base_labels)
        return body, original, keep

    display = AsyncFbxDisplay()
    worker = LatestKeyframes(generate)
    durations = []
    shown = 0
    snapshot = None
    try:
        start = perf_counter()
        initial_pose = {**outer_pose, "capture_id": 1}
        initial = RemovalKeyframe(Capture(1, 0, outer, initial_pose), proxy, mask, protected)
        for index in range(2, 62):
            frame = capture(index, perf_counter() - start)
            assert worker.submit(frame)
            start_display = perf_counter()
            guard = shift(protected.astype(np.uint8), index % 12 - 6, mask=True).astype(bool)
            staged = display.layers(frame, worker.latest() or initial, guard)
            durations.append((perf_counter() - start_display) * 1000)
            if staged is not None:
                shown += 1
                snapshot = frame, staged
            sleep(max(0, start + (index - 1) / 30 - perf_counter()))
    finally:
        worker.close()
    assert len(worker.generations) > 0 and shown > 0, worker.last_error
    if unity_frame:
        from PIL import Image

        frame, (body, matte, guard) = snapshot
        unity_frame.mkdir(parents=True, exist_ok=True)
        Image.fromarray(frame.rgb).save(unity_frame / "camera.png")
        Image.fromarray(body).save(unity_frame / "body-proxy.png")
        Image.fromarray(matte.astype(np.uint8) * 255).save(unity_frame / "old-mask.png")
        Image.fromarray(guard.astype(np.uint8) * 255).save(unity_frame / "protected-mask.png")
        (unity_frame / "pose.json").write_text(json.dumps(frame.pose), encoding="utf-8")
    return {
        "reference_kind": "paired camera stills with simulated short translation",
        "capture_frames": len(durations),
        "frames_with_fresh_removal_layers": shown,
        "published_keyframes": len(worker.generations),
        "discarded_pending_frames": worker.replaced_pending,
        "generation_median_ms": round(float(np.median([ms for _, ms in worker.generations])), 2),
        "display_layer_p95_ms": round(float(np.percentile(durations, 95)), 2),
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reference", type=Path)
    parser.add_argument("--report", type=Path)
    parser.add_argument("--unity-frame", type=Path)
    args = parser.parse_args()
    cv2.setNumThreads(2)
    report = {"synthetic": synthetic_replay()}
    if args.reference:
        report["reference"] = reference_replay(args.reference, args.unity_frame)
    text = json.dumps(report, indent=2) + "\n"
    if args.report:
        args.report.write_text(text, encoding="utf-8")
    print(text, end="")
