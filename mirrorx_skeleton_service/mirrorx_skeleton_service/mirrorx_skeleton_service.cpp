#include <k4a/k4a.h>
#include <k4abt.h>

#include <winsock2.h>
#include <ws2tcpip.h>

#include <iostream>
#include <sstream>
#include <string>
#include <chrono>
#include <thread>
#include <vector>
#include <cstdint>
#include <cstring>

#pragma comment(lib, "ws2_32.lib")

static std::string JointToJson(const char* name, const k4abt_joint_t& joint)
{
    std::ostringstream oss;
    oss << "\"" << name << "\":{"
        << "\"x\":" << joint.position.v[0] << ","
        << "\"y\":" << joint.position.v[1] << ","
        << "\"z\":" << joint.position.v[2] << ","
        << "\"confidence\":" << static_cast<int>(joint.confidence_level)
        << "}";
    return oss.str();
}


static std::string Joint2DToJson(
    const char* name,
    const k4abt_joint_t& joint,
    const k4a_calibration_t& calibration)
{
    k4a_float3_t point3d;
    point3d.v[0] = joint.position.v[0];
    point3d.v[1] = joint.position.v[1];
    point3d.v[2] = joint.position.v[2];

    k4a_float2_t point2d;
    int valid = 0;

    k4a_calibration_3d_to_2d(
        &calibration,
        &point3d,
        K4A_CALIBRATION_TYPE_DEPTH,
        K4A_CALIBRATION_TYPE_COLOR,
        &point2d,
        &valid
    );

    std::ostringstream oss;
    oss << "\"" << name << "\":{"
        << "\"x\":" << point2d.v[0] << ","
        << "\"y\":" << point2d.v[1] << ","
        << "\"valid\":" << valid
        << "}";
    return oss.str();
}
static bool SendAll(SOCKET s, const char* data, int len)
{
    int totalSent = 0;
    while (totalSent < len)
    {
        int sent = send(s, data + totalSent, len - totalSent, 0);
        if (sent <= 0)
            return false;
        totalSent += sent;
    }
    return true;
}

static bool SendColorFrameRGBA(SOCKET clientSocket, k4a_image_t colorImage, uint64_t captureId = 0)
{
    if (colorImage == nullptr)
        return false;

    int width = k4a_image_get_width_pixels(colorImage);
    int height = k4a_image_get_height_pixels(colorImage);
    int stride = k4a_image_get_stride_bytes(colorImage);

    uint8_t* src = k4a_image_get_buffer(colorImage);
    if (!src)
        return false;

    // Femto/K4A color stream is configured as BGRA32.
    // Do NOT convert BGRA -> RGBA here. Unity should read it with TextureFormat.BGRA32.
    // If stride has padding, copy row by row into a compact BGRA buffer.
    int expectedStride = width * 4;
    std::vector<uint8_t> frame(width * height * 4);

    if (stride == expectedStride)
    {
        memcpy(frame.data(), src, frame.size());
    }
    else
    {
        for (int y = 0; y < height; ++y)
        {
            memcpy(
                frame.data() + y * expectedStride,
                src + y * stride,
                expectedStride
            );
        }
    }

    // Print once so we can verify the color format/stride in PowerShell.
    static bool printedColorInfo = false;
    if (!printedColorInfo)
    {
        std::cout << "Color frame: width=" << width
                  << " height=" << height
                  << " stride=" << stride
                  << " expected=" << expectedStride
                  << " bytes=" << frame.size()
                  << " format=BGRA32" << std::endl;
        printedColorInfo = true;
    }

    // Header: magic, width, height, dataLength
    uint32_t header[4];
    header[0] = captureId == 0 ? 0x3158524D : 0x3358524D; // "MRX1" or "MRX3"
    header[1] = static_cast<uint32_t>(width);
    header[2] = static_cast<uint32_t>(height);
    header[3] = static_cast<uint32_t>(frame.size());

    if (!SendAll(clientSocket, reinterpret_cast<const char*>(header), sizeof(header)))
        return false;
    if (captureId != 0 &&
        !SendAll(clientSocket, reinterpret_cast<const char*>(&captureId), sizeof(captureId)))
        return false;

    if (!SendAll(clientSocket, reinterpret_cast<const char*>(frame.data()), static_cast<int>(frame.size())))
        return false;

    return true;
}

