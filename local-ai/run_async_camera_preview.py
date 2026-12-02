"""Loopback sidecar for the Unity camera test, with opt-in still capture."""

import argparse
import json
import os
import socket
import struct
from pathlib import Path
from time import perf_counter

import cv2
import numpy as np

from async_fbx_loop import AsyncFbxDisplay, Capture, LatestKeyframes
from upper_body_regions import load_human_parser, parse_upper_body
from verify_live_removal import build_removal_keyframe, image


REQUEST = struct.Struct("<qIII")
RESPONSE = struct.Struct("<qqB")


def foreground_from_pose(pose, height, width):
    """Approximate current-frame near-arm protection from tracked joint depth."""
    mask = np.zeros((height, width), dtype=np.uint8)
    chest = pose.get("spine_chest") or {}
    depth = chest.get("z", 0)
    if chest.get("confidence", 0) < 2 or depth <= 0:
        return mask.astype(bool)
    left = pose.get("left_shoulder_2d") or {}
    right = pose.get("right_shoulder_2d") or {}
    span = abs(left.get("x", 0) - right.get("x", 0))
    radius = round(np.clip(span * 0.08, 8, 22))

    def point(name):
        joint = pose.get(name + "_2d") or {}
        if joint.get("valid"):
            return round(joint["x"]), round(joint["y"])
        return None

    def near(name):
        joint = pose.get(name) or {}
        return joint.get("confidence", 0) >= 2 and 0 < joint.get("z", 0) < depth - 65

    for side in ("left", "right"):
        upper, lower, hand = (side + "_" + part for part in ("shoulder", "elbow", "wrist"))
        elbow, wrist = point(lower), point(hand)
        if elbow and wrist and (near(lower) or near(hand)):
            cv2.line(mask, elbow, wrist, 1, radius * 2)
        if wrist and near(hand):
            cv2.circle(mask, wrist, radius + 3, 1, -1)
        shoulder = point(upper)
        if shoulder and elbow and near(lower):
            cv2.line(mask, shoulder, elbow, 1, radius * 2)
    return mask.astype(bool)


def capture_requested(directory, frame):
    pose = frame.pose
    if pose.get("tracked") is not True or pose.get("capture_id") != frame.capture_id:
        return
    chest = pose.get("spine_chest") or {}
    if chest.get("confidence", 0) < 2 or not 1200 <= chest.get("z", 0) <= 2600:
        return
    height, width = frame.rgb.shape[:2]
    required = ("head", "neck", "left_shoulder", "right_shoulder", "left_hip", "right_hip",
                "left_elbow", "right_elbow", "left_wrist", "right_wrist")
    for name in required:
        joint = pose.get(name + "_2d") or {}
        if not joint.get("valid") or not (8 <= joint["x"] < width - 8 and 8 <= joint["y"] < height - 8):
            return
    for stage in ("base", "outer"):
        request = directory / f"{stage}.request"
        if not request.is_file():
            continue
        pending_image = directory / f"{stage}.pending.png"
        if not cv2.imwrite(str(pending_image), cv2.cvtColor(frame.rgb, cv2.COLOR_RGB2BGR)):
            raise OSError(f"Could not save {stage} reference.")
        pending_pose = directory / f"{stage}.pending.json"
        pending_pose.write_text(json.dumps(frame.pose), encoding="utf-8")
        pending_image.replace(directory / f"{stage}.png")
        pending_pose.replace(directory / f"{stage}.json")
        request.unlink()
        print(f"MIRRORX_ASYNC_STILL {stage} id={frame.capture_id}", flush=True)
        break


def serve(client, reference, build, capture_directory):
    worker = LatestKeyframes(build)
    display = AsyncFbxDisplay(max_age_seconds=0.80)
    last_report = perf_counter()
    responses = 0
    ready = 0
    try:
        with client.makefile("rb", buffering=1024 * 1024) as stream:
            while header := stream.read(REQUEST.size):
                capture_id, width, height, json_length = REQUEST.unpack(header)
                if (width, height) != reference.shape[1::-1] or not 0 < json_length <= 8192:
                    raise ValueError("Request does not match the reference frame.")
                pose = json.loads(stream.read(json_length))
                data = stream.read(width * height * 4)
                if len(data) != width * height * 4:
                    break
                rgba = np.frombuffer(data, dtype=np.uint8).reshape(height, width, 4)
                rgb = np.ascontiguousarray(rgba[::-1, :, :3])
                frame = Capture(capture_id, perf_counter(), rgb, pose)
                if capture_directory is not None:
                    capture_requested(capture_directory, frame)
                guard = foreground_from_pose(pose, height, width)
                worker.submit(frame)
                latest = worker.latest()
                layers = display.layers(frame, latest, guard)
                if layers is None or latest is None:
                    client.sendall(RESPONSE.pack(capture_id, 0, 0))
                else:
                    proxy, matte, keep = layers
                    client.sendall(RESPONSE.pack(capture_id, latest.capture.capture_id, 1))
                    client.sendall(np.ascontiguousarray(proxy[::-1]))
                    client.sendall(np.ascontiguousarray(matte[::-1].astype(np.uint8) * 255))
                    client.sendall(np.ascontiguousarray(keep[::-1].astype(np.uint8) * 255))
                    ready += 1
                responses += 1
                now = perf_counter()
                if now - last_report >= 2:
                    recent = list(worker.generations)
                    median = float(np.median([ms for _, ms in recent[-10:]])) if recent else 0
                    print(f"ASYNC_GPU wall={now-last_report:.2f} submitted={responses} layers={ready} "
                          f"keyframeRecentMedianMs={median:.1f} pendingReplaced={worker.replaced_pending} "
                          f"quality={worker.last_error or 'ok'}", flush=True)
                    last_report, responses, ready = now, 0, 0
    finally:
        worker.close()


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--reference", type=Path, required=True)
    cli.add_argument("--capture-directory", type=Path)
    args = cli.parse_args()
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    cv2.setNumThreads(2)
    reference = image(args.reference / "base.png")
    base_pose = json.loads((args.reference / "base.json").read_text(encoding="utf-8-sig"))
    parser = load_human_parser(Path(__file__).resolve().parent / "weights" / "human-parser")
    labels = parse_upper_body(parser, reference)

    def build(frame):
        proxy, matte, protected, _ = build_removal_keyframe(reference, frame.rgb, base_pose, frame.pose, parser, labels)
        return proxy, matte, protected

    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        listener.bind(("127.0.0.1", 8766))
        listener.listen(1)
        print("MIRRORX_ASYNC_CAMERA_SIDECAR_READY", flush=True)
        while True:
            client, _ = listener.accept()
            with client:
                client.settimeout(3.0)
                try:
                    serve(client, reference, build, args.capture_directory)
                except (OSError, ValueError, struct.error) as error:
                    print(f"ASYNC_GPU client ended: {error}", flush=True)


if __name__ == "__main__":
    main()
