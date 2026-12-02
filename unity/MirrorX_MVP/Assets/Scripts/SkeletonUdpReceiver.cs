using System;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class Joint2DData
{
    public float x;
    public float y;
    public int valid;
}

[Serializable]
public class Joint3DData
{
    public float x;
    public float y;
    public float z;
    public int confidence;
}

[Serializable]
public class SkeletonData
{
    public bool tracked;
    public long capture_id;
    public int body_id;
    public int color_width;
    public int color_height;

    public Joint3DData pelvis;
    public Joint3DData spine_navel;
    public Joint3DData spine_chest;
    public Joint3DData neck;
    public Joint3DData left_shoulder;
    public Joint3DData right_shoulder;
    public Joint3DData left_hip;
    public Joint3DData right_hip;
    public Joint3DData left_elbow;
    public Joint3DData right_elbow;
    public Joint3DData left_wrist;
    public Joint3DData right_wrist;

    public Joint2DData pelvis_2d;
    public Joint2DData spine_navel_2d;
    public Joint2DData spine_chest_2d;
    public Joint2DData neck_2d;
    public Joint2DData head_2d;
    public Joint2DData left_shoulder_2d;
    public Joint2DData right_shoulder_2d;
    public Joint2DData left_hip_2d;
    public Joint2DData right_hip_2d;
    public Joint2DData left_elbow_2d;
    public Joint2DData right_elbow_2d;
    public Joint2DData left_wrist_2d;
    public Joint2DData right_wrist_2d;

    // Runtime-only values filled by SkeletonUdpReceiver. JsonUtility leaves
    // these untouched when reading the sensor packet.
    [NonSerialized] public bool proportions_locked;
    [NonSerialized] public float calibrated_shoulder_to_torso_ratio;
    [NonSerialized] public long input_sequence;
}

public class SkeletonUdpReceiver : MonoBehaviour
{
    public int port = 5005;

    [Header("Causal tracking stabilization")]
    public bool enableStabilization = true;
    [Range(0.1f, 5f)] public float minimumCutoff = 1.2f;
    [Range(0f, 0.2f)] public float velocityResponse = 0.015f;
    [Range(0.1f, 5f)] public float derivativeCutoff = 1f;
    [Range(0.5f, 5f)] public float proportionCalibrationSeconds = 2f;
    [Tooltip("Hide virtual items when no newer UDP skeleton arrives within this time.")]
    [Range(0.1f, 2f)] public float trackingTimeoutSeconds = 0.3f;
    [Tooltip("Diagnostic history only; packets are still delivered immediately.")]
    [Range(1, 30)] public int historyFrameCount = 10;

    private UdpClient udpClient;
    private Thread receiveThread;
    private bool running = false;

    private readonly object dataLock = new object();
    private SkeletonData latestSkeleton;
    private readonly Dictionary<string, JointFilter2D> joint2DFilters =
        new Dictionary<string, JointFilter2D>();
    private readonly Dictionary<string, JointFilter3D> joint3DFilters =
        new Dictionary<string, JointFilter3D>();
    private readonly System.Diagnostics.Stopwatch packetClock =
        System.Diagnostics.Stopwatch.StartNew();
    private double previousPacketTime;
    private double lastPacketTime = -1d;
    private TcpColorReceiver colorSource;
    private long inputSequence;
    private float calibrationElapsed;
    private float calibratedRatio;
    private int calibratedSamples;
    private int calibratedBodyId = int.MinValue;
    private readonly Queue<FrameDiagnostic> recentFrames =
        new Queue<FrameDiagnostic>();
    private readonly Queue<(SkeletonData Pose, double ReceivedAt)> recentCaptures =
        new Queue<(SkeletonData, double)>();