static bool SendAlignedDepthFrame(
    SOCKET clientSocket,
    k4a_transformation_t transformation,
    k4a_image_t depthImage,
    int colorWidth,
    int colorHeight)
{
    if (clientSocket == INVALID_SOCKET || transformation == nullptr || depthImage == nullptr)
        return false;

    k4a_image_t alignedDepth = nullptr;
    if (k4a_image_create(
            K4A_IMAGE_FORMAT_DEPTH16,
            colorWidth,
            colorHeight,
            colorWidth * static_cast<int>(sizeof(uint16_t)),
            &alignedDepth) != K4A_RESULT_SUCCEEDED)
        return false;

    bool ok = k4a_transformation_depth_image_to_color_camera(
        transformation, depthImage, alignedDepth) == K4A_RESULT_SUCCEEDED;

    if (ok)
    {
        const int byteLength = colorWidth * colorHeight * static_cast<int>(sizeof(uint16_t));
        uint32_t header[4];
        header[0] = 0x3258524D; // "MRX2": aligned depth, uint16 millimetres
        header[1] = static_cast<uint32_t>(colorWidth);
        header[2] = static_cast<uint32_t>(colorHeight);
        header[3] = static_cast<uint32_t>(byteLength);

        ok = SendAll(clientSocket, reinterpret_cast<const char*>(header), sizeof(header)) &&
             SendAll(
                 clientSocket,
                 reinterpret_cast<const char*>(k4a_image_get_buffer(alignedDepth)),
                 byteLength);
    }

    k4a_image_release(alignedDepth);
    return ok;
}