    public bool HasData => LatestSkeleton != null;
    public bool IsTrackingFresh => LatestSkeleton != null;
    public float LastPacketAgeSeconds
    {
        get
        {
            lock (dataLock)
                return lastPacketTime < 0d ? float.PositiveInfinity :
                    (float)(packetClock.Elapsed.TotalSeconds - lastPacketTime);
        }
    }
    public float EstimatedInputFps { get; private set; }
    public int RecentFrameCount
    {
        get { lock (dataLock) return recentFrames.Count; }
    }

    public SkeletonData LatestSkeleton
    {
        get
        {
            long captureId = colorSource != null ? colorSource.ColorCaptureId : 0;
            if (captureId > 0)
                return TryGetCapture(captureId, out SkeletonData matching) ? matching : null;
            lock (dataLock)
            {
                if (latestSkeleton == null || lastPacketTime < 0d ||
                    packetClock.Elapsed.TotalSeconds - lastPacketTime > trackingTimeoutSeconds)
                    return null;
                return latestSkeleton;
            }
        }
    }

    public bool TryGetCapture(long captureId, out SkeletonData pose)
    {
        pose = null;
        if (captureId <= 0)
            return false;
        lock (dataLock)
        {
            double now = packetClock.Elapsed.TotalSeconds;
            foreach (var entry in recentCaptures)
            {
                if (entry.Pose.capture_id != captureId || now - entry.ReceivedAt > trackingTimeoutSeconds)
                    continue;
                pose = entry.Pose;
                return true;
            }
        }
        return false;
    }

    void Start()
    {
        colorSource = FindObjectOfType<TcpColorReceiver>();
        running = true;
        receiveThread = new Thread(ReceiveLoop);
        receiveThread.IsBackground = true;
        receiveThread.Start();

        Debug.Log("MirrorX Skeleton UDP Receiver started on port " + port);
    }

    void ReceiveLoop()
    {
        try
        {
            udpClient = new UdpClient(port);

            while (running)
            {
                var remoteEP = new System.Net.IPEndPoint(System.Net.IPAddress.Any, port);
                byte[] data = udpClient.Receive(ref remoteEP);
                string json = Encoding.UTF8.GetString(data);

                SkeletonData parsed = JsonUtility.FromJson<SkeletonData>(json);
                double receivedAt = packetClock.Elapsed.TotalSeconds;

                if (parsed != null && parsed.tracked && enableStabilization)
                {
                    if (receivedAt - lastPacketTime > trackingTimeoutSeconds)
                        ResetStabilization();
                    Stabilize(parsed);
                }

                lock (dataLock)
                {
                    latestSkeleton = parsed;
                    lastPacketTime = receivedAt;
                    if (parsed != null)
                    {
                        parsed.input_sequence = ++inputSequence;
                        if (parsed.capture_id > 0)
                        {
                            recentCaptures.Enqueue((parsed, receivedAt));
                            while (recentCaptures.Count > 16)
                                recentCaptures.Dequeue();
                        }
                    }
                    AddFrameDiagnostic(receivedAt, parsed);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("UDP receive error: " + ex.Message);
        }
    }

    private void Stabilize(SkeletonData data)
    {
        double now = packetClock.Elapsed.TotalSeconds;
        float dt = previousPacketTime > 0.0
            ? Mathf.Clamp((float)(now - previousPacketTime), 1f / 120f, 0.1f)
            : 1f / 30f;
        previousPacketTime = now;

        if (data.body_id != calibratedBodyId)
            ResetStabilization(data.body_id);

        Filter2D("pelvis", data.pelvis_2d, dt);
        Filter2D("navel", data.spine_navel_2d, dt);
        Filter2D("chest", data.spine_chest_2d, dt);
        Filter2D("neck", data.neck_2d, dt);
        Filter2D("head", data.head_2d, dt);
        Filter2D("leftShoulder", data.left_shoulder_2d, dt);
        Filter2D("rightShoulder", data.right_shoulder_2d, dt);
        Filter2D("leftHip", data.left_hip_2d, dt);
        Filter2D("rightHip", data.right_hip_2d, dt);
        Filter2D("leftElbow", data.left_elbow_2d, dt);
        Filter2D("rightElbow", data.right_elbow_2d, dt);
        Filter2D("leftWrist", data.left_wrist_2d, dt);
        Filter2D("rightWrist", data.right_wrist_2d, dt);

        Filter3D("pelvis", data.pelvis, dt);
        Filter3D("navel", data.spine_navel, dt);
        Filter3D("chest", data.spine_chest, dt);
        Filter3D("neck", data.neck, dt);
        Filter3D("leftShoulder", data.left_shoulder, dt);
        Filter3D("rightShoulder", data.right_shoulder, dt);
        Filter3D("leftHip", data.left_hip, dt);
        Filter3D("rightHip", data.right_hip, dt);
        Filter3D("leftElbow", data.left_elbow, dt);
        Filter3D("rightElbow", data.right_elbow, dt);
        Filter3D("leftWrist", data.left_wrist, dt);
        Filter3D("rightWrist", data.right_wrist, dt);

        UpdateBodyProportions(data, dt);
    }

    private void Filter2D(string key, Joint2DData joint, float dt)
    {
        if (joint == null || joint.valid == 0)
            return;
        if (!joint2DFilters.TryGetValue(key, out JointFilter2D filter))
        {
            filter = new JointFilter2D();
            joint2DFilters.Add(key, filter);
        }
        joint.x = filter.x.Filter(joint.x, dt, minimumCutoff, velocityResponse, derivativeCutoff);
        joint.y = filter.y.Filter(joint.y, dt, minimumCutoff, velocityResponse, derivativeCutoff);
    }

    private void Filter3D(string key, Joint3DData joint, float dt)
    {
        if (joint == null || joint.confidence <= 0)
            return;
        if (!joint3DFilters.TryGetValue(key, out JointFilter3D filter))
        {
            filter = new JointFilter3D();
            joint3DFilters.Add(key, filter);
        }
        joint.x = filter.x.Filter(joint.x, dt, minimumCutoff, velocityResponse, derivativeCutoff);
        joint.y = filter.y.Filter(joint.y, dt, minimumCutoff, velocityResponse, derivativeCutoff);
        joint.z = filter.z.Filter(joint.z, dt, minimumCutoff, velocityResponse, derivativeCutoff);
    }

    private void UpdateBodyProportions(SkeletonData data, float dt)
    {
        if (!Valid(data.left_shoulder) || !Valid(data.right_shoulder) ||
            !Valid(data.left_hip) || !Valid(data.right_hip))
            return;

        Vector3 leftShoulder = ToVector3(data.left_shoulder);
        Vector3 rightShoulder = ToVector3(data.right_shoulder);
        Vector3 leftHip = ToVector3(data.left_hip);
        Vector3 rightHip = ToVector3(data.right_hip);
        float shoulderWidth = Vector3.Distance(leftShoulder, rightShoulder);
        float torsoLength = Vector3.Distance(
            (leftShoulder + rightShoulder) * 0.5f,
            (leftHip + rightHip) * 0.5f);
        if (shoulderWidth < 100f || torsoLength < 100f)
            return;

        float ratio = shoulderWidth / torsoLength;
        bool isFrontFacing = Valid(data.left_shoulder_2d) && Valid(data.right_shoulder_2d) &&
            Valid(data.left_hip_2d) && Valid(data.right_hip_2d) &&
            IsFrontFacing(data);
        if (isFrontFacing && ratio >= 0.35f && ratio <= 1.6f &&
            calibrationElapsed < proportionCalibrationSeconds)
        {
            calibratedSamples++;
            calibratedRatio += (ratio - calibratedRatio) / calibratedSamples;
            calibrationElapsed += dt;
        }

        data.proportions_locked = calibrationElapsed >= proportionCalibrationSeconds && calibratedSamples > 5;
        data.calibrated_shoulder_to_torso_ratio = calibratedRatio;
    }

    private bool IsFrontFacing(SkeletonData data)
    {
        Vector2 leftShoulder = new Vector2(data.left_shoulder_2d.x, data.left_shoulder_2d.y);
        Vector2 rightShoulder = new Vector2(data.right_shoulder_2d.x, data.right_shoulder_2d.y);
        Vector2 leftHip = new Vector2(data.left_hip_2d.x, data.left_hip_2d.y);
        Vector2 rightHip = new Vector2(data.right_hip_2d.x, data.right_hip_2d.y);
        float shoulderPixels = Vector2.Distance(leftShoulder, rightShoulder);
        float torsoPixels = Vector2.Distance((leftShoulder + rightShoulder) * 0.5f,
            (leftHip + rightHip) * 0.5f);
        return shoulderPixels / Mathf.Max(1f, torsoPixels) >= 0.42f;
    }

    private void ResetStabilization(int bodyId = int.MinValue)
    {
        joint2DFilters.Clear();
        joint3DFilters.Clear();
        previousPacketTime = 0d;
        calibrationElapsed = 0f;
        calibratedRatio = 0f;
        calibratedSamples = 0;
        calibratedBodyId = bodyId;
    }

    private void AddFrameDiagnostic(double receivedAt, SkeletonData data)
    {
        recentFrames.Enqueue(new FrameDiagnostic { time = receivedAt, tracked = data != null && data.tracked });
        while (recentFrames.Count > historyFrameCount)
            recentFrames.Dequeue();
        if (recentFrames.Count < 2)
        {
            EstimatedInputFps = 0f;
            return;
        }
        FrameDiagnostic oldest = recentFrames.Peek();
        EstimatedInputFps = (recentFrames.Count - 1) /
            Mathf.Max(0.001f, (float)(receivedAt - oldest.time));
    }

    private static Vector3 ToVector3(Joint3DData joint)
    {
        return new Vector3(joint.x, joint.y, joint.z);
    }

    private static bool Valid(Joint2DData joint)
    {
        return joint != null && joint.valid != 0;
    }

    private static bool Valid(Joint3DData joint)
    {
        return joint != null && joint.confidence > 0;
    }

    void OnDestroy()
    {
        running = false;

        try { udpClient?.Close(); } catch { }

        if (receiveThread != null && receiveThread.IsAlive)
            receiveThread.Join(500);
    }

    private sealed class JointFilter2D
    {
        public readonly OneEuro x = new OneEuro();
        public readonly OneEuro y = new OneEuro();
    }

    private struct FrameDiagnostic
    {
        public double time;
        public bool tracked;
    }

    private sealed class JointFilter3D
    {
        public readonly OneEuro x = new OneEuro();
        public readonly OneEuro y = new OneEuro();
        public readonly OneEuro z = new OneEuro();
    }

    private sealed class OneEuro
    {
        private bool initialized;
        private float previousRaw;
        private float previousFiltered;
        private float previousDerivative;

        public float Filter(float value, float dt, float minCutoff, float beta, float dCutoff)
        {
            if (!initialized)
            {
                initialized = true;
                previousRaw = previousFiltered = value;
                return value;
            }

            float derivative = (value - previousRaw) / dt;
            float derivativeAlpha = Alpha(dCutoff, dt);
            float filteredDerivative = Mathf.Lerp(previousDerivative, derivative, derivativeAlpha);
            float cutoff = minCutoff + beta * Mathf.Abs(filteredDerivative);
            float filtered = Mathf.Lerp(previousFiltered, value, Alpha(cutoff, dt));
            previousRaw = value;
            previousFiltered = filtered;
            previousDerivative = filteredDerivative;
            return filtered;
        }

        private static float Alpha(float cutoff, float dt)
        {
            float tau = 1f / (2f * Mathf.PI * Mathf.Max(0.0001f, cutoff));
            return 1f / (1f + tau / dt);
        }
    }
}