int main(int argc, char** argv)
{
    const bool pairedFrames = argc == 2 && std::string(argv[1]) == "--paired-frames";
    std::cout << "Mirror X Skeleton Service starting..." << std::endl;

    // 1. 初始化 UDP
    WSADATA wsaData;
    WSAStartup(MAKEWORD(2, 2), &wsaData);

    SOCKET udpSocket = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);

    sockaddr_in unityAddr{};
    unityAddr.sin_family = AF_INET;
    unityAddr.sin_port = htons(5005);
    inet_pton(AF_INET, "127.0.0.1", &unityAddr.sin_addr);

    // 1.5 初始化 TCP（给 Unity 传彩色画面）
    SOCKET tcpListenSocket = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (tcpListenSocket == INVALID_SOCKET)
    {
        std::cerr << "Failed to create TCP listen socket." << std::endl;
        return -1;
    }

    BOOL reuseAddress = TRUE;
    setsockopt(tcpListenSocket, SOL_SOCKET, SO_REUSEADDR,
        reinterpret_cast<const char*>(&reuseAddress), sizeof(reuseAddress));

    sockaddr_in tcpAddr{};
    tcpAddr.sin_family = AF_INET;
    tcpAddr.sin_port = htons(6001);
    inet_pton(AF_INET, "127.0.0.1", &tcpAddr.sin_addr);

    if (bind(tcpListenSocket, reinterpret_cast<sockaddr*>(&tcpAddr), sizeof(tcpAddr)) == SOCKET_ERROR)
    {
        std::cerr << "Failed to bind TCP 6001." << std::endl;
        closesocket(tcpListenSocket);
        return -1;
    }

    if (listen(tcpListenSocket, 1) == SOCKET_ERROR)
    {
        std::cerr << "Failed to listen on TCP 6001." << std::endl;
        closesocket(tcpListenSocket);
        return -1;
    }

    // 2. 打开摄像头
    k4a_device_t device = nullptr;

    if (k4a_device_open(0, &device) != K4A_RESULT_SUCCEEDED)
    {
        std::cerr << "Failed to open K4A device. Connect the depth camera, check power and USB, and close any camera viewer." << std::endl;
        return -1;
    }

    std::cout << "Device opened." << std::endl;

    // 3. 配置摄像头
    k4a_device_configuration_t deviceConfig = K4A_DEVICE_CONFIG_INIT_DISABLE_ALL;
    deviceConfig.depth_mode = K4A_DEPTH_MODE_NFOV_UNBINNED;
    deviceConfig.color_format = K4A_IMAGE_FORMAT_COLOR_BGRA32;
    deviceConfig.color_resolution = K4A_COLOR_RESOLUTION_720P;
    deviceConfig.camera_fps = K4A_FRAMES_PER_SECOND_30;
    deviceConfig.synchronized_images_only = true;

    if (k4a_device_start_cameras(device, &deviceConfig) != K4A_RESULT_SUCCEEDED)
    {
        std::cerr << "Failed to start cameras." << std::endl;
        k4a_device_close(device);
        return -1;
    }

    std::cout << "Cameras started." << std::endl;

    // 4. 获取标定
    k4a_calibration_t calibration;
    if (k4a_device_get_calibration(
            device,
            deviceConfig.depth_mode,
            deviceConfig.color_resolution,
            &calibration) != K4A_RESULT_SUCCEEDED)
    {
        std::cerr << "Failed to get calibration." << std::endl;
        k4a_device_close(device);
        return -1;
    }

    // 5. 创建人体追踪器
    k4abt_tracker_t tracker = nullptr;
    k4abt_tracker_configuration_t trackerConfig = K4ABT_TRACKER_CONFIG_DEFAULT;

    if (k4abt_tracker_create(&calibration, trackerConfig, &tracker) != K4A_RESULT_SUCCEEDED)
    {
        std::cerr << "Failed to create body tracker." << std::endl;
        k4a_device_close(device);
        return -1;
    }

    std::cout << "Body tracker created." << std::endl;
    std::cout << "Sending skeleton data to UDP 127.0.0.1:5005" << std::endl;
    std::cout << "Waiting for Unity color client on TCP 127.0.0.1:6001..." << std::endl;

    SOCKET tcpClientSocket = INVALID_SOCKET;
    while (true)
    {
        // Unity frequently disconnects while scripts recompile or Play Mode
        // stops. Keep the camera/tracker service alive and accept the next
        // client instead of terminating the whole process.
        if (tcpClientSocket == INVALID_SOCKET)
        {
            std::cout << "Waiting for Unity color client reconnect..." << std::endl;
            tcpClientSocket = accept(tcpListenSocket, nullptr, nullptr);
            if (tcpClientSocket == INVALID_SOCKET)
            {
                std::cerr << "Failed to accept Unity color client." << std::endl;
                break;
            }
            std::cout << "Unity color client connected." << std::endl;
        }

        k4a_capture_t sensorCapture = nullptr;

        k4a_wait_result_t getCaptureResult =
            k4a_device_get_capture(device, &sensorCapture, 1000);

        if (getCaptureResult == K4A_WAIT_RESULT_TIMEOUT)
        {
            std::cout << "Get capture timeout." << std::endl;
            continue;
        }

        if (getCaptureResult == K4A_WAIT_RESULT_FAILED)
        {
            std::cerr << "Failed to get capture." << std::endl;
            break;
        }
        k4a_image_t colorImage = pairedFrames ? nullptr : k4a_capture_get_color_image(sensorCapture);
        // Keep a separate handle alive until body tracking has consumed this
        // capture. It is then transformed into color-camera coordinates.
        k4a_image_t depthImage = k4a_capture_get_depth_image(sensorCapture);

        if (colorImage != nullptr)
        {
            if (!SendColorFrameRGBA(tcpClientSocket, colorImage))
            {
                std::cerr << "Unity color client disconnected; keeping service alive." << std::endl;
                closesocket(tcpClientSocket);
                tcpClientSocket = INVALID_SOCKET;
                k4a_image_release(colorImage);
                if (depthImage != nullptr)
                    k4a_image_release(depthImage);
                k4a_capture_release(sensorCapture);
                continue;
            }

            k4a_image_release(colorImage);
        }

        k4a_wait_result_t enqueueResult =
            k4abt_tracker_enqueue_capture(tracker, sensorCapture, 1000);

        k4a_capture_release(sensorCapture);

        if (enqueueResult == K4A_WAIT_RESULT_FAILED)
        {
            std::cerr << "Failed to enqueue capture." << std::endl;
            if (depthImage != nullptr)
                k4a_image_release(depthImage);
            break;
        }

        k4abt_frame_t bodyFrame = nullptr;
        k4a_wait_result_t popFrameResult =
            k4abt_tracker_pop_result(tracker, &bodyFrame, 1000);

        if (popFrameResult == K4A_WAIT_RESULT_TIMEOUT)
        {
            if (depthImage != nullptr)
                k4a_image_release(depthImage);
            continue;
        }

        if (popFrameResult == K4A_WAIT_RESULT_FAILED)
        {
            std::cerr << "Failed to pop body frame." << std::endl;
            if (depthImage != nullptr)
                k4a_image_release(depthImage);
            break;
        }

        // Orbbec's K4A compatibility wrapper can block indefinitely inside
        // k4a_transformation_depth_image_to_color_camera on some devices.
        // MirrorX therefore uses joint-depth foreground masking in Unity for
        // live arm/hand occlusion. Keep the depth handle lifecycle correct so
        // a future native Orbbec v2 alignment path can be added safely.
        if (depthImage != nullptr)
            k4a_image_release(depthImage);

        // Pull RGB from the capture attached to this result. A tracker timeout
        // can make the result belong to an earlier enqueue.
        uint64_t captureId = 0;
        if (pairedFrames)
        {
            k4a_capture_t trackedCapture = k4abt_frame_get_capture(bodyFrame);
            k4a_image_t trackedColor = trackedCapture == nullptr
                ? nullptr : k4a_capture_get_color_image(trackedCapture);
            if (trackedCapture != nullptr)
                k4a_capture_release(trackedCapture);
            if (trackedColor == nullptr)
            {
                k4abt_frame_release(bodyFrame);
                continue;
            }
            captureId = static_cast<uint64_t>(std::chrono::duration_cast<std::chrono::nanoseconds>(
                std::chrono::steady_clock::now().time_since_epoch()).count());
            bool sent = SendColorFrameRGBA(tcpClientSocket, trackedColor, captureId);
            k4a_image_release(trackedColor);
            if (!sent)
            {
                closesocket(tcpClientSocket);
                tcpClientSocket = INVALID_SOCKET;
                k4abt_frame_release(bodyFrame);
                continue;
            }
        }

        uint32_t bodyCount = k4abt_frame_get_num_bodies(bodyFrame);

        if (bodyCount > 0)
        {
            k4abt_body_t body;
            k4abt_frame_get_body_skeleton(bodyFrame, 0, &body.skeleton);
            body.id = k4abt_frame_get_body_id(bodyFrame, 0);

            const k4abt_skeleton_t& sk = body.skeleton;

            const auto& pelvis = sk.joints[K4ABT_JOINT_PELVIS];
            const auto& spineNavel = sk.joints[K4ABT_JOINT_SPINE_NAVEL];
            const auto& spineChest = sk.joints[K4ABT_JOINT_SPINE_CHEST];
            const auto& neck = sk.joints[K4ABT_JOINT_NECK];
            const auto& head = sk.joints[K4ABT_JOINT_HEAD];

            const auto& leftShoulder = sk.joints[K4ABT_JOINT_SHOULDER_LEFT];
            const auto& rightShoulder = sk.joints[K4ABT_JOINT_SHOULDER_RIGHT];
            const auto& leftHip = sk.joints[K4ABT_JOINT_HIP_LEFT];
            const auto& rightHip = sk.joints[K4ABT_JOINT_HIP_RIGHT];
            const auto& leftElbow = sk.joints[K4ABT_JOINT_ELBOW_LEFT];
            const auto& rightElbow = sk.joints[K4ABT_JOINT_ELBOW_RIGHT];
            const auto& leftWrist = sk.joints[K4ABT_JOINT_WRIST_LEFT];
            const auto& rightWrist = sk.joints[K4ABT_JOINT_WRIST_RIGHT];

            std::ostringstream json;
            json << "{"
                 << "\"tracked\":true,"
                 << "\"capture_id\":" << captureId << ","
                 << "\"body_id\":" << body.id << ","
                 << "\"color_width\":1280,"
                 << "\"color_height\":720,"
                 << JointToJson("pelvis", pelvis) << ","
                 << JointToJson("spine_navel", spineNavel) << ","
                 << JointToJson("spine_chest", spineChest) << ","
                 << JointToJson("neck", neck) << ","
                 << JointToJson("head", head) << ","
                 << JointToJson("left_shoulder", leftShoulder) << ","
                 << JointToJson("right_shoulder", rightShoulder) << ","
                 << JointToJson("left_hip", leftHip) << ","
                 << JointToJson("right_hip", rightHip) << ","
                 << JointToJson("left_elbow", leftElbow) << ","
                 << JointToJson("right_elbow", rightElbow) << ","
                 << JointToJson("left_wrist", leftWrist) << ","
                 << JointToJson("right_wrist", rightWrist) << ","
                 << Joint2DToJson("pelvis_2d", pelvis, calibration) << ","
                 << Joint2DToJson("spine_navel_2d", spineNavel, calibration) << ","
                 << Joint2DToJson("spine_chest_2d", spineChest, calibration) << ","
                 << Joint2DToJson("neck_2d", neck, calibration) << ","
                 << Joint2DToJson("head_2d", head, calibration) << ","
                 << Joint2DToJson("left_shoulder_2d", leftShoulder, calibration) << ","
                 << Joint2DToJson("right_shoulder_2d", rightShoulder, calibration) << ","
                 << Joint2DToJson("left_hip_2d", leftHip, calibration) << ","
                 << Joint2DToJson("right_hip_2d", rightHip, calibration) << ","
                 << Joint2DToJson("left_elbow_2d", leftElbow, calibration) << ","
                 << Joint2DToJson("right_elbow_2d", rightElbow, calibration) << ","
                 << Joint2DToJson("left_wrist_2d", leftWrist, calibration) << ","
                 << Joint2DToJson("right_wrist_2d", rightWrist, calibration)
                 << "}";

            std::string msg = json.str();

            sendto(
                udpSocket,
                msg.c_str(),
                static_cast<int>(msg.size()),
                0,
                reinterpret_cast<sockaddr*>(&unityAddr),
                sizeof(unityAddr)
            );

            std::cout << msg << std::endl;
        }
        else
        {
            std::string msg = "{\"tracked\":false,\"capture_id\":" +
                std::to_string(captureId) + "}";
            sendto(
                udpSocket,
                msg.c_str(),
                static_cast<int>(msg.size()),
                0,
                reinterpret_cast<sockaddr*>(&unityAddr),
                sizeof(unityAddr)
            );

            std::cout << msg << std::endl;
        }

        k4abt_frame_release(bodyFrame);
    }
    k4abt_tracker_shutdown(tracker);
    k4abt_tracker_destroy(tracker);

    k4a_device_stop_cameras(device);
    k4a_device_close(device);
    if (tcpClientSocket != INVALID_SOCKET)
        closesocket(tcpClientSocket);
    closesocket(tcpListenSocket);
    closesocket(udpSocket);
    WSACleanup();

    

    return 0;
}
